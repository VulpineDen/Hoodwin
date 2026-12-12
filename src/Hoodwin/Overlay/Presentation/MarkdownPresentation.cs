using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdig.Extensions.Tables;

// Data-only presentation model: no WPF objects or remote resources on the parser worker.
internal sealed record RichSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? ResourceKey = null);
internal sealed record RichBlock(string Kind, RichSpan[] Spans, int Level = 0, RichSpan[][][]? Rows = null)
{
    public string Text => string.Concat(Spans.Select(s => s.Text));
}
internal sealed record RichMessage(RichBlock[] Blocks, bool Fallback = false);
internal static class MarkdownPresentation
{
    const int MaxNestingDepth = 32;
    const int MaxConcurrentParses = 2;

    public const int MaxSource = 256 * 1024;
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder { MaximumNestingDepth = MaxNestingDepth }.DisableHtml()
        .UsePipeTables(new PipeTableOptions { UseGfmRules = true }).Build();
    static readonly SemaphoreSlim Workers = new(MaxConcurrentParses);
    internal static IEnumerable<LinkInline> ImageReferences(string source) =>
        Markdown.Parse(source, Pipeline).Descendants<LinkInline>().Where(link => link.IsImage);
    public static async Task<RichMessage> ParseAsync(string source, bool markdown, bool light, CancellationToken token)
    {
        await Workers.WaitAsync(token);
        try { return await Task.Run(() => Parse(source, markdown, light, token), token); }
        finally { Workers.Release(); }
    }
    public static RichMessage Parse(string source, bool markdown, bool light = false, CancellationToken token = default)
    {
        const int maxNodes = 12_000;
        const int maxLayoutBlocks = 1000;
        const int maxHeadingLevel = 3;
        if (source.Length > MaxSource) return Fallback(source, light);
        if (!markdown) return new([new("paragraph", [new(source)])]);
        var output = new List<RichBlock>(); int count = 0;
        void Count(int depth) { token.ThrowIfCancellationRequested(); if (++count > maxNodes || depth > MaxNestingDepth) throw new InvalidDataException("Rich content limit"); }
        RichSpan[] Inlines(ContainerInline? inline, int depth = 0, bool bold = false, bool italic = false)
        {
            var spans = new List<RichSpan>();
            if (inline == null) return [];
            foreach (var child in inline) {
                Count(depth);
                if (output.Count > maxLayoutBlocks) throw new InvalidDataException("Document layout limit");
                switch (child) {
                    case LiteralInline literal: spans.Add(new(literal.Content.ToString(), bold, italic)); break;
                    case LineBreakInline: spans.Add(new("\n", bold, italic)); break;
                    case CodeInline code: spans.Add(new(code.Content, bold, italic, true)); break;
                    case HtmlEntityInline entity: spans.Add(new(entity.Transcoded.ToString(), bold, italic)); break;
                    case EmphasisInline emphasis:
                        const int strongEmphasisDelimiterCount = 2;
                        spans.AddRange(Inlines(emphasis, depth + 1, bold || emphasis.DelimiterCount >= strongEmphasisDelimiterCount, italic || emphasis.DelimiterCount % strongEmphasisDelimiterCount == 1)); break;
                    case LinkInline link:
                        var label = Inlines(link, depth + 1, bold, italic); spans.AddRange(label);
                        var url = link.Url ?? "";
                        if (!link.IsImage && Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" &&
                            string.Concat(label.Select(s => s.Text)) != url) spans.Add(new(" (" + url + ")", bold, italic));
                        break;
                    case AutolinkInline auto: spans.Add(new(auto.Url, bold, italic)); break;
                    case ContainerInline nested: spans.AddRange(Inlines(nested, depth + 1, bold, italic)); break;
                    default:
                        if (child.Span.Start >= 0 && child.Span.End < source.Length) spans.Add(new(source.Substring(child.Span.Start, child.Span.Length), bold, italic));
                        break;
                }
            }
            return [..spans];
        }
        RichSpan[] Cell(Markdig.Extensions.Tables.TableCell cell)
        {
            var spans = new List<RichSpan>();
            foreach (var item in cell) if (item is LeafBlock leaf) { if (spans.Count > 0) spans.Add(new("\n")); spans.AddRange(Inlines(leaf.Inline)); }
            return [..spans];
        }
        void Blocks(ContainerBlock container, int depth = 0, string prefix = "")
        {
            bool first = true;
            foreach (var block in container) {
                Count(depth);
                if (output.Count > maxLayoutBlocks) throw new InvalidDataException("Document layout limit");
                RichSpan[] Prefix(RichSpan[] spans) { var p = first ? prefix : ""; first = false; return p.Length == 0 ? spans : [new(p), ..spans]; }
                switch (block) {
                    case Markdig.Extensions.Tables.Table table:
                        const int maxTableRows = 500;
                        const int maxTableColumns = 24;
                        if (light) { output.Add(new("paragraph", [new(UiLanguage.Get("OpenTable"), Italic: true, ResourceKey: "OpenTable")])); break; }
                        var rows = table.Cast<TableRow>().Select(row => row.Cast<Markdig.Extensions.Tables.TableCell>().Select(Cell).ToArray()).ToArray();
                        if (rows.Length > maxTableRows || rows.Any(row => row.Length > maxTableColumns)) throw new InvalidDataException("Table layout limit");
                        output.Add(new("table", [], Rows:rows)); break;
                    case HeadingBlock heading: output.Add(new("heading", Prefix(Inlines(heading.Inline)), Math.Min(heading.Level, maxHeadingLevel))); break;
                    case ParagraphBlock paragraph: output.Add(new("paragraph", Prefix(Inlines(paragraph.Inline)), depth)); break;
                    case ThematicBreakBlock: output.Add(new("rule", [])); break;
                    case CodeBlock code:
                        output.Add(new("code", Prefix([new(code.Lines.ToString(), Code:true)]), depth)); break;
                    case ListBlock list:
                        const int maxListIndentLevels = 8;
                        const int spacesPerIndentLevel = 2;
                        int number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                        foreach (var item in list.Cast<ListItemBlock>()) Blocks(item, depth + 1, new string(' ', Math.Min(depth, maxListIndentLevels) * spacesPerIndentLevel) + (list.IsOrdered ? (number++) + ". " : "• "));
                        break;
                    case QuoteBlock quote: Blocks(quote, depth + 1, "› "); break;
                    case ContainerBlock nested: Blocks(nested, depth + 1); break;
                    case LeafBlock leaf: output.Add(new("paragraph", Prefix(Inlines(leaf.Inline)), depth)); break;
                }
            }
        }
        try { Blocks(Markdown.Parse(source, Pipeline)); return new([..output]); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return Fallback(source, light); }
    }
    static RichMessage Fallback(string source, bool light) => new(light
        ? [new("paragraph", [new(UiLanguage.Get("LongReply"), Italic: true, ResourceKey: "LongReply")])]
        : [new("paragraph", [new(UiLanguage.Get("LongSource"), Italic: true, ResourceKey: "LongSource")]), new("source", [new(source, Code:true)])], true);
}
