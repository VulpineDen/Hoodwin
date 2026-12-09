#if HOODWIN_SHARED_PROFILE && HOODWIN_LOCALIZATION
namespace Hoodwin.Tests;

internal static class InstallerExitChecks
{
    // Run the packaged application context with an isolated profile, local offline provider and test mutex.
    internal static int RunPlayer(string directory, string mode, string mutexName)
    {
        using var instance = new Mutex(true, mutexName, out bool first);
        if (!first) return 1;
        var profile = new HoodwinProfile(directory);
        using var lease = profile.Acquire();
        new SettingsStore(profile.Settings).Save(new HoodwinSettings {
            LastLauncherProvider = HermesProvider.Id, LastHermesUrl = "http://127.0.0.1:1", UiLanguage = "uk"
        });
        using var app = ManualProbes.OfflineApplication(profile);
        using var ready = new System.Windows.Forms.Timer { Interval = 100 };
        bool reported = false;
        ready.Tick += (_, _) => {
            if (reported)
            {
                if (File.Exists(Path.Combine(directory, "manual-exit"))) { ready.Stop(); app.ExitThread(); }
                return;
            }
            var launcher = Application.OpenForms.OfType<LauncherForm>().FirstOrDefault(f => f.Visible);
            if (launcher == null) return;
            reported = true;
            if (mode != "visible") launcher.Hide();
            File.WriteAllText(Path.Combine(directory, "ready"), launcher.Visible ? "visible" : "tray");
            if (mode == "unresponsive")
            {
                using var resume = new EventWaitHandle(false, EventResetMode.ManualReset, mutexName + ".Resume");
                resume.WaitOne(TimeSpan.FromMinutes(1));
            }
        };
        ready.Start();
        Application.Run(app);
        File.WriteAllText(Path.Combine(directory, "exited"), "orderly application exit");
        return 0;
    }
}
#endif
