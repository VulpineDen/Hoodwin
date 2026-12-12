namespace Hoodwin.Tests;

// Read only the explicitly supplied MEDIA reference through the selected Webapp login.
internal static class HermesReceivedImageLiveCheck
{
    internal static async Task RunAsync(string directory, string address, string path, Action<string, bool> check, string? expectedReason = null)
    {
        var endpoint = HermesAccess.Endpoint(address) ?? throw new ArgumentException("Invalid Hermes URL.");
        using var access = new HermesAccess(Path.Combine(ManualProbes.ArtifactsRoot, "app", "private"));
        ResponseContent? final = null;
        await HermesResponseImages.PublishAsync("MEDIA:" + path, access, endpoint, value => final = value, default);
        await GatewayImageLiveView.CheckDisplayAsync(directory, "Hermes", final, check, expectedReason);
    }
}
