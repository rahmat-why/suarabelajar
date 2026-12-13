using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);

// ===============================
// SERVICES
// ===============================
builder.Services.AddControllersWithViews();

// Session
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(2);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

var app = builder.Build();

// ===============================
// PIPELINE
// ===============================
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

var provider = new FileExtensionContentTypeProvider();
provider.Mappings[".mp3"] = "audio/mpeg";

// Trial MP3 files are served only by /trial/playaudio/{id}, which checks SQL visibility.
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    if (OperatingSystem.IsWindows()) path = path.Replace('\\', '/');
    var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
    if (segments.Length >= 3 &&
        segments[0].TrimEnd('.', ' ').Equals("Audiobook", StringComparison.OrdinalIgnoreCase) &&
        segments[1].TrimEnd('.', ' ').Equals("audio", StringComparison.OrdinalIgnoreCase) &&
        segments[2].TrimEnd('.', ' ').Equals("trial", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(context);
});

app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = provider,
    ServeUnknownFileTypes = true
});

app.UseRouting();

// Session MUST be before filters
app.UseSession();

// Even if you don't use cookie auth now,
// keep this order correct
app.UseAuthentication();
app.UseAuthorization();

// ===============================
// ROUTING
// ===============================
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Audiobook}/{action=RedeemCode}/{id?}");

app.Run();
