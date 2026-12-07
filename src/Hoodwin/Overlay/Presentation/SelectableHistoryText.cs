using System.Windows;
using System.Windows.Documents;

// Literal-role adapter; document, interaction, Copy and release belong to the shared renderer.
internal sealed class SelectableHistoryText(Action<string>? copy = null) : ReadOnlyMessageText(copy: copy, literal: true)
{
    public int SelectionStart => LiteralOffset(Selection.Start);
    public int SelectionLength => LiteralOffset(Selection.End) - SelectionStart;
    public string SelectedText => LiteralSelectionText;
    public void Select(int start, int length) => SelectLiteral(start, length);
    public Rect GetRectFromCharacterIndex(int index) => MessageInlineText.LiteralPosition(Document, index).GetCharacterRect(LogicalDirection.Forward);
}
