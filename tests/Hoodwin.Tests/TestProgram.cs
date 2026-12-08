namespace Hoodwin.Tests;

internal static class TestProgram
{
    internal static object OverlayNotice(string text)
    {
#if HOODWIN_LOCALIZATION
        return (Hoodwin.Localization.UiMessage)text;
#else
        return text;
#endif
    }
    [STAThread]
    static int Main(string[] args)
    {
#if HOODWIN_LOCALIZATION
        if (args is ["reopen-language", var localApplicationData, var expected])
        {
            var profile = new HoodwinProfile(localApplicationData);
            using var lease = profile.Acquire();
            InitializeDesktop();
            using var host = new FixtureHost();
            bool restored = false;
            RunWindow(host, async () => restored = await LauncherChecks.ReopenLocalizedLauncherAsync(profile, expected));
            return restored ? 0 : 1;
        }
#endif
        if (Environment.GetEnvironmentVariable(CodexFixtureServer.RootVariable) is { } fixtureRoot &&
            args.FirstOrDefault() is "--version" or "app-server" or "login")
            return CodexFixtureServer.Run(args, fixtureRoot);
        if (args is ["attachment-window"]) {
            InitializeDesktop();
            using var target = new Form { Text = "Hoodwin attachment fixture", ClientSize = new(800, 600) };
            target.Shown += (_, _) => Console.WriteLine(target.Handle.ToInt64());
            Application.Run(target);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "probe") return ManualProbes.Run(args);
        if (args.Length != (args.FirstOrDefault() == "runtime-assets" ? 3 : 2)) {
            Console.Error.WriteLine("Usage: Hoodwin.Tests <group> <new group directory> [source root for runtime-assets]");
            return 3;
        }
        var directory = Directory.CreateDirectory(args[1]).FullName;
        var group = args[0];
        var report = new GroupReport(group, directory);
        try {
            if (group == "runtime-assets") {
                RuntimeAssets.Check(args[2], report);
            } else if (group == "connection-failures") {
                ConnectionFailuresSelfTest.RunAsync(directory, report.Check).GetAwaiter().GetResult();
            } else if (group is "recovery-actions" or "codex" or "hermes" or "openclaw") {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
                var task = group switch {
                    "codex" => CodexChecks.RunAsync(directory, report.Check),
                    "openclaw" => OpenClawChecks.RunAsync(directory, report.Check),
                    "hermes" => HermesChecks.RunAsync(directory, report.Check),
                    _ => RecoveryActionsSelfTest.RunAsync(directory, report.Check)
                };
                _ = task.ContinueWith(_ => dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background),
                    TaskScheduler.Default);
                System.Windows.Threading.Dispatcher.Run();
                task.GetAwaiter().GetResult();
            } else {
                InitializeDesktop();
                RunDesktopGroup(group, directory, report);
            }
        } catch (Exception error) {
            return report.Finish(error);
        }
        return report.Finish(null);
    }

    internal static void InitializeDesktop()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
    }

    static void RunDesktopGroup(string group, string directory, GroupReport report)
    {
        if (group == "layout") {
            using var form = LayoutChecks.Create(directory);
            RunWindow(form, () => LayoutChecks.RunAsync(form, report));
        } else if (group.StartsWith("webview-", StringComparison.Ordinal)) {
            using var form = new WebViewHarness(directory, report);
            RunWindow(form, () => form.RunAsync(group));
        } else if (group == "chatgpt-image-restart") {
            using var form = new FixtureHost();
            RunWindow(form, () => ChatGptReplyImageChecks.RestoreAsync(directory, report.Check));
        } else {
            using var form = new FixtureHost();
            RunWindow(form, () => ApplicationGroups.RunAsync(group, directory, report.Check));
        }
    }

    internal sealed class FixtureHost : Form
    {
        protected override bool ShowWithoutActivation => true;
        internal FixtureHost() { Opacity = 0; ShowInTaskbar = false; }
    }

    internal static void RunWindow(Form form, Func<Task> run)
    {
        Exception? failure = null;
        bool finished = false;
        form.Shown += async (_, _) => {
            try { await run(); }
            catch (Exception error) { failure = error; }
            finally { finished = true; form.Close(); }
        };
        Application.Run(form);
        if (!finished) throw new EndOfStreamException("Fixture window closed before completion.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
