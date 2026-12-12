#if HOODWIN_SHARED_PROFILE
using System.Drawing.Imaging;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Hoodwin.Tests;

// Run create and reopen in separate processes, including from a replaced runtime.
// The supplied synthetic local-app-data folder always lives inside the probe's artifacts.
internal static class ReleaseProfileChecks
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";

    internal static async Task RunAsync(string artifacts, string evidence, bool create, Action<string, bool> check)
    {
        var profile = new HoodwinProfile(Path.Combine(artifacts, "local-app-data"));
        var marker = "Synthetic profile " + Path.GetFileName(artifacts);
        check("The requested synthetic profile starts in the expected state", Directory.Exists(profile.Root) != create);
        using var owner = profile.Acquire();
        bool rejected = false;
        try { using var other = profile.Acquire(); }
        catch (IOException) { rejected = true; }
        check("Another writer cannot open the same profile", rejected);

        var settings = new SettingsStore(profile.Settings);
        var initial = settings.Load();
        check("The preference matches this stage of the upgrade", initial.UseCtrlEnterToSend != create);
        var access = new OpenClawAccess(profile.Providers);
        var endpoint = new Uri("wss://fixture.example/");
        var codex = new CodexProvider(new CodexCli(), profile.Root, profile.Temporary);
        var workspaceFile = Path.Combine(codex.DefaultWorkingDirectory, "player-file.txt");
        if (create) {
            access.SaveCredential(endpoint, "token", marker);
            codex.EnsureDefaultWorkingDirectory();
            File.WriteAllText(workspaceFile, marker);
        }
        check("The gateway grant and the player's default Codex workspace survive",
            access.MediaCredential(endpoint) == marker && File.ReadAllText(workspaceFile) == marker);
        using var user = new UserConversation(new Stage3SelfTest.FakeBrowser(), profile);
        user.Load();
        await user.BeginSessionAsync();
        if (create) {
            check("A fresh history is empty", user.History.Count == 0);
            settings.Save(initial with { UseCtrlEnterToSend = true });
            using var bitmap = new Bitmap(2, 2);
            bitmap.SetPixel(0, 0, Color.Orange);
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            await user.SendAsync(Chat, marker, CancellationToken.None, new(Game: "fixture-game"),
                image: new(png.ToArray(), "fixture.png", "image/png", "fixture"));
        }
        var turn = user.History.Single();
        await user.Buffer.LoadTextAsync(turn, CancellationToken.None);
        using var image = new MemoryStream((await user.Buffer.Images.ExportAsync(turn.SentImage!))!);
        using var decoded = new Bitmap(image);
        check("The retained turn and its original pixels are readable", turn.Text == marker && decoded.GetPixel(0, 0).ToArgb() == Color.Orange.ToArgb());
        check("The saved feed and receipt use separate directories",
            File.Exists(Path.Combine(profile.Root, "saved-history", "feed", "index.json")) &&
            File.Exists(Path.Combine(profile.Recovery, "user-journal.json")));

        if (create) {
            using (var session = new SessionHistoryStore(profile.HistorySpill, 4096)) {
                var file = session.WriteText("session only", "fixture");
                SessionHistoryStore.CleanOrphans(profile.HistorySpill);
                check("Pages belonging to a live session survive cleanup", File.Exists(file));
            }
            check("Orderly close releases the session pages", !Directory.EnumerateFileSystemEntries(profile.HistorySpill).Any());
            // This process exits with the lease. The next launch must reclaim its pages.
            var interrupted = new SessionHistoryStore(profile.HistorySpill, 4096);
            interrupted.WriteText("interrupted session", "fixture");
            AppDomain.CurrentDomain.ProcessExit += (_, _) => GC.KeepAlive(interrupted);
        } else {
            check("Startup reclaimed the interrupted session", !Directory.EnumerateFileSystemEntries(profile.HistorySpill).Any());
        }
        await CheckBrowserAsync(profile, evidence, marker, create, check);
        await user.Buffer.CloseAsync();

        // Exercise the real launcher with its normal composition and a local fixture gateway.
        using var gateway = new OpenClawFixture();
        settings.Save(settings.Load() with { LastLauncherProvider = OpenClawProvider.Id, LastOpenClawUrl = gateway.Url.AbsoluteUri, DebugStartupTimingEnabled = true });
        var staging = Directory.CreateDirectory(Path.Combine(profile.Temporary, "codex-input")).FullName;
        var unused = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".png");
        var reading = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".jpg");
        var unrelated = Path.Combine(staging, "keep.txt");
        File.WriteAllBytes(unused, [1]);
        using var reader = File.Create(reading);
        File.WriteAllText(unrelated, "outside the staging filename contract");
        var timing = new FileInfo(Path.Combine(profile.Diagnostics, "startup-timing.jsonl"));
        long before = timing.Exists ? timing.Length : 0;
        using var app = ManualProbes.OfflineApplication(profile);
        await OpenClawChecks.Until(() => {
            timing.Refresh();
            return timing.Exists && timing.Length > before && Application.OpenForms.OfType<LauncherForm>().Any(window => window.Visible);
        });
        check("The launcher opened and wrote its startup diagnostic in the profile", timing.Length > before);
        check("Codex removes only abandoned staged images", !File.Exists(unused) && File.Exists(reading) && File.Exists(unrelated));
        var exited = new TaskCompletionSource();
        app.ThreadExit += (_, _) => exited.TrySetResult();
        app.ExitThread();
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
        check("The launcher exits with its preference intact", settings.Load().UseCtrlEnterToSend);
    }

    static async Task CheckBrowserAsync(HoodwinProfile profile, string evidence, string marker, bool create, Action<string, bool> check)
    {
        File.WriteAllText(Path.Combine(evidence, "marker.html"), "<title>Local profile fixture</title>");
        using var view = new WebView2();
        Application.OpenForms.OfType<TestProgram.FixtureHost>().Single().Controls.Add(view);
        var env = await CoreWebView2Environment.CreateAsync(null, profile.Browser);
        await view.EnsureCoreWebView2Async(env);
        var core = view.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping("profile.example", evidence, CoreWebView2HostResourceAccessKind.DenyCors);
        var loaded = new TaskCompletionSource<bool>();
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.Navigate("https://profile.example/marker.html");
        check("WebView2 loaded the local fixture", await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        if (create) {
            check("A new browser profile has no previous marker",
                await core.ExecuteScriptAsync("localStorage.getItem('marker')") == "null");
            await core.ExecuteScriptAsync($"localStorage.setItem('marker', {JsonSerializer.Serialize(marker)})");
        }
        check("The isolated WebView2 profile contains the expected marker",
            JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("localStorage.getItem('marker')")) == marker);
    }
}
#endif
