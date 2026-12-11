// Literal-role adapter; the shared renderer owns document, interaction, Copy and release.
internal sealed class SelectableHistoryText(Action<string>? copy = null) : ReadOnlyMessageText(copy: copy, literal: true);
