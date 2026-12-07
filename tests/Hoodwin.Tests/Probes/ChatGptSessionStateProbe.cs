using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Hoodwin.Tests;

// Inspect the home page after a live sign-out. This probe invokes no account actions.
internal static class ChatGptSessionStateProbe
{
    const string Inspect = """
        (() => {
          const home = location.origin === 'https://chatgpt.com' && location.pathname === '/';
          const login = (location.origin === 'https://chatgpt.com' && /^\/auth\/login\/?$/.test(location.pathname)) ||
            (location.origin === 'https://auth.openai.com' && /^\/(?:log-in|login|u\/login\/identifier)(?:\/|$)/.test(location.pathname));
          const has = (selector, root = document) => [...root.querySelectorAll(selector)]
            .some(node => node.getClientRects().length && getComputedStyle(node).visibility !== 'hidden');
          const profile = home && has('[data-testid="accounts-profile-button"],[data-testid="profile-button"],button[aria-label="Open profile menu"],button[aria-label="Открыть меню профиля"]');
          const composer = home && has('#prompt-textarea,form[data-composer-placement] [role="textbox"]');
          const guestButton = home && has('[data-testid="login-button"],[data-testid="signup-button"]');
          const guestLink = home && has('a[href="/auth/login"],a[href^="/auth/login?"],a[href="https://chatgpt.com/auth/login"]');
          const guestLabel = home && [...document.querySelectorAll('header,[role="banner"],nav')].some(region => {
            if (region.closest('aside,[data-testid*="sidebar"],[data-message-author-role],article') ||
                region.querySelector('a[href^="/c/"]')) return false;
            return [...region.querySelectorAll('button,[role="button"],a[href="/auth/login"],a[href="/auth/signup"]')]
              .some(node => node.getClientRects().length && getComputedStyle(node).visibility !== 'hidden' &&
                /^(log in|sign in|sign up|войти|зарегистрироваться)$/i.test((node.getAttribute('aria-label') || node.innerText || '').trim()));
          });
          const identifier = login && has('input[type="email"],input[autocomplete~="username"]');
          const challenge = has('#challenge-stage,#challenge-running,iframe[src*="challenges.cloudflare.com"]') ||
            /just a moment|verify you are human|checking your browser/i.test(document.title);
          const guest = guestButton || guestLink || guestLabel || identifier;
          const state = challenge ? 'verification' : guest && profile ? 'ambiguous' : guest ? 'guest' :
            profile && composer ? 'authorized' : 'unknown';
          return { state, home, login, profile, composer, guestButton, guestLink, guestLabel, identifier, challenge };
        })()
        """;

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        using var singleton = new Mutex(true, @"Local\Hoodwin.Stage1", out var exclusive);
        if (!exclusive) throw new IOException("Hoodwin is running. Exit Hoodwin before checking the session.");
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private", "browser-profile");
        if (!Directory.Exists(profile)) throw new DirectoryNotFoundException("The installed Hoodwin browser profile is missing.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var host = new Form { Width = 1100, Height = 800, ShowInTaskbar = false };
        using var browser = new WebView2 { Dock = DockStyle.Fill };
        host.Controls.Add(browser);
        _ = host.Handle;
        _ = browser.Handle;
        var env = await CoreWebView2Environment.CreateAsync(null, profile).WaitAsync(timeout.Token);
        await browser.EnsureCoreWebView2Async(env).WaitAsync(timeout.Token);
        var core = browser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        bool blocked = false;
        core.NavigationStarting += (_, e) => {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort &&
                (u.Host == "chatgpt.com" && u.AbsolutePath.TrimEnd('/') is "" or "/auth/login" ||
                 u.Host == "auth.openai.com" && u.AbsolutePath.TrimEnd('/') is "/log-in" or "/login" or "/u/login/identifier")) return;
            blocked = e.Cancel = true;
        };
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        var timer = Stopwatch.StartNew();
        core.Navigate("https://chatgpt.com/");
        bool success = await loaded.Task.WaitAsync(timeout.Token);
        long loadedMs = timer.ElapsedMilliseconds;
        string? previous = null;
        string state = "unknown";
        long lastChange = loadedMs;
        long? firstProductionGuestMs = null;
        string? productionState = null;
        bool stable = false;
        var samples = new List<object>();
        while (success && !blocked && timer.ElapsedMilliseconds - loadedMs < 12000)
        {
            string json = await core.ExecuteScriptAsync(Inspect).WaitAsync(timeout.Token);
            productionState = JsonSerializer.Deserialize<string>(
                await core.ExecuteScriptAsync(BrowserScripts.SignOut + "('verify')").WaitAsync(timeout.Token));
            if (productionState == "guest") firstProductionGuestMs ??= timer.ElapsedMilliseconds;
            if (json != "null" && json != previous)
            {
                var markers = JsonSerializer.Deserialize<JsonElement>(json);
                state = markers.GetProperty("state").GetString()!;
                lastChange = timer.ElapsedMilliseconds;
                previous = json;
                samples.Add(new { elapsedMs = lastChange, markers });
            }
            if (json == "null") { previous = null; state = "unknown"; }
            stable = state is "guest" or "authorized" && timer.ElapsedMilliseconds - lastChange >= 3500;
            if (stable) break;
            await Task.Delay(350, timeout.Token);
        }
        File.WriteAllText(Path.Combine(directory, "session-state.json"), JsonSerializer.Serialize(
            new { success, blocked, loadedMs, elapsedMs = timer.ElapsedMilliseconds, state, stable, samples, firstProductionGuestMs, productionState },
            new JsonSerializerOptions { WriteIndented = true }));
        check("Recognized a settled first-party session state on a fresh page", success && !blocked && stable);
        check("The production verifier recognizes the same settled session",
            productionState == (state == "guest" ? "guest" : "account"));
    }
}
