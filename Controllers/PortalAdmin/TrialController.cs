using AudiobookSystem.Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using suara_belajar.Models;
using System.Data;
using System.Data.SqlClient;

namespace suara_belajar.Controllers.PortalAdmin;

[AuthorizeAdmin]
[Route("admin/trial")]
public class TrialController(IConfiguration config, IWebHostEnvironment env, ILogger<TrialController> logger) : Controller
{
    private const string ViewFolder = "~/Views/PortalAdmin/Trial/";
    private const string Entries = @"SELECT t.audiobook_id, t.title, t.description, t.duration, t.cover_image,
        t.package_id, COALESCE(p.name, t.package_name) AS package_name
        FROM txn_audiobook_trial t LEFT JOIN mst_package p ON p.package_id = t.package_id
        WHERE t.deleted_date IS NULL";

    private SqlConnection OpenConnection()
    {
        var conn = new SqlConnection(config.GetConnectionString("DefaultConnection"));
        try { conn.Open(); return conn; }
        catch { conn.Dispose(); throw; }
    }

    private static void Id(SqlCommand cmd, string name, string value) =>
        cmd.Parameters.Add(name, SqlDbType.VarChar, 100).Value = value;

    private static TrialEntry ReadEntry(SqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader[2].ToString() ?? "", reader[3].ToString() ?? "",
        reader[4].ToString() ?? "", reader[5].ToString() ?? "", reader[6].ToString() ?? "");

    private TrialEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100) return null;
        using var conn = OpenConnection();
        using var cmd = new SqlCommand(Entries + " AND t.audiobook_id = @Id", conn);
        Id(cmd, "@Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEntry(reader) : null;
    }

    [HttpGet("")]
    [HttpGet("index")]
    public IActionResult Index()
    {
        using var conn = OpenConnection();
        using var cmd = new SqlCommand(Entries + " ORDER BY t.title, t.audiobook_id", conn);
        using var reader = cmd.ExecuteReader();
        var entries = new List<TrialEntry>();
        while (reader.Read()) entries.Add(ReadEntry(reader));
        return View(ViewFolder + "Index.cshtml", entries);
    }

    [HttpGet("details")]
    public IActionResult Details(string id) => Find(id) is { } entry ? View(ViewFolder + "Details.cshtml", entry) : NotFound();

    private IActionResult Form(TrialForm form, bool edit)
    {
        form.IsEdit = edit;
        form.Packages.Clear();
        form.Audiobooks.Clear();
        using var conn = OpenConnection();
        using (var cmd = new SqlCommand("SELECT package_id, name FROM mst_package WHERE deleted_date IS NULL ORDER BY name, package_id", conn))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) form.Packages.Add(new SelectListItem(reader.GetString(1), reader.GetString(0)));

        if (!edit)
        {
            using var cmd = new SqlCommand(@"SELECT a.audiobook_id, a.title FROM txn_audiobook a
                WHERE a.deleted_date IS NULL AND NOT EXISTS
                    (SELECT 1 FROM txn_audiobook_trial t WHERE t.audiobook_id = a.audiobook_id)
                ORDER BY a.title, a.audiobook_id", conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                if (MediaUpload.IsSafeId(reader.GetString(0)))
                    form.Audiobooks.Add(new SelectListItem($"{reader.GetString(1)} ({reader.GetString(0)})", reader.GetString(0)));
        }
        return View(ViewFolder + "Form.cshtml", form);
    }

    [HttpGet("create")]
    public IActionResult Create() => Form(new TrialForm(), false);

    [HttpGet("edit")]
    public IActionResult Edit(string id) => Find(id) is { } entry ? Form(new TrialForm
    {
        AudiobookId = entry.Id, Title = entry.Title, Description = entry.Description,
        PackageId = entry.PackageId
    }, true) : NotFound();

    [HttpPost("create")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(116 * 1024 * 1024)]
    public IActionResult Create([FromForm] TrialForm form) => Save(form, false);

    [HttpPost("edit")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(116 * 1024 * 1024)]
    public IActionResult Edit([FromForm] TrialForm form) => Save(form, true);

    private IActionResult Save(TrialForm form, bool edit)
    {
        if (!MediaUpload.IsSafeId(form.AudiobookId)) ModelState.AddModelError("AudiobookId", "Invalid audiobook ID.");
        if (edit && string.IsNullOrWhiteSpace(form.Title)) ModelState.AddModelError("Title", "Title is required.");
        if (form.CoverFile != null &&
            (Path.GetExtension(form.CoverFile.FileName).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png") ||
             !MediaUpload.IsImage(form.CoverFile)))
            ModelState.AddModelError("CoverFile", "Use a JPG or PNG cover (max 10 MB).");
        if (form.AudioFile != null && MediaUpload.TrialMp3Error(form.AudioFile) is { } audioError)
            ModelState.AddModelError("AudioFile", audioError);
        if (!ModelState.IsValid) return Form(form, edit);

        string? error = null;
        try { error = WriteEntry(form, edit); }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            error = "This audiobook already has a trial entry (including deleted entries).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqlException)
        {
            logger.LogError(ex, "Could not save trial {AudiobookId}", form.AudiobookId);
            error = "Could not save the trial audiobook. Check database and media storage.";
        }

        if (error == null) return RedirectToAction(nameof(Index));
        ModelState.AddModelError("", error);
        return Form(form, edit);
    }

    private string? WriteEntry(TrialForm form, bool edit)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        // Always use the actual DB ID for filenames; the SQL collation may ignore casing.
        var source = edit
            ? "SELECT audiobook_id FROM txn_audiobook_trial WITH (UPDLOCK, HOLDLOCK) WHERE audiobook_id = @Id AND deleted_date IS NULL"
            : "SELECT audiobook_id FROM txn_audiobook WHERE audiobook_id = @Id AND deleted_date IS NULL";
        using var sourceCmd = new SqlCommand(source, conn, tx);
        Id(sourceCmd, "@Id", form.AudiobookId);
        if (sourceCmd.ExecuteScalar() is not string id || !MediaUpload.IsSafeId(id))
            return "The selected audiobook is unavailable.";

        string audioPath = Path.Combine(env.WebRootPath, "Audiobook", "audio", "trial", $"{id}.mp3");
        string coverFolder = Path.Combine(env.WebRootPath, "Audiobook", "image", "trial");
        string jpegName = $"{id}.jpeg";
        string pngName = $"{id}.png";
        string coverName = form.CoverFile != null
            ? (Path.GetExtension(form.CoverFile.FileName).Equals(".png", StringComparison.OrdinalIgnoreCase) ? pngName : jpegName)
            : (!edit && !System.IO.File.Exists(Path.Combine(coverFolder, jpegName)) ? pngName : jpegName);
        string coverPath = Path.Combine(coverFolder, coverName);
        string coverRelative = $"image/trial/{coverName}";
        // Photo and audio are independent assets. Never fall back to a paid MP3.
        if (!edit && form.AudioFile == null && !System.IO.File.Exists(audioPath))
            return "Upload a dedicated Free Trial MP3 for this audiobook.";
        bool hasCover = form.CoverFile != null || (!edit && System.IO.File.Exists(coverPath));
        if (hasCover && System.Text.Encoding.UTF8.GetByteCount(coverRelative) > 100)
            return "The audiobook ID is too long for the trial cover path.";

        string sql = edit ? @"
            UPDATE t SET package_id = p.package_id, package_name = p.name, header_title = p.header_title,
                title = @Title, description = @Description,
                cover_image = COALESCE(@Cover, t.cover_image), updated_date = GETDATE()
            FROM txn_audiobook_trial t CROSS JOIN mst_package p
            WHERE t.audiobook_id = @Id AND t.deleted_date IS NULL
                AND p.package_id = @PackageId AND p.deleted_date IS NULL" : @"
            INSERT INTO txn_audiobook_trial
                (audiobook_id, title, description, cover_image, created_date, package_id, package_name, header_title)
            SELECT a.audiobook_id, a.title, a.description, @Cover, GETDATE(), p.package_id, p.name, p.header_title
            FROM txn_audiobook a CROSS JOIN mst_package p
            WHERE a.audiobook_id = @Id AND a.deleted_date IS NULL
                AND p.package_id = @PackageId AND p.deleted_date IS NULL
                AND NOT EXISTS (SELECT 1 FROM txn_audiobook_trial WITH (UPDLOCK, HOLDLOCK) WHERE audiobook_id = @Id)";

        using var cmd = new SqlCommand(sql, conn, tx);
        Id(cmd, "@Id", id);
        Id(cmd, "@PackageId", form.PackageId);
        cmd.Parameters.Add("@Cover", SqlDbType.VarChar, 100).Value = hasCover ? coverRelative : DBNull.Value;
        if (edit)
        {
            cmd.Parameters.Add("@Title", SqlDbType.VarChar, 200).Value = form.Title!.Trim();
            cmd.Parameters.Add("@Description", SqlDbType.VarChar, -1).Value = (object?)form.Description ?? DBNull.Value;
        }
        if (cmd.ExecuteNonQuery() == 0)
            return "The package is inactive or the selected audiobook is unavailable or already registered for Trial.";

        using var cover = form.CoverFile == null ? null : new StagedMedia(form.CoverFile, coverPath);
        using var audio = form.AudioFile == null ? null : new StagedMedia(form.AudioFile, audioPath);
        cover?.Publish(replace: true);
        audio?.Publish(replace: true);
        tx.Commit();
        cover?.Commit();
        audio?.Commit();
        return null;
    }

    [HttpPost("delete")]
    [ValidateAntiForgeryToken]
    public IActionResult Delete([FromForm] string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100) return BadRequest();
        using var conn = OpenConnection();
        using var cmd = new SqlCommand(@"UPDATE txn_audiobook_trial SET deleted_date = GETDATE()
            WHERE audiobook_id = @Id AND deleted_date IS NULL", conn);
        Id(cmd, "@Id", id);
        return cmd.ExecuteNonQuery() == 0 ? NotFound() : RedirectToAction(nameof(Index));
    }
}
