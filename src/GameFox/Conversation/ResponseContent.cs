internal sealed record ReceivedImage(string Id, string State, byte[]? Bytes = null, int Width = 0, int Height = 0, string? UnavailableReason = null);
internal sealed record ResponseContent(string Text, ReceivedImage[] Images, bool GenerationComplete = false, bool Markdown = false)
{
    // Eight rendered images and one overflow marker.
    internal const int MaxRenderedImages = 8;
    internal const int MaxImageEntries = MaxRenderedImages + 1;
    public static implicit operator ResponseContent(string text) => new(text, []);
}
