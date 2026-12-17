using LinguaPath.Admin.Infrastructure;
using LinguaPath.Application.Features.Content;
using LinguaPath.Domain.Constants;
using LinguaPath.Shared.Contracts.Narration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaPath.Admin.Controllers;

/// <summary>
/// Lesson player settings for a lecture or story: the presenter's look and name, an optional real presenter video
/// (uploaded or linked) and a preview of the scenes made from the text.
/// </summary>
[Authorize(Policy = Policies.ContentManagers)]
public sealed class LessonPlayerController(INarrationService narration) : AdminControllerBase
{
    private const long MaxUpload = NarrationRules.MaxVideoBytes + 1024 * 1024;

    public async Task<IActionResult> Index(NarrationTarget target, int id, CancellationToken ct)
    {
        var view = await narration.AdminAsync(target, id, ct);
        if (view is null) return NotFound();
        ViewBag.Presenter = PresenterInput.From(view.Narration.Presenter);
        return View(view);
    }

    [HttpPost]
    public async Task<IActionResult> Presenter(NarrationTarget target, int id, PresenterInput input, bool useDefault, CancellationToken ct)
    {
        var result = await narration.SavePresenterAsync(target, id, useDefault ? null : input, ct);
        if (result.IsFailure) Failure(string.Join(" ", result.Error!.Details?.SelectMany(d => d.Value) ?? [result.Error.Message]));
        else Success(useDefault ? "Back to the default presenters." : "Presenter saved. Learners see the new look next time they open the lesson.");
        return RedirectToAction(nameof(Index), new { target, id });
    }

    [HttpPost]
    public async Task<IActionResult> VideoLink(NarrationTarget target, int id, string? videoUrl, string? posterUrl, CancellationToken ct) =>
        Done(await narration.SetVideoLinkAsync(target, id, videoUrl, posterUrl, ct), "Presenter video linked.", target, id);

    [HttpPost]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> Upload(NarrationTarget target, int id, IFormFile? video, CancellationToken ct)
    {
        if (video is null || video.Length == 0) return Done(Application.Common.Error.Validation("Video", "Choose a video file."), "", target, id);
        await using var stream = video.OpenReadStream();
        return Done(await narration.UploadVideoAsync(target, id, stream, video.FileName, video.ContentType, video.Length, ct),
            "Presenter video uploaded.", target, id);
    }

    [HttpPost]
    public async Task<IActionResult> RemoveVideo(NarrationTarget target, int id, CancellationToken ct) =>
        Done(await narration.RemoveVideoAsync(target, id, ct), "Presenter video removed. The drawn presenter is used.", target, id);

    private IActionResult Done(Application.Common.Result result, string message, NarrationTarget target, int id)
    {
        if (result.IsFailure) Failure(result.Error!.Message);
        else Success(message);
        return RedirectToAction(nameof(Index), new { target, id });
    }
}
