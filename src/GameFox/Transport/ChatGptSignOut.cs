using System.Diagnostics;
using System.Text.Json;

internal sealed partial class SetupBrowser
{
    bool _signingOut;
    const string ChatGptHome = "https://chatgpt.com/";
    const int LogoutPollIntervalMs = 250;

    static bool IsLogoutOrigin(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.Host is "chatgpt.com" or "auth.openai.com";

    public async Task SignOutAsync(CancellationToken token)
    {
        const int logoutTimeoutSeconds = 25;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        operation.CancelAfter(TimeSpan.FromSeconds(logoutTimeoutSeconds));
        _signingOut = true;
        try
        {
            if (_web.CoreWebView2 == null) await InitializeAsync(operation.Token);
            await CompleteSiteLogoutAsync(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new IOException("ChatGPT did not confirm sign-out in time. Try Sign Out again.");
        }
        finally
        {
            _signingOut = false;
        }
    }

    async Task CompleteSiteLogoutAsync(CancellationToken token)
    {
        const int menuWaitSeconds = 3;
        _timing.Mark("logout_site_start");
        if (_web.Source?.GetLeftPart(UriPartial.Path) != ChatGptHome)
            await NavigateAsync(ChatGptHome, token, continueAtDomReady: true);
        var menuWait = Stopwatch.StartNew();
        var action = "openMenu";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var state = await ReadLogoutStateAsync(action, token);
            switch (state)
            {
                case "guest":
                    _timing.Mark("logout_guest_observed");
                    await VerifyLogoutAsync(allowPropagation: false, token);
                    return;
                case "menuPressed":
                    _timing.Mark("logout_menu_pressed");
                    action = "activateMenu";
                    menuWait.Restart();
                    break;
                case "menuActivated":
                    action = "findLogout";
                    continue;
                case "logoutSelected":
                    _timing.Mark("logout_selected");
                    action = "confirm";
                    break;
                case "confirmed":
                    _timing.Mark("logout_confirmed");
                    // The submitting document can stay on the logout screen indefinitely.
                    // Keep it alive while a read-only sibling checks the shared profile.
                    using (var verifier = CreateSibling())
                    {
                        verifier._signingOut = true;
                        await verifier.InitializeAsync(token);
                        await verifier.VerifyLogoutAsync(allowPropagation: true, token);
                    }
                    return;
                case "verification":
                    throw new IOException("ChatGPT requires browser verification to sign out. Retry after completing verification.");
                case "accountChoice":
                    throw new IOException("ChatGPT requires an account choice to sign out. You can end the GameFox session in ChatGPT Settings → Security → Active sessions.");
                case "unknownConfirmation":
                    throw new IOException("ChatGPT requires a sign-out confirmation that GameFox could not identify.");
                case "error":
                    throw new IOException("ChatGPT reported an error during sign-out. Try again.");
            }
            if (action is "openMenu" or "findLogout" && menuWait.Elapsed >= TimeSpan.FromSeconds(menuWaitSeconds))
            {
                // Some layouts do not expose the account menu in the hidden WebView.
                // Try the site's logout page once, before any logout action has been submitted.
                _timing.Mark("logout_page_fallback");
                action = "confirm";
                await NavigateAsync("https://chatgpt.com/auth/logout", token, continueAtDomReady: true);
                continue;
            }
            await Task.Delay(LogoutPollIntervalMs, token);
        }
    }

    async Task<string?> ReadLogoutStateAsync(string action, CancellationToken token)
    {
        if (_navigationError != null) throw new IOException(_navigationError);
        var result = await ExecuteAsync(BrowserScripts.SignOut + "(" + JsonSerializer.Serialize(action) + ")", token);
        return JsonSerializer.Deserialize<string>(result);
    }

    async Task VerifyLogoutAsync(bool allowPropagation, CancellationToken token)
    {
        const int maxFreshChecks = 4;
        const int retryIntervalMs = 800;
        const int guestSettlingMs = 500;
        for (int attempt = 1; ; attempt++)
        {
            await NavigateAsync(ChatGptHome, token);
            var guest = new Stopwatch();
            ulong navigation = _latestNavigationId;
            while (true)
            {
                var state = await ReadLogoutStateAsync("verify", token);
                if (navigation != _latestNavigationId || state != "guest") guest.Reset();
                navigation = _latestNavigationId;
                if (state == "guest")
                {
                    guest.Start();
                    if (guest.ElapsedMilliseconds >= guestSettlingMs)
                    {
                        _timing.Mark("logout_guest_verified");
                        return;
                    }
                }
                if (state == "account") break;
                if (state == "verification") throw new IOException("ChatGPT requires browser verification to check sign-out.");
                if (state == "error") throw new IOException("ChatGPT reported an error while checking sign-out.");
                await Task.Delay(LogoutPollIntervalMs, token);
            }
            if (!allowPropagation || attempt >= maxFreshChecks)
                throw new IOException("ChatGPT still shows a signed-in account after sign-out. Check the account before retrying.");
            _timing.Mark("logout_account_still_visible");
            await Task.Delay(attempt * retryIntervalMs, token);
        }
    }
}
