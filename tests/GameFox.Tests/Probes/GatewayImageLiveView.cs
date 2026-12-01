namespace GameFox.Tests;

internal static class GatewayImageLiveView
{
    internal static void CheckDisplay(string directory, string provider, ResponseContent? final, Action<string, bool> check, string? expectedReason = null, string? expectedCaption = null)
    {
        if (expectedReason == null)
            check("The specified Gateway reference produced a decoded chat image",
                final is { GenerationComplete: true, Images: [{ State: "ready", Width: > 0, Height: > 0 }] } &&
                (expectedCaption == null ? final.Text.Length == 0 : final.Text.Contains(expectedCaption, StringComparison.Ordinal)));
        else
            check("The Gateway returned the expected reason for the unavailable image",
                final is { GenerationComplete: true, Text: "", Images: [{ State: "unavailable" } denied] } && denied.UnavailableReason == expectedReason);
        if (final?.Images is not [var image]) return;
        File.WriteAllText(Path.Combine(directory, "image.txt"), $"{image.State} {image.Width}x{image.Height} {image.Bytes?.Length ?? 0} bytes {image.UnavailableReason}");
        var view = new ResponseImagesView(300);
        var picture = new ResponseImage(image.Id, image.State, image.Bytes) { UnavailableReason = image.UnavailableReason };
        picture.SetDimensions(image.Width, image.Height);
        view.Present([picture], provider: provider);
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
