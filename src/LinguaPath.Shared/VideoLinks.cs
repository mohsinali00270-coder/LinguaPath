using System.Net;

namespace LinguaPath.Shared;

/// <summary>Presenter video links: a direct file (MP4/WebM/HLS) streamed by the player, or a YouTube video shown in its embed player.</summary>
public static class VideoLinks
{
    /// <summary>https (or http in development) link to a video file, or a YouTube video.</summary>
    public static bool IsVideoLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return false;
        if (YouTubeId(uri.ToString()) is not null) return true;
        var path = uri.AbsolutePath.ToLowerInvariant();
        return path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".m4v") || path.EndsWith(".m3u8");
    }

    /// <summary>The id of a YouTube watch/short/embed/youtu.be link, else null.</summary>
    public static string? YouTubeId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host.ToLowerInvariant();
        string? id = null;
        if (host == "youtu.be") id = uri.AbsolutePath.Trim('/');
        else if (host == "youtube.com" || host.EndsWith(".youtube.com") || host.EndsWith("youtube-nocookie.com"))
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments is ["watch"])
                id = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == "v")?[1];
            else if (segments is ["embed" or "shorts" or "live", var v, ..]) id = v;
        }
        return id is { Length: >= 6 and <= 20 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? id : null;
    }

    /// <summary>
    /// A tiny page that streams the video (preload="metadata": nothing is downloaded until the learner presses play)
    /// or embeds YouTube. Shown in the app's WebView, so no video library is needed.
    /// </summary>
    public static string EmbedHtml(string url, string? posterUrl = null, bool dark = false)
    {
        var bg = dark ? "#000" : "#0B1020";
        string player;
        if (YouTubeId(url) is { } id)
        {
            player = $"""<iframe src="https://www.youtube-nocookie.com/embed/{id}?playsinline=1&rel=0&modestbranding=1" title="Video" allow="autoplay; encrypted-media; picture-in-picture; fullscreen" allowfullscreen></iframe>""";
        }
        else
        {
            var poster = string.IsNullOrWhiteSpace(posterUrl) ? "" : $" poster=\"{WebUtility.HtmlEncode(posterUrl)}\"";
            player = $"""<video src="{WebUtility.HtmlEncode(url)}"{poster} controls playsinline preload="metadata"></video>""";
        }
        return $$"""
            <!DOCTYPE html>
            <html><head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" />
            <style>
              html, body { margin: 0; height: 100%; background: {{bg}}; }
              .box { position: relative; width: 100%; height: 100%; display: flex; align-items: center; justify-content: center; }
              video, iframe { width: 100%; height: 100%; border: 0; object-fit: contain; background: #000; }
            </style></head>
            <body><div class="box">{{player}}</div></body></html>
            """;
    }
}
