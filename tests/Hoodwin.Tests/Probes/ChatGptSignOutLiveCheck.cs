using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms.Integration;
using Hoodwin.Desktop;

namespace Hoodwin.Tests;

// Explicit live probe: ends one saved Hoodwin web session using the launcher controller.
internal static class ChatGptSignOutLiveCheck
{
    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        using var singleton = ManualProbes.AcquireApplicationMutex(out var exclusive);
        if (!exclusive) throw new IOException("Hoodwin is running. Exit Hoodwin before measuring sign-out.");
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private", "browser-profile");
        if (!Directory.Exists(profile)) throw new DirectoryNotFoundException("The installed Hoodwin browser profile is missing.");

        var timing = new StartupTiming();
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { SaveHistoryEnabled = false, ConnectOnStartup = false, DebugStartupTimingEnabled = true });
        var inert = new LifecycleSelfTest.FakeBrowser();
        var profileOwner = new BrowserProfile(profile);
        bool websiteShown = false;
        SetupBrowser OpenPicker()
        {
            var picker = new SetupBrowser(profileOwner, startupTiming: timing);
            picker.VisibleChanged += (_, _) => websiteShown |= picker.Visible;
            return picker;
        }
        var web = new ChatGptProvider(inert, inert, OpenPicker);
        using var controller = new SetupController(new(web), store, startupTiming: timing);
        using var launcherShortcuts = new OverlayHotkeys();
        using var launcher = new LauncherForm(controller, () => { }, hotkeys: launcherShortcuts);
        var view = (LauncherView)launcher.Controls.OfType<ElementHost>().Single().Child;

        var timer = Stopwatch.StartNew();
        long? browseMs = null, signOutMs = null;
        bool guestVerified = false;
        try
        {
            await controller.StartAsync(browseOnly: true);
            browseMs = timer.ElapsedMilliseconds;
            if (controller.PickerSignInRequired) throw new InvalidOperationException("The saved profile requires sign-in. No sign-out was requested.");
            check("Saved Hoodwin session is authorized for sign-out", controller.CanSignOut(web, web.DefaultScope));
            timer.Restart();
            try { await controller.SignOutAsync(web, web.DefaultScope); }
            finally { signOutMs = timer.ElapsedMilliseconds; }
            guestVerified = controller.PickerSignInRequired && !controller.SigningOut &&
                Equals(view.Primary.Content, "Sign in") && view.Primary.IsEnabled;
            check("Launcher returns to Sign in after the guest-session check", guestVerified);
            check("Logout kept the website hidden and sent no chat request", !websiteShown && inert.Requests.Count == 0);
        }
        finally
        {
            timer.Restart();
            try { await controller.PrepareExitAsync(); }
            finally
            {
                var elapsed = new { browseMs, signOutMs, exitDrainMs = timer.ElapsedMilliseconds, guestVerified, websiteShown };
                File.WriteAllText(Path.Combine(directory, "sign-out-timings.json"),
                    JsonSerializer.Serialize(elapsed, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }
}
