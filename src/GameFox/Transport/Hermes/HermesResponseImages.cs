using System.Buffers.Text;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

internal static partial class HermesResponseImages
{
    static readonly TimeSpan DownloadBudget = TimeSpan.FromSeconds(30);
    const int MaxReferenceCharacters = 4096;
    const string InvalidImage = "GameFox could not decode the image returned by Hermes.";
    // Quoted paths may contain spaces. Bare paths end at an image extension, before prose punctuation.
    const string QuotedPath = """(?: "(?<path>[^"\r\n]+)" | '(?<path>[^'\r\n]+)' | \x60(?<path>[^\x60\r\n]+)\x60 )""";
    const string BarePath = @"(?<path> (?: ~/ | / | [a-zA-Z]:[/\\] ) (?:(?!MEDIA:)[^\r\n""\x60<>])*?
        \.(?i:png|jpe?g|gif|webp|bmp|ico|svg) ) (?= \s | $ | [)\]}] | [.,;:!?]+(?:\s|$) )";
    [GeneratedRegex(@"(?<!\S) MEDIA: [\t\x20]* (?:" + QuotedPath + "|" + BarePath + ")", RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Directives();

    internal static async Task PublishAsync(string answer, HermesAccess access, Uri endpoint,
        Action<ResponseContent> update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var paths = new List<string>();
        var caption = Extract(answer, paths);
        var images = paths.Select((_, index) => new ReceivedImage($"hermes-image-{index}", "loading")).ToArray();
        if (paths.Count == ResponseContent.MaxImageEntries) images[^1] = Unavailable("image-limit",
            $"GameFox displays up to {ResponseContent.MaxRenderedImages} images per reply.");
        if (images.Length > 0)
        {
            update(new(caption, [.. images], Markdown: true));
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(DownloadBudget);
            long used = 0;
            for (int index = 0; index < Math.Min(paths.Count, ResponseContent.MaxRenderedImages); index++)
            {
                var id = images[index].Id;
                images[index] = await DownloadAsync(id, paths[index], endpoint, access, used, budget.Token, token);
                used += images[index].Bytes?.Length ?? 0;
                if (index + 1 < images.Length && !token.IsCancellationRequested) update(new(caption, [.. images], Markdown: true));
            }
        }
        update(new(caption, images, GenerationComplete: true, Markdown: true));
        token.ThrowIfCancellationRequested();
    }

    static ReceivedImage Unavailable(string id, string reason) => new(id, "unavailable", UnavailableReason: reason);

    static async Task<ReceivedImage> DownloadAsync(string id, string path, Uri endpoint, HermesAccess access, long used,
        CancellationToken budget, CancellationToken caller)
    {
        try
        {
            budget.ThrowIfCancellationRequested();
            if (used >= ResponseMedia.MaxResponseImageBytes) return Unavailable(id, HermesMediaFailure.TooLarge);
            // The path is opaque input to the media API of the Gateway that owns this turn.
            var reply = await access.MediaAsync(endpoint, path, budget);
            return await Task.Run(() => Decode(id, reply.Field("data_url"), used), budget);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { return Unavailable(id, caller.IsCancellationRequested ? "Image download cancelled." : "The Hermes image download timed out."); }
        catch (HermesMediaFailure ex) { return Unavailable(id, ex.Message); }
        catch (HermesSignInRequired ex)
        { return Unavailable(id, ex.MediaReason ?? "Hermes sign-in is unavailable for this image request."); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or NotSupportedException or ArgumentException
            or System.Runtime.InteropServices.COMException)
        { return Unavailable(id, InvalidImage); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException)
        { return Unavailable(id, "GameFox could not read the image response from Hermes."); }
    }

    static ReceivedImage Decode(string id, string? dataUrl, long used)
    {
        int comma = dataUrl?.IndexOf(',') ?? -1;
        if (comma < 0) return Unavailable(id, InvalidImage);
        if (dataUrl![..comma] is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64"
            or "data:image/webp;base64" or "data:image/bmp;base64" or "data:image/x-icon;base64"))
            return Unavailable(id, "GameFox cannot display the image format returned by Hermes.");
        var remaining = (int)Math.Min(ImageSelection.MaxBytes, ResponseMedia.MaxResponseImageBytes - used);
        if (dataUrl.Length - comma - 1 > Base64.GetMaxEncodedToUtf8Length(remaining)) return Unavailable(id, HermesMediaFailure.TooLarge);
        var decoded = ResponseMedia.Decode(id, Convert.FromBase64String(dataUrl[(comma + 1)..]), used);
        return decoded.State == "ready" ? decoded : Unavailable(id, HermesMediaFailure.TooLarge);
    }

    static string Extract(string answer, List<string> paths)
    {
        if (!answer.Contains("MEDIA:", StringComparison.Ordinal) || answer.Length > MarkdownPresentation.MaxSource) return answer;
        var protectedSpans = Markdown.Parse(answer).Descendants()
            .Where(node => node is CodeBlock or CodeInline or LinkInline or AutolinkInline or HtmlBlock or HtmlInline or QuoteBlock)
            .Select(node => node.Span).OrderBy(span => span.Start).ToArray();
        var caption = new StringBuilder();
        int cursor = 0, spanIndex = 0, lineStart = 0, lineEnd = -1;
        bool endsWithMediaLine = false;
        foreach (Match match in Directives().Matches(answer))
        {
            while (spanIndex < protectedSpans.Length && protectedSpans[spanIndex].End < match.Index) spanIndex++;
            if (spanIndex < protectedSpans.Length && protectedSpans[spanIndex].Start <= match.Index) continue;
            var path = match.Groups["path"].Value;
            if (!IsImagePath(path)) continue;
            if (paths.Count < ResponseContent.MaxImageEntries && !paths.Contains(path, StringComparer.Ordinal)) paths.Add(path);

            int start = match.Index, end = start + match.Length;
            if (start > lineEnd)
            {
                lineStart = answer.LastIndexOf('\n', start) + 1;
                int newline = answer.IndexOf('\n', end);
                lineEnd = newline < 0 ? answer.Length : newline;
            }
            if (answer.AsSpan(lineStart, start - lineStart).IsWhiteSpace() && answer.AsSpan(end, lineEnd - end).IsWhiteSpace())
            {
                start = lineStart;
                end = Math.Min(lineEnd + 1, answer.Length);
                endsWithMediaLine = end == answer.Length;
            }
            caption.Append(answer, cursor, start - cursor);
            cursor = end;
        }
        if (cursor == 0) return answer;
        if (endsWithMediaLine && caption.Length > 0 && caption[^1] == '\n')
        {
            caption.Length--;
            if (caption.Length > 0 && caption[^1] == '\r') caption.Length--;
        }
        return caption.Append(answer, cursor, answer.Length - cursor).ToString();
    }

    static bool IsImagePath(string path)
    {
        if (path.Length > MaxReferenceCharacters || path.Any(char.IsControl) || path.StartsWith("//") || path.StartsWith(@"\\") ||
            path.Split(['/', '\\']).Contains("..")) return false;
        bool absolute = path.StartsWith('/') || path.StartsWith("~/") ||
            path is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive);
        return absolute && Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico" or ".svg";
    }
}
