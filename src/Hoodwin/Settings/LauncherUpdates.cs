using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Documents;
using System.Windows;

internal sealed partial class LauncherForm
{
    readonly CancellationTokenSource updateLifetime = new();
    ReleaseUpdates? updates;
    ReleaseResultForm? updateWindow;
    Action<Uri> openReleasePage = uri => {
        using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    };

    internal void ConnectUpdates(ReleaseUpdates service, Action<Uri>? openPage = null)
    {
        updates = service;
        if (openPage != null) openReleasePage = openPage;
        view.ReleaseLink.Click += (_, _) => OpenRelease();
        view.UpdateItem.Click += (_, _) => {
            if (updateWindow == null || updateWindow.IsDisposed)
                updateWindow = new ReleaseResultForm(OpenRelease);
            updateWindow.Display(new("UpdateChecking"));
            if (!updateWindow.Visible) updateWindow.Show(this);
            updateWindow.Activate();
            _ = RefreshUpdatesAsync();
        };
        if (!service.AutomaticCheckDue) RenderReleaseLink(service.Result);
    }

    internal void CheckForUpdatesIfDue()
    {
        if (updates?.AutomaticCheckDue == true) _ = RefreshUpdatesAsync();
    }

    async Task RefreshUpdatesAsync()
    {
        var token = updateLifetime.Token;
        try
        {
            var result = await updates!.CheckAsync(token);
            if (token.IsCancellationRequested) return;
            RenderReleaseLink(result);
            if (updateWindow is { IsDisposed: false }) updateWindow.Display(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    void RenderReleaseLink(ReleaseResult result)
    {
        view.UpdateFooter.Visibility = result.Available != null ? Visibility.Visible : Visibility.Collapsed;
        if (result.Available is { } offered)
            view.ReleaseCaption.SetBinding(Run.TextProperty, UiLanguage.Binding(result.MessageKey, offered));
    }

    void OpenRelease()
    {
        if (updates?.Result.Page is not { } page) return;
        try { openReleasePage(page); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            System.Windows.Forms.MessageBox.Show(updateWindow is { Visible: true } ? updateWindow : this,
                UiLanguage.Get("UpdateOpenFailed") + Environment.NewLine + page.AbsoluteUri,
                UiLanguage.Get("CheckUpdates"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void CloseUpdates()
    {
        updateLifetime.Cancel();
        updateLifetime.Dispose();
        updateWindow?.Dispose();
    }
}
