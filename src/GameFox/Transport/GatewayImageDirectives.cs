using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

internal static partial class GatewayImageDirectives
{
    const int MaxReferenceCharacters = 4096;
    // Quoted paths may contain spaces. Bare paths end at an image extension, before prose punctuation.
    const string QuotedPath = """(?: "(?<path>[^"\r\n]+)" | '(?<path>[^'\r\n]+)' | \x60(?<path>[^\x60\r\n]+)\x60 )""";
    const string BarePath = @"(?<path> (?: ~/ | / | [a-zA-Z]:[/\\] ) (?:(?!MEDIA:)[^\r\n""\x60<>])*?
        \.(?i:png|jpe?g|gif|webp|bmp|ico|svg) ) (?= \s | $ | [)\]}] | [.,;:!?]+(?:\s|$) )";
    [GeneratedRegex(@"(?<!\S) MEDIA: [\t\x20]* (?:" + QuotedPath + "|" + BarePath + ")", RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Directives();

    internal static string Extract(string answer, List<string> paths, List<int>? offsets = null, int[]? blockOffsets = null)
    {
        if (!answer.Contains("MEDIA:", StringComparison.Ordinal) || answer.Length > MarkdownPresentation.MaxSource) return answer;
        var protectedSpans = Markdown.Parse(answer).Descendants()
            .Where(node => node is CodeBlock or CodeInline or LinkInline or AutolinkInline or HtmlBlock or HtmlInline or QuoteBlock)
            .Select(node => node.Span).OrderBy(span => span.Start).ToArray();
        var caption = new StringBuilder();
        var seen = paths.ToHashSet(StringComparer.Ordinal);
        int cursor = 0, spanIndex = 0, lineStart = 0, lineEnd = -1;
        int nextBlock = 0;
        // Structured blocks arrive in source order. Map their boundaries into the caption as we copy it.
        void CopyThrough(int keepEnd, int skipEnd)
        {
            while (blockOffsets != null && nextBlock < blockOffsets.Length && blockOffsets[nextBlock] <= skipEnd)
            {
                blockOffsets[nextBlock] = caption.Length + Math.Min(blockOffsets[nextBlock], keepEnd) - cursor;
                nextBlock++;
            }
            caption.Append(answer, cursor, keepEnd - cursor);
            cursor = skipEnd;
        }
        bool endsWithMediaLine = false;
        foreach (Match match in Directives().Matches(answer))
        {
            while (spanIndex < protectedSpans.Length && protectedSpans[spanIndex].End < match.Index) spanIndex++;
            if (spanIndex < protectedSpans.Length && protectedSpans[spanIndex].Start <= match.Index) continue;
            var path = match.Groups["path"].Value;
            if (!IsImagePath(path)) continue;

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
            CopyThrough(start, end);
            if (seen.Add(path))
            {
                paths.Add(path);
                offsets?.Add(caption.Length);
            }
        }
        if (cursor == 0) return answer;
        CopyThrough(answer.Length, answer.Length);
        if (endsWithMediaLine && caption.Length > 0 && caption[^1] == '\n')
        {
            caption.Length--;
            if (caption.Length > 0 && caption[^1] == '\r') caption.Length--;
        }
        return caption.ToString();
    }

    internal static bool IsImagePath(string path)
    {
        if (path.Length > MaxReferenceCharacters || path.Any(char.IsControl) || path.StartsWith("//") || path.StartsWith(@"\\") ||
            path.Split(['/', '\\']).Contains("..")) return false;
        bool absolute = path.StartsWith('/') || path.StartsWith("~/") ||
            path is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive);
        return absolute && Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico" or ".svg";
    }
}
