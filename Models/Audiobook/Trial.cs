using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace suara_belajar.Models;

public sealed record TrialEntry(string Id, string Title, string Description, string Duration,
    string CoverImage, string PackageId, string PackageName);

public sealed class TrialForm
{
    [Required, StringLength(100)] public string AudiobookId { get; set; } = "";
    [Required, StringLength(100)] public string PackageId { get; set; } = "";
    [StringLength(200)] public string? Title { get; set; }
    public string? Description { get; set; }
    public IFormFile? CoverFile { get; set; }
    public IFormFile? AudioFile { get; set; }

    public bool IsEdit { get; set; }
    public List<SelectListItem> Packages { get; set; } = new();
    public List<SelectListItem> Audiobooks { get; set; } = new();
}
