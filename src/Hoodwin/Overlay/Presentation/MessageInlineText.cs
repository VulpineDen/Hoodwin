using System.Windows;
using System.Windows.Documents;

// Source offsets for the literal role exclude FlowDocument's synthetic paragraph terminator.
internal static class MessageInlineText
{
    internal static readonly DependencyProperty SourceTextProperty = DependencyProperty.RegisterAttached("SourceText", typeof(string), typeof(MessageInlineText));
    public static void Add(Paragraph paragraph, RichSpan span, bool color)
    {
        if (color && !span.Code && span.ResourceKey == null) ColorEmojiInlines.Add(paragraph, span);
        else AddRun(paragraph, span);
    }
    internal static void AddRun(Paragraph paragraph, RichSpan span)
    {
        var run = new Run(span.Text) {
            FontWeight = span.Bold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = span.Italic ? FontStyles.Italic : FontStyles.Normal,
            FontFamily = new(span.Code ? "Consolas" : "Segoe UI")
        };
        if (span.ResourceKey is { } key) run.SetBinding(Run.TextProperty, UiLanguage.Binding(key));
        paragraph.Inlines.Add(run);
    }
    static string Source(Inline inline) => inline is Run run ? run.Text : (string?)inline.GetValue(SourceTextProperty) ?? "";
    // Copy-only, transient text projection. Keep WPF's exact selection semantics
    // (including rectangular table selections), replacing glyphs with source Runs.
    // No visual rendering, drawings, history cache or retained export document.
    public static string Extract(TextPointer start, TextPointer end)
    {
        DependencyObject root = start.Parent;
        while (root is not FlowDocument) root = LogicalTreeHelper.GetParent(root);
        var document = (FlowDocument)root;
        var plain = new FlowDocument();
        TextPointer? first = null, last = null;
        void Map(TextPointer original, TextPointer target) {
            if (start.CompareTo(original) == 0) first = target;
            if (end.CompareTo(original) == 0) last = target;
        }
        void Boundaries(TextElement original, TextElement target) {
            Map(original.ElementStart, target.ElementStart); Map(original.ContentStart, target.ContentStart);
            Map(original.ContentEnd, target.ContentEnd); Map(original.ElementEnd, target.ElementEnd);
            if (original is Run run && target is Run copy) {
                if (start.CompareTo(run.ContentStart) > 0 && start.CompareTo(run.ContentEnd) < 0) first = copy.ContentStart.GetPositionAtOffset(run.ContentStart.GetOffsetToPosition(start));
                if (end.CompareTo(run.ContentStart) > 0 && end.CompareTo(run.ContentEnd) < 0) last = copy.ContentStart.GetPositionAtOffset(run.ContentStart.GetOffsetToPosition(end));
            }
        }
        void Inlines(InlineCollection originals, InlineCollection copies) {
            foreach (var original in originals) {
                Inline target = original is LineBreak ? new LineBreak() : original is Span ? new Span() : new Run(Source(original));
                copies.Add(target); Boundaries(original, target);
                if (original is Span span && target is Span clone) Inlines(span.Inlines, clone.Inlines);
            }
        }
        void Blocks(BlockCollection originals, BlockCollection copies) {
            foreach (var original in originals) {
                Block target = original switch { Paragraph => new Paragraph(), Table => new Table(), Section => new Section(), _ => new BlockUIContainer(new System.Windows.Controls.Border()) };
                copies.Add(target); Boundaries(original, target);
                if (original is Paragraph p && target is Paragraph q) Inlines(p.Inlines, q.Inlines);
                else if (original is Section section && target is Section clone) Blocks(section.Blocks, clone.Blocks);
                else if (original is Table table && target is Table cloneTable) {
                    foreach (var column in table.Columns) cloneTable.Columns.Add(new TableColumn());
                    foreach (var group in table.RowGroups) {
                        var cloneGroup = new TableRowGroup(); cloneTable.RowGroups.Add(cloneGroup); Boundaries(group, cloneGroup);
                        foreach (var row in group.Rows) {
                            var cloneRow = new TableRow(); cloneGroup.Rows.Add(cloneRow); Boundaries(row, cloneRow);
                            foreach (var cell in row.Cells) {
                                var cloneCell = new TableCell { ColumnSpan = cell.ColumnSpan, RowSpan = cell.RowSpan }; cloneRow.Cells.Add(cloneCell); Boundaries(cell, cloneCell);
                                Blocks(cell.Blocks, cloneCell.Blocks);
                            }
                        }
                    }
                }
            }
        }
        Blocks(document.Blocks, plain.Blocks);
        Map(document.ContentStart, plain.ContentStart); Map(document.ContentEnd, plain.ContentEnd);
        return new TextRange(first ?? plain.ContentStart, last ?? plain.ContentEnd).Text;
    }
    public static int LiteralOffset(FlowDocument document, TextPointer position)
    {
        int offset = 0;
        foreach (var inline in document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines)) {
            if (position.CompareTo(inline.ContentStart) <= 0) break;
            if (inline is Run run && position.CompareTo(run.ContentEnd) < 0) return offset + run.ContentStart.GetOffsetToPosition(position);
            offset += Source(inline).Length;
        }
        return offset;
    }
    public static TextPointer LiteralPosition(FlowDocument document, int offset)
    {
        foreach (var inline in document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines)) {
            int length = Source(inline).Length;
            if (offset <= length) return inline is Run run ? run.ContentStart.GetPositionAtOffset(offset)! : offset == 0 ? inline.ContentStart : inline.ContentEnd;
            offset -= length;
        }
        return document.ContentEnd;
    }
}
