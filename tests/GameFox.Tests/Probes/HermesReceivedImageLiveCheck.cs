namespace GameFox.Tests;

// Read only the explicitly supplied MEDIA reference through the selected Webapp login.
internal static class HermesReceivedImageLiveCheck
{
    internal static async Task RunAsync(string directory, string address, string path, Action<string, bool> check, string? expectedReason = null)
    {
        var endpoint = HermesAccess.Endpoint(address) ?? throw new ArgumentException("Invalid Hermes URL.");
        using var access = new HermesAccess(Path.Combine(ManualProbes.ArtifactsRoot, "app", "private"));
        ResponseContent? final = null;
        await HermesResponseImages.PublishAsync("MEDIA:" + path, access, endpoint, value => final = value, default);
        if (expectedReason == null)
            check("The specified Gateway reference produced a decoded chat image",
                final is { GenerationComplete: true, Text: "", Images: [{ State: "ready", Width: > 0, Height: > 0 }] });
        else
            check("The Gateway returned the expected reason for the unavailable image",
                final is { GenerationComplete: true, Text: "", Images: [{ State: "unavailable" } denied] } && denied.UnavailableReason == expectedReason);
        if (final?.Images is not [var image]) return;
        File.WriteAllText(Path.Combine(directory, "image.txt"), $"{image.State} {image.Width}x{image.Height} {image.Bytes?.Length ?? 0} bytes");
        var view = new ResponseImagesView(300);
        var picture = new ResponseImage(image.Id, image.State, image.Bytes) { UnavailableReason = image.UnavailableReason };
        picture.SetDimensions(image.Width, image.Height);
        view.Present([picture], provider: "Hermes");
        var window = new System.Windows.Window { Content = view, ShowActivated = false, ShowInTaskbar = false,
            Opacity = 0, Width = 440, Height = 320 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var slot = view.Children.OfType<HistoryImageSlot>().Single();
            if (expectedReason == null)
                check("The shared chat image slot displays the Gateway image", slot.ShowingImage);
            else
            {
                var panel = ((System.Windows.Controls.Grid)slot.Child).Children.OfType<System.Windows.Controls.StackPanel>().Single();
                var caption = panel.Children.OfType<System.Windows.Controls.TextBlock>().Single();
                check("The chat slot displays the expected explanation", caption.IsVisible && caption.Text == expectedReason);
            }
        }
        finally { window.Close(); }
    }
}
