using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using Size = System.Windows.Size;
using Point = System.Windows.Point;

// An editable, plain-Unicode document. Rendering never becomes the outgoing payload.
internal sealed class ComposerText : C.RichTextBox
{
    internal static readonly DependencyProperty ExperimentalProperty = DependencyProperty.RegisterAttached(
        "Experimental", typeof(bool), typeof(ComposerText), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    bool changing, composing;
    readonly Action<string> copy;
    internal Func<System.Windows.IDataObject, bool>? PasteImage { get; set; }
    public ComposerText(Action<string>? copy = null)
    {
        this.copy = copy ?? System.Windows.Clipboard.SetText;
        Document = new FlowDocument(new Paragraph()) { PagePadding = new(0) };
        Document.Resources.Add(typeof(Paragraph), new Style(typeof(Paragraph)) { Setters = { new Setter(Block.MarginProperty, new Thickness(0)) } });
        AcceptsReturn = true; IsDocumentEnabled = false;
        HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled;
        System.Windows.DataObject.AddPastingHandler(this, OnPaste);
        System.Windows.DataObject.AddCopyingHandler(this, (_, e) => {
            e.DataObject.SetData(System.Windows.DataFormats.UnicodeText, SelectedText);
        });
        CommandManager.AddPreviewExecutedHandler(this, OnCommand);
        TextCompositionManager.AddPreviewTextInputStartHandler(this, (_, _) => composing = true);
        TextCompositionManager.AddPreviewTextInputHandler(this, (_, _) => composing = false);
        // A canceled composition also needs to leave a normalized document.
        LostKeyboardFocus += (_, _) => { composing = false; Normalize(); };
    }
    public string Text
    {
        get => ReadText();
        set {
            if (Text == value) return;
            changing = true;
            try {
                Document.Blocks.Clear(); Document.Blocks.Add(new Paragraph(new Run(value)));
                NormalizeCore(); Select(0, 0);
            } finally { changing = false; }
            // Setting a different draft is a new editing session, like TextBox.Text.
            IsUndoEnabled = false; IsUndoEnabled = true;
            base.OnTextChanged(new C.TextChangedEventArgs(TextChangedEvent, C.UndoAction.Clear));
        }
    }
    public int SelectionStart => Offset(Selection.Start);
    public int SelectionLength => Offset(Selection.End) - SelectionStart;
    public string SelectedText => Text.Substring(SelectionStart, SelectionLength);
    public void Select(int start, int length) => Selection.Select(Position(start), Position(start + length));
    public void SetExperimentalRender(bool enabled) => SetValue(ExperimentalProperty, enabled);
    IEnumerable<Inline> Leaves()
    {
        static IEnumerable<Inline> Walk(InlineCollection inlines) {
            foreach (var inline in inlines) {
                if (inline is Span span) { foreach (var child in Walk(span.Inlines)) yield return child; }
                else yield return inline;
            }
        }
        return Document.Blocks.OfType<Paragraph>().SelectMany(p => Walk(p.Inlines));
    }
    static string Source(Inline inline) => inline switch { Run run => run.Text, ComposerGlyph glyph => glyph.Text, LineBreak => "\r\n", _ => "" };
    string ReadText() => string.Concat(Leaves().Select(Source));
    int Offset(TextPointer position)
    {
        int offset = 0;
        foreach (var inline in Leaves()) {
            if (position.CompareTo(inline.ContentStart) <= 0) break;
            if (inline is Run run && position.CompareTo(run.ContentEnd) < 0) return offset + run.ContentStart.GetOffsetToPosition(position);
            offset += Source(inline).Length;
        }
        return offset;
    }
    TextPointer Position(int offset)
    {
        foreach (var inline in Leaves()) {
            int length = Source(inline).Length;
            if (offset <= length) return inline is Run run ? run.ContentStart.GetPositionAtOffset(offset)! : offset == 0 ? inline.ElementStart : inline.ElementEnd;
            offset -= length;
        }
        return Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
    }
    internal void InsertPlainText(string value)
    {
        BeginChange();
        try {
            var start = Selection.Start;
            Selection.Text = "";
            // Run preserves LF/CRLF, tabs and trailing newlines verbatim in one paragraph.
            var run = new Run(value, start);
            CaretPosition = run.ContentEnd;
        } finally { EndChange(); }
    }
    void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (!e.IsDragDrop && PasteImage?.Invoke(e.SourceDataObject) == true) return;
        if (e.DataObject.GetDataPresent(System.Windows.DataFormats.UnicodeText) &&
            e.DataObject.GetData(System.Windows.DataFormats.UnicodeText) is string value) InsertPlainText(value);
    }
    void OnCommand(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut) {
            e.Handled = true;
            if (SelectionLength == 0) return;
            try { copy(SelectedText); }
            catch (System.Runtime.InteropServices.ExternalException) { return; }
            if (e.Command == ApplicationCommands.Cut) InsertPlainText("");
        } else if (e.Command == EditingCommands.EnterParagraphBreak || e.Command == EditingCommands.EnterLineBreak) {
            e.Handled = true; InsertPlainText("\r\n");
        } else if (e.Command is RoutedUICommand command && command.OwnerType == typeof(EditingCommands) &&
            (command.Name.StartsWith("Toggle") && command != EditingCommands.ToggleInsert || command.Name.Contains("Font") ||
             command.Name.StartsWith("Align") || command.Name.Contains("Indent") || command.Name.Contains("List"))) e.Handled = true;
    }
    protected override void OnTextChanged(C.TextChangedEventArgs e)
    {
        if (changing) return;
        // Native undo/redo restores the original runs and source-bearing glyphs together.
        if (!composing && e.UndoAction is not C.UndoAction.Undo and not C.UndoAction.Redo) Normalize();
        foreach (var glyph in Leaves().OfType<ComposerGlyph>()) glyph.RefreshVisual();
        base.OnTextChanged(e);
    }
    void Normalize()
    {
        if (changing || composing) return;
        changing = true;
        BeginChange();
        try { NormalizeCore(); }
        finally { EndChange(); changing = false; }
    }
    void NormalizeCore()
    {
        string value = Text;
        int start = SelectionStart, length = SelectionLength;
        var desired = new Dictionary<int, string>();
        var elements = StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext()) {
            string part = elements.GetTextElement();
            if (ColorEmojiInlines.CanRender(part)) desired[elements.ElementIndex] = part;
        }
        var existing = new List<(ComposerGlyph Glyph, int Offset)>();
        int offset = 0;
        foreach (var inline in Leaves()) { if (inline is ComposerGlyph glyph) existing.Add((glyph, offset)); offset += Source(inline).Length; }
        bool changed = false;
        foreach (var (glyph, at) in existing) {
            if (desired.TryGetValue(at, out var same) && same == glyph.Text) { desired.Remove(at); continue; }
            var run = new Run(glyph.Text, glyph.ElementStart);
            if (glyph.Parent is Paragraph paragraph) paragraph.Inlines.Remove(glyph);
            else if (glyph.Parent is Span span) span.Inlines.Remove(glyph);
            changed = true;
        }
        foreach (var (at, part) in desired.OrderByDescending(pair => pair.Key)) {
            var first = Position(at); var last = Position(at + part.Length);
            new TextRange(first, last).Text = "";
            _ = new ComposerGlyph(part, first);
            changed = true;
        }
        if (changed) Select(start, length);
    }
}

// WPF may restore an embedded visual as an empty Grid during undo. Keep that native
// root and reconstruct its presentation from Text, without replacing a document node.
public sealed class ComposerGlyph : InlineUIContainer
{
    M.ImageSource? colorImage, monoImage;
    string renderedText = "";
    double renderedSize;
    M.Brush? renderedForeground;
    Size colorSize, monoSize;
    public ComposerGlyph() { Child = new C.Grid { IsHitTestVisible = false }; BaselineAlignment = BaselineAlignment.TextBottom; }
    internal ComposerGlyph(string text, TextPointer position) : this() { Text = text; position.Paragraph!.Inlines.InsertBefore(new Run("", position), this); }
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(ComposerGlyph), new PropertyMetadata(""));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public new C.Grid Child { get => (C.Grid)base.Child; private set => base.Child = value; }
    public bool ShouldSerializeChild() => false;
    protected override bool ShouldSerializeProperty(DependencyProperty property) => property == TextProperty && base.ShouldSerializeProperty(property);
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (base.Child is not C.Grid) return;
        if (e.Property == TextProperty || e.Property == FontSizeProperty || e.Property == ForegroundProperty || e.Property == ComposerText.ExperimentalProperty) RefreshVisual();
    }
    internal bool IsColor => (bool)GetValue(ComposerText.ExperimentalProperty) && ReferenceEquals(Child.Children.OfType<C.Image>().FirstOrDefault()?.Source, colorImage);
    internal void RefreshVisual()
    {
        var image = Child.Children.OfType<C.Image>().FirstOrDefault();
        if (image == null) { image = new C.Image { IsHitTestVisible = false }; Child.Children.Add(image); }
        if (renderedText != Text || renderedSize != FontSize || renderedForeground != Foreground) {
            renderedText = Text; renderedSize = FontSize; renderedForeground = Foreground; colorImage = monoImage = null;
        }
        bool enabled = (bool)GetValue(ComposerText.ExperimentalProperty);
        if (enabled && Text.Length > 0) {
            if (colorImage == null) {
                var glyph = new Emoji.Wpf.EmojiInline { Foreground = M.Brushes.Black, FontSize = FontSize, Text = Text };
                colorImage = glyph.Child.Source; colorSize = new(glyph.Child.Width, glyph.Child.Height);
            }
            image.Source = colorImage; image.Width = colorSize.Width; image.Height = colorSize.Height;
        } else {
            if (monoImage == null) {
                var formatted = new M.FormattedText(Text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                    new M.Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), FontSize, Foreground, M.VisualTreeHelper.GetDpi(Child).PixelsPerDip);
                var drawing = new M.DrawingGroup();
                // Keep the natural text origin and advance, including transparent margins.
                monoSize = new(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
                using (var context = drawing.Open()) {
                    context.DrawRectangle(M.Brushes.Transparent, null, new Rect(new Point(), monoSize));
                    context.DrawText(formatted, new Point());
                }
                monoImage = new M.DrawingImage(drawing); monoImage.Freeze();
            }
            image.Source = monoImage; image.Width = monoSize.Width; image.Height = monoSize.Height;
        }
    }
}
