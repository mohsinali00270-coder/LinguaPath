using System.Text;
using LinguaPath.Admin.Infrastructure;
using LinguaPath.Admin.Models;
using LinguaPath.Application.Features.Admin;
using LinguaPath.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace LinguaPath.Admin.Controllers;

/// <summary>
/// Data seeding: one page for every bulk uploader. Seed packs (JSON) carry whole courses with lectures, questions,
/// exams, placement questions, practice items and posts; the Excel importers for questions and abusive words are here too.
/// </summary>
[Authorize(Policy = Policies.ContentManagers)]
public sealed class SeedController(IServiceScopeFactory scopes, ILanguageAdminService languages) : AdminControllerBase
{
    private const int MaxFileBytes = 20 * 1024 * 1024;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await LanguagesAsync(ct);
        return View(new SeedPageViewModel());
    }

    [HttpPost]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 100 * 1024 * 1024)]
    public async Task<IActionResult> Upload(List<IFormFile> files, bool publish, bool updateExisting, bool dryRun, CancellationToken ct)
    {
        var model = new SeedPageViewModel { Publish = publish, UpdateExisting = updateExisting, DryRun = dryRun };
        await LanguagesAsync(ct);

        var chosen = files.Where(f => f.Length > 0).ToList();
        if (chosen.Count == 0)
        {
            Failure("Choose one or more seed pack files (.json).");
            return View(nameof(Index), model);
        }

        var reports = new List<SeedImportReport>();
        var options = new SeedImportOptions(publish, updateExisting, dryRun);
        // Files are applied in name order, so "01-language.json" runs before "02-course.json".
        foreach (var file in chosen.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
        {
            if (!file.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.Length > MaxFileBytes)
            {
                var bad = new SeedImportReport { FileName = file.FileName, DryRun = dryRun };
                bad.Errors.Add("Only .json seed packs up to 20 MB can be uploaded here.");
                reports.Add(bad);
                continue;
            }

            // A fresh scope per file: a file that fails (or a dry run) can never leak half-built entities into the next one.
            await using var scope = scopes.CreateAsyncScope();
            var importer = scope.ServiceProvider.GetRequiredService<ISeedImportService>();
            await using var stream = file.OpenReadStream();
            reports.Add(await importer.ImportAsync(file.FileName, stream, options, ct));
        }

        model.Reports = reports;
        var failed = reports.Count(r => r.Errors.Count > 0);
        if (failed > 0) Failure($"{failed} of {reports.Count} file(s) have errors and were not imported. See the report below.");
        else if (dryRun) Success($"Check passed for {reports.Count} file(s). Nothing was saved: untick \"Check only\" to import.");
        else Success($"Imported {reports.Count} file(s).");
        return View(nameof(Index), model);
    }

    /// <summary>A small, complete seed pack showing every section of the format.</summary>
    [HttpGet]
    public IActionResult Template() =>
        File(Encoding.UTF8.GetBytes(TemplateJson), "application/json", "linguapath-seed-template.json");

    private async Task LanguagesAsync(CancellationToken ct) =>
        ViewBag.Languages = new SelectList((await languages.OptionsAsync(ct)).Select(l => new { l.Id, l.Name }), "Id", "Name");

    private const string TemplateJson = """
        {
          // LinguaPath seed pack. Comments and trailing commas are allowed.
          "format": "linguapath-seed",
          "version": 1,
          "description": "Template: one language, one course, a placement question, a practice item and a post.",

          // Matched by isoCode. Omitted fields are left unchanged; give "name" when the language doesn't exist yet.
          "language": { "isoCode": "en", "name": "English", "nativeName": "English", "status": "Published" },

          "courses": [
            {
              "title": "My course (A1 → A2)",
              "description": "Short description shown in the app.",
              "startLevel": "A1",
              "endLevel": "A2",
              "modules": [
                {
                  "title": "Module 1",
                  "objective": "What the learner can do after this module.",
                  "level": "A1",
                  "monthNo": 1,
                  "lectures": [
                    {
                      "title": "Lecture 1",
                      "topic": "Vocabulary",
                      "minutes": 15,
                      "isCore": true,
                      "bodyHtml": "<h2>Heading</h2><p>Lesson text.</p>",
                      "examples": [ { "text": "Hello, how are you?", "translation": "Optional translation" } ],
                      "vocabulary": [ { "word": "hello", "meaning": "a greeting", "pronunciation": "heh-LOH", "partOfSpeech": "interjection" } ],
                      "links": [ { "title": "More practice", "url": "https://example.com", "type": "Website" } ],
                      "questions": [
                        { "type": "MultipleChoice", "stem": "Which is a greeting?", "options": [ { "text": "hello", "correct": true }, { "text": "table" } ] },
                        { "type": "FillBlank", "skill": "Grammar", "stem": "She ___ a teacher.", "answers": [ "is" ] },
                        { "type": "TrueFalse", "stem": "\"Hello\" is a greeting.", "answers": [ "True" ] },
                        { "type": "MatchPairs", "stem": "Match the words.", "pairs": { "hello": "a greeting", "bye": "a farewell" } },
                        { "type": "ReorderWords", "stem": "Put the words in order.", "answers": [ "How are you today?" ] },
                        { "type": "ListenChoose", "stem": "Which word do you hear?", "prompt": "hello", "options": [ { "text": "hello", "correct": true }, { "text": "yellow" } ] },
                        { "ref": "m1-speak", "type": "Speak", "stem": "Say this aloud.", "prompt": "Nice to meet you.", "points": 3 },
                        { "ref": "m1-write", "type": "Writing", "stem": "Write three sentences about yourself.", "points": 5 }
                      ]
                    }
                  ]
                }
              ],
              "exams": [
                {
                  "title": "Month 1 exam",
                  "monthNo": 1,
                  "timeLimitMinutes": 30,
                  "instructions": "Answer every section.",
                  "sections": [
                    { "title": "Vocabulary", "skill": "Vocabulary", "count": 5 },
                    { "title": "Speaking", "questions": [ "m1-speak" ] },
                    { "title": "Writing", "questions": [ "m1-write" ] }
                  ]
                }
              ]
            }
          ],

          "placementQuestions": [
            { "type": "MultipleChoice", "level": "A1", "skill": "Grammar", "stem": "I ___ a student.", "options": [ { "text": "am", "correct": true }, { "text": "is" }, { "text": "are" } ] }
          ],

          "practice": [
            {
              "type": "Read", "level": "A1", "title": "My day", "topic": "Daily routine",
              "text": "I get up at seven. I have breakfast and go to work by bus.",
              "questions": [ { "question": "How does the writer go to work?", "options": [ "By car", "By bus", "On foot" ], "correct": 1, "explanation": "\"go to work by bus\"" } ]
            },
            { "type": "Write", "level": "A1", "title": "Introduce yourself", "topic": "Introductions", "text": "Write 30-50 words about yourself." },
            { "type": "Speak", "level": "A1", "title": "Greeting", "topic": "Greetings", "text": "Good morning! How are you?" },
            { "type": "Listen", "level": "A1", "title": "Dictation 1", "topic": "Daily routine", "text": "I get up at seven o'clock." }
          ],

          "posts": [
            { "type": "Tip", "title": "Study tip", "body": "Ten minutes every day beats one hour on Sunday.", "level": "A1", "tags": "study,habits" }
          ]
        }
        """;
}
