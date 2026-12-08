internal sealed record ReceivedImage(string Id, string State, byte[]? Bytes = null, int Width = 0, int Height = 0, string? UnavailableReason = null)
{
    internal ImageNotice? Notice { get; init; }
    // The history cache takes ownership of delivered bytes. Subsequent snapshots use the stable ID.
    public byte[]? Bytes { get; private set; } = Bytes;
    internal bool TransferToHistory { get; init; }
    public byte[]? TakeHistoryBytes()
    {
        var bytes = Bytes;
        if (TransferToHistory) Bytes = null;
        return bytes;
    }
    internal static ReceivedImage FromBytes(string id, byte[] bytes)
    {
        if (bytes.Length > ImageSelection.MaxBytes)
            return new(id, "unavailable");
        var size = ImagePixels.Dimensions(bytes);
        _ = ImagePixels.Decode(bytes, size.Width, size.Height, ImagePixels.DecodeEdge(id));
        return new(id, "ready", bytes, size.Width, size.Height) { TransferToHistory = true };
    }

    public int TextOffset { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri? PublicSource { get; init; }
}
internal sealed record ResponseContent(string Text, ReceivedImage[] Images, bool GenerationComplete = false, bool Markdown = false)
{
    public ActivitySignal? Activity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<ReceivedImage, CancellationToken, Task<ReceivedImage>>? ReadRenderedImage { get; init; }
    public static implicit operator ResponseContent(string text) => new(text, []);
}
