using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class SetupBrowser : WebSignInForm, ISetupBrowser, IServiceBrowser, IUserBrowser, IRecoverableBrowser, IIdleBrowser
{
    private const int NoWebViewErrorCode = -1;
    private const string ChatGptLoginUrl = "https://chatgpt.com/auth/login";
    private static readonly Size PreferredSignInWindowSizeDip = new(1100, 800);
    private static readonly Size s_minimumSignInWindowSize = new(800, 600);
    private WebView2 _web;
    private readonly BrowserProfile _profile;
    private bool _ownsProfile;
    private readonly Action<CoreWebView2>? _configure;
    private CoreWebView2Environment? _environment;
    private CoreWebView2? _subscribedCore;
    private EventHandler<CoreWebView2ProcessFailedEventArgs>? _processFailed;
    private EventHandler<CoreWebView2BrowserProcessExitedEventArgs>? _browserExited;
    private CancellationTokenSource _browserLifetime = new();
    private int _generation;
    private readonly StartupTiming _timing;
    private readonly ChatGptHandshakeTrace? _handshakeTrace;
    private bool _authenticationVisible;
    private bool _openLoginFromGuestHome;
    private bool _closeAfterLanguageTest;
    private bool _shuttingDown;
    private string? _navigationError;
    private bool _signInNavigationBlocked;
    private int? _navigationErrorCode;
    private int? _browserErrorCode;
    private ulong _latestNavigationId;

    public bool NeedsRecovery { get; private set; }
    public bool SignInVisible => _authenticationVisible;
    public event Action? Failed;
    internal SetupBrowser CreateSibling() => new(_profile, configure: _configure, startupTiming: _timing, handshakeTrace: _handshakeTrace);
    internal WebView2 BrowserControl => _web;

    public SetupBrowser(string profile, WebView2? browserControl = null, Action<CoreWebView2>? configure = null, StartupTiming? startupTiming = null,
        ChatGptHandshakeTrace? handshakeTrace = null)
        : this(new BrowserProfile(profile), browserControl, configure, startupTiming, handshakeTrace) { }

    internal SetupBrowser(BrowserProfile profile, WebView2? browserControl = null, Action<CoreWebView2>? configure = null, StartupTiming? startupTiming = null,
        ChatGptHandshakeTrace? handshakeTrace = null)
    {
        _timing = startupTiming ?? new();
        _handshakeTrace = handshakeTrace;
        _configure = configure;
        _web = browserControl ?? new WebView2();
        _profile = profile;
        Localize(() => Text = "Hoodwin — " + UiLanguage.Format("ProviderLogin", "ChatGPT"));
        Size = PreferredSignInWindowSizeDip;
        MinimumSize = s_minimumSignInWindowSize;
        ShowInTaskbar = false;
        AttachBrowserControl(_web);
        FormClosing += (_, e) => {
            if (!_closeAfterLanguageTest && !_shuttingDown && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideSignIn(); }
        };
    }

    internal Task InitializeLanguageTestWindowAsync()
    {
        _closeAfterLanguageTest = true;
        return InitializeAsync(_browserLifetime.Token);
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        var version = _generation;
        try
        {
            await InitializeCoreAsync(version, token);
        }
        catch
        {
            if (!_shuttingDown && version == _generation)
            {
                NeedsRecovery = true;
                _browserErrorCode = NoWebViewErrorCode;
                DetachFailureHandlers();
            }
            throw;
        }
    }

    private async Task InitializeCoreAsync(int version, CancellationToken token)
    {
        _timing.Mark("browser_initialize_start");
        // Create a normally sized native host without showing a working browser window.
        _ = Handle; _ = _web.Handle;
        if (!_ownsProfile)
        {
            await _profile.AcquireAsync(token);
            _ownsProfile = true;
        }
        var env = await CoreWebView2Environment.CreateAsync(null, _profile.Path).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (_shuttingDown || version != _generation) throw new OperationCanceledException(token);
        _timing.Mark("environment_created");
        await _web.EnsureCoreWebView2Async(env).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (_shuttingDown || version != _generation) throw new OperationCanceledException(token);
        _timing.Mark("browser_initialized");
        var core = _web.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationStarting += (_, e) => {
            if (_shuttingDown || version != _generation) return;
            _latestNavigationId = e.NavigationId;
            _signInNavigationBlocked = false;
            _navigationError = null; _navigationErrorCode = null;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                (_signingOut ? !IsLogoutOrigin(uri) : !_authenticationVisible && uri.Host != "chatgpt.com")) {
                e.Cancel = true;
                _signInNavigationBlocked = true;
                _navigationError = _signingOut ? UiLanguage.Get("SignOutSiteChanged") :
                    UiLanguage.Get("ManualSignInWindow");
                _navigationErrorCode = NoWebViewErrorCode;
            }
        };
        core.NavigationCompleted += (_, e) => {
            if (_shuttingDown || version != _generation) return;
            if (e.NavigationId == _latestNavigationId && !e.IsSuccess && _navigationError == null) {
                _navigationError = UiLanguage.Format("PageLoadError", e.WebErrorStatus);
                _navigationErrorCode = (int)e.WebErrorStatus;
            }
        };
        core.NewWindowRequested += (_, e) => {
            e.Handled = true;
            if (_shuttingDown || version != _generation) return;
            if (_authenticationVisible && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme == "https") core.Navigate(e.Uri);
        };
        var browserPid = core.BrowserProcessId;
        _processFailed = (_, e) => {
            if (version != _generation || _shuttingDown) return;
            _timing.Mark("browser_process_failed", e.ProcessFailedKind.ToString());
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or
                CoreWebView2ProcessFailedKind.FrameRenderProcessExited) {
                FailBrowser(version, (int)e.ProcessFailedKind);
            }
        };
        _browserExited = (_, e) => {
            if (e.BrowserProcessId == browserPid && e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Failed) {
                FailBrowser(version, (int)CoreWebView2ProcessFailedKind.BrowserProcessExited);
            }
        };
        _environment = env; _subscribedCore = core;
        core.ProcessFailed += _processFailed;
        env.BrowserProcessExited += _browserExited;
        NeedsRecovery = false;
        _browserErrorCode = null;
        _configure?.Invoke(core);
    }

    private void FailBrowser(int version, int errorCode)
    {
        if (_shuttingDown || version != _generation || NeedsRecovery) return;
        _browserErrorCode = errorCode;
        NeedsRecovery = true;
        _navigationError = UiLanguage.Get("WebFrozen");
        _browserLifetime.Cancel();
        Failed?.Invoke();
    }

    private void DetachFailureHandlers()
    {
        if (_subscribedCore != null && _processFailed != null) {
            try { _subscribedCore.ProcessFailed -= _processFailed; }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
        if (_environment != null && _browserExited != null) {
            try { _environment.BrowserProcessExited -= _browserExited; }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
        _environment = null;
        _subscribedCore = null;
        _processFailed = null;
        _browserExited = null;
    }

    public async Task RecreateAsync(CancellationToken token)
    {
        // Call only after the controller has cancelled and drained the old operation.
        // Reuse the profile, never the failed control or its event subscriptions.
        token.ThrowIfCancellationRequested();
        ReplaceBrowserControl();
        NeedsRecovery = true;
        await InitializeAsync(token);
    }

    private void ReplaceBrowserControl()
    {
        _generation++;
        _browserLifetime.Cancel();
        DetachFailureHandlers();
        HideSignIn();
        Controls.Remove(_web);
        _web.Dispose();
        _browserLifetime.Dispose();
        _browserLifetime = new();
        _web = new WebView2();
        AttachBrowserControl(_web);
        _navigationError = null;
        _navigationErrorCode = null;
        _browserErrorCode = null;
        _latestNavigationId = 0;
        _signInNavigationBlocked = false;
    }

    public async Task ReleaseAsync(CancellationToken token)
    {
        const int processExitTimeoutSeconds = 20;
        // Intentional idle disposal is not a crash. The controller drains operations
        // first, and guards new initialization while these owned processes exit.
        var owned = new List<System.Diagnostics.Process>();
        try
        {
            if (_ownsProfile && _profile.LastOwner && _web.CoreWebView2 is { } core)
            {
                foreach (var info in core.Environment.GetProcessInfos())
                {
                    System.Diagnostics.Process process;
                    try { process = System.Diagnostics.Process.GetProcessById(info.ProcessId); }
                    catch (ArgumentException) { continue; }
                    owned.Add(process);
                    _ = process.Handle;
                }
            }
            ReplaceBrowserControl();
            NeedsRecovery = false;
            var exits = Task.WhenAll(owned.Select(process => process.WaitForExitAsync(token)));
            var closing = exits.WaitAsync(TimeSpan.FromSeconds(processExitTimeoutSeconds), token);
            DropProfile(closing);
            await closing;
        }
        finally
        {
            foreach (var process in owned)
            {
                process.Dispose();
            }
        }
    }

    private void DropProfile(Task closing)
    {
        if (!_ownsProfile) return;
        _ownsProfile = false;
        _profile.Release(closing);
    }

    private void CheckBrowser()
    {
        if (NeedsRecovery) throw new BrowserFailureException(_navigationError ?? UiLanguage.Get("WebRecreate"));
    }

    private async Task<string> ExecuteAsync(string script, CancellationToken token)
    {
        CheckBrowser();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, _browserLifetime.Token);
        var version = _generation;
        pending.Token.ThrowIfCancellationRequested();
        var result = await _web.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(pending.Token);
        pending.Token.ThrowIfCancellationRequested();
        if (version != _generation) throw UiMessage.Resource("WebInterrupted").AsException(text => new BrowserFailureException(text));
        return result;
    }

    public Task NavigateAsync(string url, CancellationToken token) => NavigateAsync(url, token, continueAtDomReady: false);

    private async Task NavigateAsync(string url, CancellationToken token, bool continueAtDomReady)
    {
        CheckBrowser();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, _browserLifetime.Token);
        token = pending.Token;
        var core = _web.CoreWebView2;
        _timing.Mark("navigation_start");
        _signInNavigationBlocked = false;
        _navigationError = null; _navigationErrorCode = null;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigationId = null;
        void Started(object? sender, CoreWebView2NavigationStartingEventArgs e) => navigationId ??= e.NavigationId;
        void DomReady(object? sender, CoreWebView2DOMContentLoadedEventArgs e) {
            if (e.NavigationId == navigationId) completion.TrySetResult(true);
        }
        void Finished(object? sender, CoreWebView2NavigationCompletedEventArgs e) {
            if (e.NavigationId == navigationId) completion.TrySetResult(e.IsSuccess);
        }
        core.NavigationStarting += Started;
        core.NavigationCompleted += Finished;
        if (continueAtDomReady) core.DOMContentLoaded += DomReady;
        try {
            core.Navigate(url);
            if (!await completion.Task.WaitAsync(token)) {
                // A redirect to sign-in can be blocked while the browser is hidden.
                if (!_signInNavigationBlocked)
                    throw new IOException(_navigationError ?? UiLanguage.Get("PageLoadFailed"));
            }
            _timing.Mark(continueAtDomReady ? "navigation_ready" : "navigation_complete");
        } catch (OperationCanceledException) {
            if (!NeedsRecovery && !_shuttingDown) core.Stop();
            throw;
        } finally {
            try {
                core.NavigationStarting -= Started;
                core.NavigationCompleted -= Finished;
                if (continueAtDomReady) core.DOMContentLoaded -= DomReady;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
    }

    public Task<PageSnapshot> ReadAsync(CancellationToken token) => ReadPageAsync(false, token);
    public async Task<PageSnapshot> ReadMetadataAsync(CancellationToken token)
    {
        var navigation = _latestNavigationId;
        var snapshot = await ReadPageAsync(true, token);
        if (!_openLoginFromGuestHome || navigation != _latestNavigationId) return snapshot;
        if (snapshot.Path == "/" && snapshot.State is ("verification" or "loading")) return snapshot;

        _openLoginFromGuestHome = false;
        if (snapshot.Path == "/" && snapshot.State == "signIn" && !snapshot.SignInFormVisible &&
            _web.Source?.GetLeftPart(UriPartial.Path) == "https://chatgpt.com/")
        {
            // Navigate once per explicit request, including when a verification page finishes on the guest home.
            _web.CoreWebView2.Navigate(ChatGptLoginUrl);
        }
        return snapshot;
    }

    async Task<PageSnapshot> ReadPageAsync(bool metadataOnly, CancellationToken token)
    {
        CheckBrowser();
        if (_signInNavigationBlocked) return new("signIn", [], "");
        if (_navigationError != null) throw new IOException(_navigationError);
        var json = await ExecuteAsync(BrowserScripts.Setup + (metadataOnly ? "(true)" : "(false)"), token);
        var snapshot = JsonSerializer.Deserialize<PageSnapshot>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw UiMessage.Resource("ReadChatPage").AsException(text => new IOException(text));
        _timing.Mark("session_snapshot", snapshot.State);
        return snapshot;
    }

    public void ShowSignIn() => ShowBrowserWindow("https://chatgpt.com/");

    public async Task ShowSignInFormAsync()
    {
        if (ShowBrowserWindow(ChatGptLoginUrl) || _web.Source?.GetLeftPart(UriPartial.Path) != "https://chatgpt.com/") return;
        _openLoginFromGuestHome = true;
        await ReadMetadataAsync(_browserLifetime.Token);
    }

    bool ShowBrowserWindow(string restartUrl)
    {
        CheckBrowser();
        bool reload = _navigationError != null || !Uri.TryCreate(_web.CoreWebView2.Source, UriKind.Absolute, out var current) || current.Scheme != "https";
        _authenticationVisible = true; _signInNavigationBlocked = false; _navigationError = null; _navigationErrorCode = null;
        PresentSignInWindow();
        // Preserve an already loaded sign-in or verification page for the user.
        if (reload) _web.CoreWebView2.Navigate(restartUrl);
        return reload;
    }
    public void HideSignIn()
    {
        if (!_authenticationVisible) return;
        var caller = ActiveForm == this ? Owner : null;
        _authenticationVisible = false;
        _openLoginFromGuestHome = false;
        HideSignInHeader();
        Hide();
        ShowInTaskbar = false;
        Owner = null;
        if (caller is { Visible: true, IsDisposed: false }) caller.Activate();
    }

    public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
        CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
    {
        if (deadline == null && request.Kind is ("connection" or "introduction"))
        {
            return HandshakeDeadline.RunAsync(active => new BrowserExchange(this, request, checkpoint,
                active.Token, active, serviceProgress: progress).RunAsync(), token);
        }

        return new BrowserExchange(this, request, checkpoint, token, deadline, serviceProgress: progress).RunAsync();
    }

    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
        Action<ResponseContent> progress, CancellationToken token) =>
        new BrowserExchange(this, request, checkpoint, token, userProgress: progress).RunAsync();

    public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress,
        CancellationToken token, Func<CancellationToken, Task> finishImages) =>
        new BrowserExchange(this, request, checkpoint, token, userProgress: progress, finishImages: finishImages).RunAsync();

    public async Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token)
    {
        const int DiscardPollIntervalMs = 200;
        if (!request.BaselineCaptured) return; // Preparation cannot start before the baseline checkpoint.
        while (true) {
            token.ThrowIfCancellationRequested();
            var payload = JsonSerializer.Serialize(new { action = "discard", id = request.Id, kind = request.Kind, text = request.SubmittedText,
                conversationId = request.ConversationId, imageName = request.ImageName });
            var json = await ExecuteAsync(BrowserScripts.Service + "(" + payload + ")", token);
            var result = JsonSerializer.Deserialize<JsonElement>(json);
            if (result.GetProperty("state").GetString() == "discarded") return;
            if (result.GetProperty("state").GetString() != "not_ready") throw UiMessage.Resource("BrowserKeptDraft", json).AsException(text => new IOException(text));
            await Task.Delay(DiscardPollIntervalMs, token);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_shuttingDown) {
            _shuttingDown = true; _generation++;
            _browserLifetime.Cancel(); DetachFailureHandlers(); _browserLifetime.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) DropProfile(Task.CompletedTask);
    }
}
