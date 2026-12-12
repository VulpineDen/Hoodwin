using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hoodwin.Desktop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class HermesSignInDriver
{
    internal static HermesSignInFeedback Feedback(Form dialog) => dialog.Controls.OfType<ElementHost>()
        .Select(host => host.Child).OfType<HermesSignInFeedback>().Single();

    internal static async Task<WebView2> WaitForDashboardNavigationAsync(Form dialog, Uri endpoint,
        Func<Task> navigate, CancellationToken token)
    {
        var core = dialog.Controls.OfType<WebView2>().Single().CoreWebView2;
        var login = new Uri(endpoint, "login").GetLeftPart(UriPartial.Path);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigation = null;
        void Starting(object? sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (new Uri(args.Uri).GetLeftPart(UriPartial.Path) == login) navigation = args.NavigationId;
        }
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (args.NavigationId == navigation && args.IsSuccess && args.HttpStatusCode == 200) loaded.TrySetResult();
        }
        // Reload can keep the previous form and URL visible until the replacement document commits.
        core.NavigationStarting += Starting;
        core.NavigationCompleted += Completed;
        try
        {
            await navigate();
            await loaded.Task.WaitAsync(token);
            return await WaitForDashboardAsync(dialog, endpoint, token);
        }
        finally
        {
            core.NavigationStarting -= Starting;
            core.NavigationCompleted -= Completed;
        }
    }

    internal static async Task<WebView2> WaitForDashboardAsync(Form dialog, Uri endpoint, CancellationToken token)
    {
        var view = dialog.Controls.OfType<WebView2>().Single();
        var login = new Uri(endpoint, "login").GetLeftPart(UriPartial.Path);
        while (view.Source?.GetLeftPart(UriPartial.Path) != login || view.CoreWebView2 == null ||
               await view.CoreWebView2.ExecuteScriptAsync("!!document.getElementById('fixture-login')") != "true")
            await Task.Delay(20, token);
        return view;
    }

    internal static void UseLink(Form dialog, string link)
    {
        var footer = dialog.Controls.OfType<ElementHost>().Select(host => host.Child).OfType<HermesLaunchLink>().Single();
        footer.Link.Password = link;
        footer.Redeem.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }

    internal static Task SubmitFixtureFormAsync(WebView2 view) =>
        view.CoreWebView2.ExecuteScriptAsync("document.getElementById('fixture-login').requestSubmit()");

    internal static async Task CaptureAsync(Form dialog, WebView2 view, string path)
    {
        using var page = new MemoryStream();
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, page);
        page.Position = 0;
        var image = BitmapFrame.Create(page, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var window = new DrawingVisual();
        static System.Windows.Rect Bounds(Control control) => new(control.Left, control.Top, control.Width, control.Height);
        using (var drawing = window.RenderOpen())
        {
            drawing.DrawImage(image, Bounds(view));
            foreach (var host in dialog.Controls.OfType<ElementHost>().Where(host => host.Visible))
                drawing.DrawRectangle(new VisualBrush(host.Child), null, Bounds(host));
        }
        var client = new RenderTargetBitmap(dialog.ClientSize.Width, dialog.ClientSize.Height, 96, 96, PixelFormats.Pbgra32);
        client.Render(window);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(client));
        using var output = File.Create(path);
        png.Save(output);
    }
}
