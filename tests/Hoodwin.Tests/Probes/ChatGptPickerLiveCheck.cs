using System.Diagnostics;
using System.Windows.Forms.Integration;
using Hoodwin.Desktop;

namespace Hoodwin.Tests;

// Uses only the installed WebView's picker. All launcher settings and other providers are isolated.
internal static class ChatGptPickerLiveCheck
{
    // Called in a second process with the isolated settings from a completed picker probe.
    internal static async Task CheckRestartAsync(string directory, string previousRun, Action<string, bool> check)
    {
        var path = Path.Combine(directory, "settings.json");
        File.Copy(Path.Combine(previousRun, "settings.json"), path);
        var store = new SettingsStore(path);
        var saved = store.Load();
        var scope = ChatGptProvider.SignedInAccount;
        var id = saved.LauncherChoice(scope.ProviderId)?.ChatId;
        check("First process saved an unconnected ChatGPT choice", id != null && saved.ConversationId == null && saved.LastLauncherProvider == scope.ProviderId);
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private", "browser-profile");
        if (!Directory.Exists(profile)) throw new DirectoryNotFoundException("The installed Hoodwin profile is missing.");
        using var host = new SetupBrowser(profile);
        var inert = new LifecycleSelfTest.FakeBrowser();
        var providers = new ProviderCatalog(new ChatGptProvider(inert, inert, host.CreateSibling));
        using var controller = new SetupController(providers, store);
        using var formShortcuts = new OverlayHotkeys();
        using var form = new LauncherForm(controller, () => { }, hotkeys: formShortcuts) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        try
        {
            await controller.StartAsync(browseOnly: true);
            var view = (LauncherView)form.Controls.OfType<ElementHost>().Single().Child;
            check("Fresh process verifies sign-in and restores the exact saved chat in the launcher",
                controller.PickerReady && controller.PickerScope == scope && view.Conversation.SelectedItem is ChatChoice row && row.Id == id && view.Primary.IsEnabled);
            check("Restoring does not create a chat or start an exchange",
                view.NewChat.IsChecked == false && !controller.LauncherConnected && inert.Requests.Count == 0);
        }
        finally { await controller.PrepareExitAsync(); }
    }

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var profile = new BrowserProfile(Path.Combine(ManualProbes.ArtifactsRoot, "app", "private", "browser-profile"));
        if (!Directory.Exists(profile.Path)) throw new DirectoryNotFoundException("The installed Hoodwin profile is missing.");
        var watch = Stopwatch.StartNew();
        void Note(string line) => File.AppendAllText(Path.Combine(directory, "timings.txt"), $"{watch.ElapsedMilliseconds}ms {line}{Environment.NewLine}");
        using var gateway = new HermesFixture(false);
        var inert = new LifecycleSelfTest.FakeBrowser();
        var web = new ChatGptProvider(inert, inert, () => new SetupBrowser(profile, configure: core =>
        {
            core.NavigationStarting += (_, e) => Note(new Uri(e.Uri).AbsolutePath.StartsWith("/c/") ? "navigate conversation" : "navigate other");
            core.DOMContentLoaded += (_, _) => Note("DOM loaded");
            core.NavigationCompleted += (_, e) => Note("navigation completed " + e.WebErrorStatus);
        }));
        var providers = new ProviderCatalog(web, new HermesProvider(new HermesAccess(directory, gateway.Handler())));
        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new() { LastHermesUrl = gateway.Url.AbsoluteUri });
        using var controller = new SetupController(providers, settings);
        using var formShortcuts = new OverlayHotkeys();
        using var form = new LauncherForm(controller, () => { }, hotkeys: formShortcuts) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var view = (LauncherView)form.Controls.OfType<ElementHost>().Single().Child;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        async Task Until(Func<bool> done)
        {
            while (!done()) await Task.Delay(50, deadline.Token);
        }
        bool ready = false;
        controller.Changed += () =>
        {
            if (controller.PickerScope != web.DefaultScope || ready == controller.PickerReady) return;
            ready = controller.PickerReady;
            Note($"authorized={ready} rows={controller.PickerChats.Count}");
        };
        try
        {
            await controller.StartAsync(browseOnly: true).WaitAsync(deadline.Token);
            Note($"startup ready={controller.PickerReady} signIn={controller.PickerSignInRequired} failed={controller.PickerFailed}");
            check("Saved WebView profile reaches signed-in state", controller.PickerReady);
            while (controller.PickerChats.Count == 0)
            {
                await Task.Delay(250, deadline.Token);
                await controller.MonitorAsync().WaitAsync(deadline.Token);
            }
            var selected = controller.PickerChats.Last();
            view.Conversation.SelectedItem = selected;
            check("A listed conversation can be prepared", view.Primary.IsEnabled && Equals(view.Conversation.SelectedItem, selected));
            for (int visit = 1; visit <= 3; visit++)
            {
                view.Provider.SelectedIndex = 1;
                await Until(() => controller.PickerScope.ProviderId == HermesProvider.Id && controller.PickerReady && !controller.PickerBusy);
                Note($"return {visit} start");
                view.Provider.SelectedIndex = 0;
                await Until(() => controller.PickerScope == web.DefaultScope && !controller.PickerBusy && (controller.PickerReady || controller.PickerFailed || controller.PickerSignInRequired));
                Note($"return {visit} rows={controller.PickerChats.Count} restored={view.Conversation.SelectedItem is ChatChoice c && c.Id == selected.Id}");
                check($"Return {visit} restores the same live chat", view.Primary.IsEnabled && view.Conversation.SelectedItem is ChatChoice row && row.Id == selected.Id);
            }
            using var directHost = new SetupBrowser(profile);
            using var direct = new ChatGptProvider(inert, inert, () => directHost).OpenPicker();
            await direct.InitializeAsync(deadline.Token);
            var target = await direct.OpenAsync(web.DefaultScope, selected.Id, deadline.Token);
            var markers = await directHost.BrowserControl.CoreWebView2.ExecuteScriptAsync("""
                (() => ({main:!!document.querySelector('main'), author:!!document.querySelector('[data-message-author-role]'),
                    unit:!!document.querySelector('[data-chatgpt-search-unit-key]'), turn:!!document.querySelector('[data-turn-key]'),
                    mainUnit:!!document.querySelector('main [data-chatgpt-search-unit-key]'), mainTurn:!!document.querySelector('main [data-turn-key]'),
                    composer:!!document.querySelector('form[data-composer-placement="thread"]')}))()
                """);
            Note($"direct state={target?.State ?? "timeout"} exact={target?.Matches(selected.Id)} markers={markers}");
            check("A direct link to the same live conversation is recognized", target is { State: "signedIn", WaitingForThread: false } && target.Matches(selected.Id));
            check("Browsing never starts an exchange", inert.Requests.Count == 0);
        }
        finally { await controller.PrepareExitAsync(); }
    }
}
