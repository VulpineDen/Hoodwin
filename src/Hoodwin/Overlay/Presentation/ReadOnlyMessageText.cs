using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using C = System.Windows.Controls;
using D = System.Windows.Documents;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

// One read-only text engine for literal user messages, rich responses and the light popup.
// Images remain separate siblings.
internal class ReadOnlyMessageText : C.RichTextBox
{
    static readonly Thickness TableMargin = new(0, 4, 0, 12);
    static readonly Thickness HeadingMargin = new(0, 6, 0, 8);
    static readonly Thickness RuleBorder = new(0, 0, 0, 1);
    static readonly Thickness PreviousPageMargin = new(0, 0, 8, 6);
    static readonly Thickness NextPageMargin = new(8, 0, 0, 6);

    static readonly Color SelectionColor = Color.FromRgb(106, 113, 124);
    static readonly Color CodeBackgroundColor = Color.FromArgb(80, 0, 0, 0);
    const int ParagraphSpacingDip = 8;

    internal const int LineHeightDip = 22;
    const int TableColumnWidthDip = 140;

    readonly Action<string> copy;
    readonly bool light;
    readonly bool literal;
    readonly DispatcherTimer timer;
    readonly DispatcherTimer selectionPan;
    TextPointer? selectionAnchor;
    CancellationTokenSource? parsing;
    string source = "";
    bool markdown, dirty, applying;
    bool colorEmoji;
    int revision;
    RichMessage? pending;
    int sourcePage;
    const int SourcePageLength = 16 * 1024;
    readonly List<(RichBlock Model, D.Block View)> blocks = [];
    public event Action? InteractionChanged;
    public event Action? ContentChanged;
    public event Action<string>? CopyFailed;
    public bool Interacting => !Selection.IsEmpty || IsMouseCaptureWithin || ContextMenu.IsOpen;
    public string Text => literal ? string.Concat(blocks.Select(b => b.Model.Text)) : Extract(Document.ContentStart, Document.ContentEnd).TrimEnd('\r', '\n');
    public bool HasPendingUpdate => dirty || parsing != null || pending != null;
    public ReadOnlyMessageText(bool light = false, Action<string>? copy = null, bool literal = false)
    {
        const double selectionHighlightOpacity = 0.8;
        const int bodyFontSizeDip = 16;
        const int refreshIntervalMs = 100;
        const int selectionPanIntervalMs = 40;
        this.light = light; this.literal = literal;
        this.copy = copy ?? (value => System.Windows.Clipboard.SetText(value, System.Windows.TextDataFormat.UnicodeText));
        IsReadOnly = true; IsUndoEnabled = false; AllowDrop = false; IsDocumentEnabled = true;
        BorderThickness = new(0); Padding = new(0); Background = Brushes.Transparent; Foreground = OverlayChrome.Text;
        FontFamily = new("Segoe UI"); if (!literal) FontSize = bodyFontSizeDip; FocusVisualStyle = null;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = light || literal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        IsInactiveSelectionHighlightEnabled = true;
        SelectionBrush = new SolidColorBrush(SelectionColor); SelectionOpacity = selectionHighlightOpacity;
        Document = new FlowDocument { PagePadding = new(0), ColumnWidth = double.PositiveInfinity };
        ContextMenu = new C.ContextMenu { PlacementTarget = this };
        var copyItem = new C.MenuItem { Command = ApplicationCommands.Copy, CommandTarget = this };
        copyItem.SetBinding(C.MenuItem.HeaderProperty, UiLanguage.Binding("Copy"));
        ContextMenu.Items.Add(copyItem);
        InputBindings.Add(new KeyBinding(ApplicationCommands.Copy, Key.C, ModifierKeys.Control));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) => {
            e.Handled = true;
            if (Selection.IsEmpty) return;
            try { this.copy(literal ? LiteralSelectionText : Extract(Selection.Start, Selection.End)); }
            catch (System.Runtime.InteropServices.ExternalException) { CopyFailed?.Invoke(UiLanguage.Get("CopyError")); }
        }, (_, e) => { e.CanExecute = !Selection.IsEmpty; e.Handled = true; }));
        foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Paste, ApplicationCommands.Undo, ApplicationCommands.Redo })
            CommandBindings.Add(new CommandBinding(command, (_, e) => e.Handled = true, (_, e) => { e.CanExecute = false; e.Handled = true; }));
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(refreshIntervalMs) };
        timer.Tick += async (_, _) => { timer.Stop(); await ParseAsync(); };
        selectionPan = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(selectionPanIntervalMs) };
        selectionPan.Tick += (_, _) => PanSelection();
        PreviewMouseLeftButtonDown += (_, e) => {
            selectionAnchor = GetPositionFromPoint(e.GetPosition(this), true);
            selectionPan.Start();
        };
        PreviewMouseLeftButtonUp += (_, _) => { selectionPan.Stop(); selectionAnchor = null; };
        SelectionChanged += (_, _) => { if (!applying) { CommandManager.InvalidateRequerySuggested(); Resume(); } };
        GotMouseCapture += (_, _) => InteractionChanged?.Invoke();
        LostMouseCapture += (_, _) => { selectionPan.Stop(); selectionAnchor = null; Dispatcher.BeginInvoke(new Action(Resume)); };
        ContextMenu.Opened += (_, _) => { CommandManager.InvalidateRequerySuggested(); InteractionChanged?.Invoke(); };
        ContextMenu.Closed += (_, _) => Dispatcher.BeginInvoke(new Action(Resume));
        ContextMenu.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { ContextMenu.IsOpen = false; e.Handled = true; } };
        LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => {
            if (!IsKeyboardFocusWithin && !ContextMenu.IsOpen) Selection.Select(Document.ContentStart, Document.ContentStart);
        }));
        SizeChanged += (_, _) => UpdateWidth();
        // Caret/document hydration can ask ancestors to reveal this whole message.
        // Selection-edge panning is handled locally without moving the history viewport.
        AddHandler(FrameworkElement.RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) => e.Handled = true));
        if (light) { IsHitTestVisible = false; Focusable = false; }
    }
    public void UpdateText(string value, bool isMarkdown = false)
    {
        if (literal) isMarkdown = false;
        if (source == value && markdown == isMarkdown) return;
        source = value; markdown = isMarkdown; revision++; dirty = true; pending = null;
        parsing?.Cancel();
        // Plain status and fixture text need no worker or parser.
        if (literal && !IsMouseCaptureWithin && !ContextMenu.IsOpen) { dirty = false; Apply(LiteralMessage(value)); }
        else if (!isMarkdown && !Interacting) { dirty = false; Apply(MarkdownPresentation.Parse(value, false, light)); }
        else if (!timer.IsEnabled) timer.Start();
    }
    public void FinishInteraction()
    {
        ContextMenu.IsOpen = false;
        if (IsMouseCaptureWithin) Mouse.Capture(null);
        selectionPan.Stop(); selectionAnchor = null;
        Selection.Select(Document.ContentStart, Document.ContentStart);
    }
    public void SetExperimentalRender(bool enabled)
    {
        if (colorEmoji == enabled) return;
        colorEmoji = enabled; revision++; timer.Stop(); parsing?.Cancel(); parsing = null;
        // Reuse current presentation models. No history IO or alternate stored text.
        var message = pending ?? (dirty ? (literal ? LiteralMessage(source) : MarkdownPresentation.Parse(source, markdown, light)) : new RichMessage(blocks.Select(b => b.Model).ToArray()));
        pending = null; dirty = false;
        applying = true;
        try { Document.Blocks.Clear(); blocks.Clear(); }
        finally { applying = false; }
        Apply(message);
    }
    public void RestoreBeforePaint()
    {
        // Reopening resident history must not expose an empty document for the streaming
        // debounce interval. Only empty realized documents take this bounded synchronous
        // path; streaming, paging and already displayed documents keep worker scheduling.
        if (!HasPendingUpdate || Document.Blocks.Count != 0 || Interacting) return;
        revision++; timer.Stop(); parsing?.Cancel(); parsing = null;
        dirty = false; pending = null;
        Apply(literal ? LiteralMessage(source) : MarkdownPresentation.Parse(source, markdown, light));
    }
    void PanSelection()
    {
        const int hitTestInsetDip = 1;
        const int panEdgeDip = 6;
        const int panStepDip = 24;
        const double panToleranceDip = 0.5;
        if (light || selectionAnchor == null || Mouse.LeftButton != MouseButtonState.Pressed || !IsMouseCaptureWithin || !IsVisible) {
            selectionPan.Stop(); return;
        }
        var point = Mouse.GetPosition(this);
        int direction = point.X < panEdgeDip ? -1 : point.X > ActualWidth - panEdgeDip ? 1 : 0;
        if (direction == 0 || ExtentWidth <= ViewportWidth) return;
        var offset = Math.Clamp(HorizontalOffset + direction * panStepDip, 0, Math.Max(0, ExtentWidth - ViewportWidth));
        if (Math.Abs(offset - HorizontalOffset) < panToleranceDip) return;
        ScrollToHorizontalOffset(offset); UpdateLayout();
        var end = GetPositionFromPoint(new System.Windows.Point(Math.Clamp(point.X, hitTestInsetDip, Math.Max(hitTestInsetDip, ViewportWidth - hitTestInsetDip)), Math.Clamp(point.Y, hitTestInsetDip, Math.Max(hitTestInsetDip, ActualHeight - hitTestInsetDip))), true);
        if (end != null) Selection.Select(selectionAnchor, end);
    }
    async Task ParseAsync()
    {
        if (!dirty || (literal ? IsMouseCaptureWithin || ContextMenu.IsOpen : Interacting)) return;
        var version = revision; var scope = new CancellationTokenSource(); parsing = scope;
        dirty = false;
        try {
            var model = literal ? LiteralMessage(source) : await MarkdownPresentation.ParseAsync(source, markdown, light, scope.Token);
            if (version != revision || scope.IsCancellationRequested) return;
            if (literal ? IsMouseCaptureWithin || ContextMenu.IsOpen : Interacting) pending = model; else Apply(model);
        } catch (OperationCanceledException) { }
        finally { if (parsing == scope) parsing = null; scope.Dispose(); if (dirty && !Interacting) timer.Start(); }
    }
    void Resume()
    {
        if (literal ? !IsMouseCaptureWithin && !ContextMenu.IsOpen : !Interacting) {
            if (pending != null) { var value = pending; pending = null; Apply(value); }
            if (dirty) { if (literal) { dirty = false; Apply(LiteralMessage(source)); } else timer.Start(); }
        }
        InteractionChanged?.Invoke();
    }
    static bool Same(RichBlock a, RichBlock b) => a.Kind == b.Kind && a.Level == b.Level && a.Spans.SequenceEqual(b.Spans) &&
        (a.Rows == null ? b.Rows == null : b.Rows != null && a.Rows.Length == b.Rows.Length && a.Rows.Zip(b.Rows).All(pair =>
            pair.First.Length == pair.Second.Length && pair.First.Zip(pair.Second).All(cell => cell.First.SequenceEqual(cell.Second))));
    void Apply(RichMessage message)
    {
        int start = literal ? LiteralOffset(Selection.Start) : 0;
        string selected = literal ? LiteralSelectionText : "";
        applying = true;
        try {
            // Keep stable leading blocks and replace only the changed tail, without clearing the document.
            int keep = 0;
            while (keep < blocks.Count && keep < message.Blocks.Length && Same(blocks[keep].Model, message.Blocks[keep])) keep++;
            for (int i = blocks.Count - 1; i >= keep; i--) { Document.Blocks.Remove(blocks[i].View); blocks.RemoveAt(i); }
            for (int i = keep; i < message.Blocks.Length; i++) {
                var model = message.Blocks[i]; var view = Build(model); Document.Blocks.Add(view); blocks.Add((model, view));
            }
            UpdateWidth();
            if (literal) {
                bool same = start + selected.Length <= Text.Length && Text.AsSpan(start, selected.Length).SequenceEqual(selected);
                SelectLiteral(Math.Min(start, Text.Length), same ? selected.Length : 0);
            }
        } finally { applying = false; }
        ContentChanged?.Invoke();
    }
    static RichMessage LiteralMessage(string value) => new([new("literal", [new(value)])]);
    string Extract(TextPointer start, TextPointer end) => colorEmoji ? MessageInlineText.Extract(start, end) : new TextRange(start, end).Text;
    internal int LiteralOffset(TextPointer position) => MessageInlineText.LiteralOffset(Document, position);
    internal string LiteralSelectionText {
        get { int start = LiteralOffset(Selection.Start), end = LiteralOffset(Selection.End); return Text.Substring(start, end - start); }
    }
    internal void SelectLiteral(int start, int length) => Selection.Select(MessageInlineText.LiteralPosition(Document, start), MessageInlineText.LiteralPosition(Document, start + length));
    Paragraph Paragraph(RichSpan[] spans)
    {
        var result = new Paragraph { Margin = new(0, 0, 0, ParagraphSpacingDip), LineHeight = LineHeightDip };
        foreach (var span in spans) MessageInlineText.Add(result, span, colorEmoji);
        return result;
    }
    D.Block Build(RichBlock model)
    {
        const int ruleLineHeightDip = 2;
        const int codeBlockInsetDip = 6;
        const int maximumParagraphIndentLevels = 8;
        const int paragraphIndentDip = 12;
        if (literal) { var paragraph = new Paragraph { Margin = new(0) }; MessageInlineText.Add(paragraph, new(model.Text), colorEmoji); return paragraph; }
        if (model.Kind == "source") return BuildSource(model.Text);
        if (model.Kind == "table") {
            const double tableBorderDip = 0.5;
            const int tableCellInsetDip = 8;
            var table = new D.Table { CellSpacing = 0, Margin = TableMargin };
            var rows = model.Rows!; int columns = rows.Length == 0 ? 0 : rows.Max(row => row.Length);
            for (int i = 0; i < columns; i++) table.Columns.Add(new TableColumn { Width = new GridLength(TableColumnWidthDip) });
            var group = new TableRowGroup(); table.RowGroups.Add(group);
            for (int r = 0; r < rows.Length; r++) {
                var row = new D.TableRow(); group.Rows.Add(row);
                for (int c = 0; c < columns; c++) {
                    var paragraph = Paragraph(c < rows[r].Length ? rows[r][c] : []); paragraph.Margin = new(0);
                    if (r == 0) foreach (var run in paragraph.Inlines.OfType<Run>()) run.FontWeight = FontWeights.SemiBold;
                    row.Cells.Add(new D.TableCell(paragraph) { Padding = new(tableCellInsetDip), BorderThickness = new(tableBorderDip),
                        BorderBrush = OverlayChrome.PanelBorder,
                        Background = r == 0 ? OverlayChrome.Surface : Brushes.Transparent });
                }
            }
            return table;
        }
        var text = Paragraph(model.Spans);
        if (model.Kind == "paragraph" && model.Level > 1) text.Margin = new(Math.Min(maximumParagraphIndentLevels, model.Level - 1) * paragraphIndentDip, 0, 0, ParagraphSpacingDip);
        if (model.Kind == "heading") {
            const int compactHeadingFontSizeDip = 17;
            const int headingFontSizeBaseDip = 21;
            text.FontSize = light ? compactHeadingFontSizeDip : headingFontSizeBaseDip - model.Level;
            foreach (var run in text.Inlines.OfType<Run>()) run.FontWeight = FontWeights.SemiBold;
            text.Margin = HeadingMargin;
        }
        if (model.Kind == "rule") { text.BorderBrush = OverlayChrome.PanelBorder; text.BorderThickness = RuleBorder; text.LineHeight = ruleLineHeightDip; }
        if (model.Kind is "code" or "source") { text.Background = new SolidColorBrush(CodeBackgroundColor); text.Padding = new(codeBlockInsetDip); }
        return text;
    }
    D.Block BuildSource(string value)
    {
        // Bounded fallback layout. All original source remains reachable; never silently truncate.
        int pages = Math.Max(1, (value.Length + SourcePageLength - 1) / SourcePageLength);
        sourcePage = Math.Clamp(sourcePage, 0, pages - 1);
        var section = new Section();
        void Fill()
        {
            section.Blocks.Clear();
            var panel = new C.StackPanel { Orientation = C.Orientation.Horizontal };
            var previous = new C.Button { IsEnabled = sourcePage > 0, Margin = PreviousPageMargin };
            previous.SetBinding(C.Button.ContentProperty, UiLanguage.Binding("PreviousPart"));
            var next = new C.Button { IsEnabled = sourcePage + 1 < pages, Margin = NextPageMargin };
            next.SetBinding(C.Button.ContentProperty, UiLanguage.Binding("NextPart"));
            var number = new C.TextBlock { Foreground = Foreground };
            number.SetBinding(C.TextBlock.TextProperty, UiLanguage.Binding("PartNumber", sourcePage + 1, pages));
            panel.Children.Add(previous); panel.Children.Add(number); panel.Children.Add(next);
            previous.Click += (_, _) => { sourcePage--; Fill(); ContentChanged?.Invoke(); };
            next.Click += (_, _) => { sourcePage++; Fill(); ContentChanged?.Invoke(); };
            section.Blocks.Add(new BlockUIContainer(panel));
            int start = sourcePage * SourcePageLength;
            section.Blocks.Add(Paragraph([new(value.Substring(start, Math.Min(SourcePageLength, value.Length - start)), Code:true)]));
        }
        Fill(); return section;
    }
    protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
    {
        UpdateWidth(constraint.Width);
        return base.MeasureOverride(constraint);
    }
    void UpdateWidth(double measuredWidth = double.NaN)
    {
        const double layoutToleranceDip = 0.5;
        const int minPageWidthDip = 80;
        const int pageWidthInsetDip = 4;
        const int fallbackPageWidthDip = 540;
        double available = Math.Max(minPageWidthDip, double.IsFinite(measuredWidth) ? measuredWidth - pageWidthInsetDip : ActualWidth > 0 ? ActualWidth - pageWidthInsetDip : fallbackPageWidthDip);
        double tableWidth = blocks.Where(b => b.View is D.Table).Select(b => ((D.Table)b.View).Columns.Count * (double)TableColumnWidthDip).DefaultIfEmpty(0).Max();
        double width = Math.Max(available, tableWidth);
        if (Math.Abs(Document.PageWidth - width) > layoutToleranceDip || double.IsNaN(Document.PageWidth)) Document.PageWidth = width;
        foreach (var block in blocks) if (block.View is Paragraph paragraph) {
            var margin = paragraph.Margin; double right = width - available;
            if (Math.Abs(margin.Right - right) > layoutToleranceDip) paragraph.Margin = new(margin.Left, margin.Top, right, margin.Bottom);
        }
    }
    public void ReleaseText()
    {
        revision++; timer.Stop(); parsing?.Cancel(); parsing = null; pending = null; dirty = false; source = ""; markdown = false; sourcePage = 0;
        selectionPan.Stop(); selectionAnchor = null;
        applying = true;
        try { ContextMenu.IsOpen = false; Document.Blocks.Clear(); blocks.Clear(); } finally { applying = false; }
    }
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (Parent is UIElement parent) {
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent, Source = this });
        }
        base.OnPreviewMouseWheel(e);
    }
}
