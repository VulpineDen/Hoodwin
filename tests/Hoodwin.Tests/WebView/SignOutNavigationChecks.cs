using System.Text;
using Microsoft.Web.WebView2.Core;

internal static class SignOutNavigationChecks
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        await CheckPageReadinessAsync(directory, check);
        await CheckDelayedLogoutAsync(directory, check);
    }

    static async Task CheckPageReadinessAsync(string directory, Action<string, bool> check)
    {
        const string signedInHome = """
            <img src="/home-image">
            <button data-testid="accounts-profile-button" onclick="document.querySelector('nav').hidden=false">Account</button>
            <nav role="menu" hidden><button role="menuitem" data-testid="logout-menu-item" onclick="chrome.webview.postMessage('logout'); location.assign('/end-current')">ログアウト</button></nav>
            """;
        const string transientGuest = "<button data-testid='login-button'>Log in</button>";
        const string verifyPage = transientGuest + """
            <img src="/verification-image">
            <script>
              addEventListener('load', () => document.body.innerHTML = '<button data-testid="accounts-profile-button">Account</button>');
            </script>
            """;
        bool submitted = false;
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstImage = new TaskCompletionSource<TaskCompletionSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var verificationImage = new TaskCompletionSource<TaskCompletionSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var host = new SetupBrowser(Path.Combine(directory, "sign-out-navigation-profile"), configure: core =>
        {
            core.WebMessageReceived += (_, e) => { if (e.TryGetWebMessageAsString() == "logout") clicked.TrySetResult(); };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, e) =>
            {
                var uri = new Uri(e.Request.Uri);
                var html = "";
                if (uri.Host == "chatgpt.com")
                {
                    switch (uri.AbsolutePath)
                    {
                        case "/": html = submitted ? verifyPage : signedInHome; break;
                        case "/end-current":
                            submitted = true;
                            html = transientGuest + "<script>history.replaceState(null, '', '/')</script>";
                            break;
                        case "/home-image":
                        case "/verification-image":
                            using (var deferral = e.GetDeferral())
                            {
                                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                (uri.AbsolutePath == "/home-image" ? firstImage : verificationImage).SetResult(release);
                                try { await release.Task.WaitAsync(deadline.Token); }
                                catch (OperationCanceledException) { }
                                e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No content", "");
                            }
                            return;
                    }
                }
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    html.Length > 0 ? 200 : 404, html.Length > 0 ? "OK" : "Offline fixture", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        });
        await host.InitializeAsync(deadline.Token);
        var signOut = host.SignOutAsync(deadline.Token);
        try
        {
            var releaseHome = await firstImage.Task.WaitAsync(deadline.Token);
            await clicked.Task.WaitAsync(deadline.Token);
            check("ChatGPT can request logout while home-page artwork is still loading", !releaseHome.Task.IsCompleted);
            releaseHome.SetResult();
            var releaseVerification = await verificationImage.Task.WaitAsync(deadline.Token);
            releaseVerification.SetResult();
            bool rejected = false;
            try { await signOut; }
            catch (IOException ex) when (ex.Message.Contains("still shows a signed-in account")) { rejected = true; }
            check("fresh verification waits for page load and rejects a transient guest button", rejected);
        }
        finally
        {
            deadline.Cancel();
            if (firstImage.Task.IsCompletedSuccessfully) firstImage.Task.Result.TrySetResult();
            if (verificationImage.Task.IsCompletedSuccessfully) verificationImage.Task.Result.TrySetResult();
            try { await signOut; }
            catch (Exception) when (signOut.IsCanceled || signOut.IsFaulted) { }
            await host.ReleaseAsync(CancellationToken.None);
        }
    }

    static async Task CheckDelayedLogoutAsync(string directory, Action<string, bool> check)
    {
        const string account = "<button data-testid='accounts-profile-button'>Account</button>";
        const string guest = "<header><a href='/auth/login'>Войти</a></header>";
        const string originPage = """
            <button data-testid="accounts-profile-button" onclick="menu.hidden=false">Account</button>
            <nav id="menu" hidden role="menu"><button role="menuitem" data-testid="logout-menu-item" onclick="menu.hidden=true;confirmLogout.hidden=false">Se déconnecter</button></nav>
            <div id="confirmLogout" hidden role="dialog" data-testid="logout-confirm-dialog"><button data-testid="logout-confirm-button" onclick="endSession()">出る</button></div>
            <script>
              async function endSession() {
                confirmLogout.hidden = true;
                await fetch('/hold-logout', {method:'POST'});
                await fetch('/commit-logout', {method:'POST'});
              }
            </script>
            """;
        const string visibilityCheck = """
            <script>
              function reportVisible() { if (!document.hidden) chrome.webview.postMessage('visible'); }
              reportVisible();
              addEventListener('visibilitychange', reportVisible);
            </script>
            """;
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstSignedInProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CoreWebView2? original = null;
        bool sameProfile = true, shown = false;
        int originalHomes = 0, requests = 0, commits = 0, verifiedGuestLoads = 0;
        using var host = new SetupBrowser(Path.Combine(directory, "delayed-sign-out-profile"), configure: core =>
        {
            original ??= core;
            bool issuer = core == original;
            sameProfile &= core.Profile.ProfilePath == original.Profile.ProfilePath;
            core.WebMessageReceived += (_, e) =>
            {
                var message = e.TryGetWebMessageAsString();
                if (!issuer && message == "still-signed-in") firstSignedInProbe.TrySetResult();
                if (message == "visible") shown = true;
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, e) =>
            {
                var uri = new Uri(e.Request.Uri);
                var html = "";
                if (uri.Host == "chatgpt.com")
                {
                    switch (uri.AbsolutePath)
                    {
                        case "/" when issuer: originalHomes++; html = originPage; break;
                        case "/" when commits == 0:
                            html = account + "<script>chrome.webview.postMessage('still-signed-in')</script>";
                            break;
                        case "/": verifiedGuestLoads++; html = guest; break;
                        case "/hold-logout" when issuer && e.Request.Method == "POST":
                            requests++;
                            requestStarted.TrySetResult();
                            using (var deferral = e.GetDeferral())
                            {
                                try { await releaseRequest.Task.WaitAsync(deadline.Token); }
                                catch (OperationCanceledException) { }
                                e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No content", "");
                            }
                            return;
                        case "/commit-logout" when issuer && e.Request.Method == "POST":
                            commits++;
                            e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No content", "");
                            return;
                    }
                }
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Encoding.UTF8.GetBytes(html + visibilityCheck)),
                    html.Length > 0 ? 200 : 404, html.Length > 0 ? "OK" : "Offline fixture", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        });
        await host.InitializeAsync(deadline.Token);
        await host.NavigateAsync("https://chatgpt.com/", deadline.Token);
        var signOut = host.SignOutAsync(deadline.Token);
        try
        {
            await Task.WhenAll(requestStarted.Task, firstSignedInProbe.Task).WaitAsync(deadline.Token);
            check("an early signed-in result keeps current-session logout pending",
                requests == 1 && commits == 0 && !signOut.IsCompleted);
            releaseRequest.SetResult();
            await signOut.WaitAsync(deadline.Token);
            check("a later fresh guest home confirms the one request from the still-loaded issuer",
                originalHomes == 1 && requests == 1 && commits == 1 && verifiedGuestLoads > 0 &&
                host.BrowserControl.CoreWebView2 == original);
            check("logout uses the warm browser profile and keeps the issuer and its verifier hidden",
                sameProfile && !shown && !host.Visible);
        }
        finally
        {
            releaseRequest.TrySetResult();
            deadline.Cancel();
            try { await signOut; }
            catch (Exception) when (signOut.IsCanceled || signOut.IsFaulted) { }
            await host.ReleaseAsync(CancellationToken.None);
        }
    }
}
