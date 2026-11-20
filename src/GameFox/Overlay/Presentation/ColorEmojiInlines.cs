using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;

// Shared Unicode support predicate; color drawings are created only after opt-in.
internal static class ColorEmojiInlines
{
    internal static bool CanRender(string value)
    {
        const char textPresentationSelector = '\uFE0E';
        const char zeroWidthJoiner = '\u200D';
        return !value.Contains(textPresentationSelector) && !value.EndsWith(zeroWidthJoiner) &&
            Emoji.Wpf.EmojiData.LookupByText.ContainsKey(value) && Emoji.Wpf.EmojiData.Typeface.CanRender(value);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Add(Paragraph paragraph, RichSpan span)
    {
        var pending = new StringBuilder();
        void Flush() { if (pending.Length > 0) { MessageInlineText.AddRun(paragraph, span with { Text = pending.ToString() }); pending.Clear(); } }
        var elements = StringInfo.GetTextElementEnumerator(span.Text);
        while (elements.MoveNext()) {
            string value = elements.GetTextElement();
            if (!CanRender(value)) {
                pending.Append(value); continue;
            }
            Flush();
            // Emoji.Wpf treats every non-black Foreground as a solid tint shader.
            // Opt out locally so the message's white/blue text cannot erase glyph colors.
            var inline = new Emoji.Wpf.EmojiInline { Foreground = System.Windows.Media.Brushes.Black, Text = value };
            // Follow the actual paragraph metrics, including inherited user font and headings.
            BindingOperations.SetBinding(inline, TextElement.FontSizeProperty, new System.Windows.Data.Binding(nameof(Paragraph.FontSize)) { Source = paragraph });
            inline.SetValue(MessageInlineText.SourceTextProperty, value);
            paragraph.Inlines.Add(inline);
        }
        Flush();
    }
}
