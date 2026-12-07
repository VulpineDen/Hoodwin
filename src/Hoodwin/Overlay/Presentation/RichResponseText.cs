// Assistant/light-popup role adapter over the common read-only message renderer.
internal sealed class RichResponseText(bool light = false, Action<string>? copy = null)
    : ReadOnlyMessageText(light: light, copy: copy);
