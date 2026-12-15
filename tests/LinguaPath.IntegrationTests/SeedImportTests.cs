using System.Text;
using LinguaPath.Application.Features.Admin;
using LinguaPath.Infrastructure.Persistence;
using LinguaPath.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LinguaPath.IntegrationTests;

/// <summary>Data seeding page: the seed packs shipped in database/seed import cleanly, and importing twice changes nothing.</summary>
public sealed class SeedImportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string SeedFolder(string folder)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "database", "seed", folder);
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException($"database/seed/{folder} was not found above the test output folder.");
    }

    private static string[] SeedFiles(string folder) =>
        Directory.GetFiles(SeedFolder(folder), "*.json").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToArray();

    private async Task<SeedImportReport> ImportAsync(string path, SeedImportOptions options)
    {
        using var scope = factory.Services.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<ISeedImportService>();
        await using var stream = File.OpenRead(path);
        return await importer.ImportAsync(Path.GetFileName(path), stream, options);
    }

    private static string Describe(SeedImportReport r) =>
        $"{r.FileName}:\n  " + string.Join("\n  ", r.Errors.Take(30));

    [Theory]
    [InlineData("english", "en")]
    [InlineData("german", "de")]
    [InlineData("russian", "ru")]
    [InlineData("french", "fr")]
    [InlineData("chinese", "zh")]
    [InlineData("spanish", "es")]
    [InlineData("arabic", "ar")]
    public async Task Shipped_seed_packs_import_and_are_idempotent(string folder, string iso)
    {
        var files = SeedFiles(folder);
        Assert.NotEmpty(files);

        // 1. Check only: every file is valid and nothing is saved.
        foreach (var file in files)
        {
            var report = await ImportAsync(file, new SeedImportOptions(Publish: true, UpdateExisting: false, DryRun: true));
            Assert.True(report.Errors.Count == 0, Describe(report));
            Assert.False(report.Saved);
        }

        // 2. Real import, in file-name order.
        foreach (var file in files)
        {
            var report = await ImportAsync(file, new SeedImportOptions(Publish: true, UpdateExisting: false, DryRun: false));
            Assert.True(report.Errors.Count == 0, Describe(report));
            Assert.True(report.Saved);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var language = await db.Languages.SingleAsync(l => l.IsoCode == iso);
            Assert.Equal(LanguageStatus.Published, language.Status);

            var courses = await db.Courses.Where(c => c.LanguageId == language.Id).Select(c => new
            {
                c.Title,
                c.Status,
                Lectures = c.Modules.SelectMany(m => m.Lectures).Count(),
                Empty = c.Modules.SelectMany(m => m.Lectures).Count(l => l.BodyHtml == null || l.BodyHtml == ""),
                Exams = db.Quizzes.Count(q => q.CourseId == c.Id)
            }).ToListAsync();

            Assert.NotEmpty(courses);
            Assert.All(courses, c =>
            {
                Assert.Equal(ContentStatus.Published, c.Status);
                Assert.True(c.Lectures > 0, $"{c.Title} has no lectures");
                Assert.Equal(0, c.Empty);
                Assert.True(c.Exams > 0, $"{c.Title} has no exams");
            });

            Assert.True(await db.Questions.CountAsync(q => q.LanguageId == language.Id && q.LectureId == null && q.ModuleId == null) >= 10,
                "placement questions");
            // Fixed exam sections point at real questions.
            Assert.True(await db.QuizQuestions.AnyAsync());
        }

        // 3. Importing again adds nothing.
        foreach (var file in files)
        {
            var report = await ImportAsync(file, new SeedImportOptions(Publish: true, UpdateExisting: false, DryRun: false));
            Assert.True(report.Errors.Count == 0, Describe(report));
            Assert.All(report.Counts, c => Assert.True(c.Value.Created == 0, $"{report.FileName}: {c.Key} created {c.Value.Created} on re-import"));
        }

        // 4. Overwriting works too and still creates nothing new.
        foreach (var file in files)
        {
            var report = await ImportAsync(file, new SeedImportOptions(Publish: true, UpdateExisting: true, DryRun: false));
            Assert.True(report.Errors.Count == 0, Describe(report));
            Assert.All(report.Counts, c => Assert.True(c.Value.Created == 0, $"{report.FileName}: {c.Key} created {c.Value.Created} on overwrite"));
        }
    }

    [Fact]
    public async Task Invalid_pack_reports_errors_and_saves_nothing()
    {
        const string json = """
            {
              "format": "linguapath-seed",
              "language": { "isoCode": "en" },
              "courses": [ { "title": "Broken course", "modules": [ { "title": "M", "lectures": [ { "title": "L",
                "questions": [ { "type": "FillBlank", "stem": "no gap here", "answers": [ "x" ] } ] } ] } ],
                "exams": [ { "title": "E", "sections": [ { "title": "S", "questions": [ "missing-ref" ] } ] } ] } ]
            }
            """;
        using var scope = factory.Services.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<ISeedImportService>();
        var report = await importer.ImportAsync("broken.json", new MemoryStream(Encoding.UTF8.GetBytes(json)),
            new SeedImportOptions(Publish: true, UpdateExisting: false, DryRun: false));

        Assert.False(report.Saved);
        Assert.Contains(report.Errors, e => e.Contains("___"));
        Assert.Contains(report.Errors, e => e.Contains("missing-ref"));
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Courses.AnyAsync(c => c.Title == "Broken course"));
    }

    [Fact]
    public async Task Unknown_fields_are_refused()
    {
        const string json = """{ "format": "linguapath-seed", "language": { "isoCode": "en" }, "coursez": [] }""";
        using var scope = factory.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<ISeedImportService>()
            .ImportAsync("typo.json", new MemoryStream(Encoding.UTF8.GetBytes(json)), new SeedImportOptions(true, false, true));
        Assert.Contains(report.Errors, e => e.Contains("coursez"));
    }
}
