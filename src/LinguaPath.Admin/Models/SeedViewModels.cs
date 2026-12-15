using LinguaPath.Application.Features.Admin;

namespace LinguaPath.Admin.Models;

/// <summary>The "Data seeding" page: upload options plus the reports of the last upload.</summary>
public sealed class SeedPageViewModel
{
    public bool Publish { get; set; } = true;
    public bool UpdateExisting { get; set; }
    public bool DryRun { get; set; } = true;
    public IReadOnlyList<SeedImportReport> Reports { get; set; } = [];
}
