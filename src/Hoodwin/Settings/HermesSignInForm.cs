using System.Net;
using System.Windows.Forms.Integration;
using Hoodwin.Desktop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class HermesSignInForm : WebSignInForm
{
    static readonly Size PreferredSizeDip = new(1000, 740);
    const int LinkPanelHeightDip = 76;
    const int FeedbackHeightDip = 62;
    readonly Uri endpoint, finish, login, authApi, authPage;
    readonly WebView2 browser;
    readonly HermesAccess access;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly ElementHost? linkHost;
    readonly HermesSignInFeedback feedback = new();
    readonly ElementHost feedbackHost;
    CoreWebView2? dashboard;
    bool checkingAccess, completed, restoredLoginPage;

    internal HermesSignInForm(Uri endpoint, WebView2 browser, HermesAccess access)
    {
        this.endpoint = endpoint;
        this.browser = browser;
        this.access = access;
        finish = new Uri(endpoint, "hoodwin-signin-complete");
        login = new Uri(endpoint, "login?next=" + Uri.EscapeDataString(finish.AbsolutePath));
        authPage = new Uri(endpoint, "auth/");
        authApi = new Uri(endpoint, "api/auth/");
        Localize(() => Text = UiLanguage.Format("LoginTo", "Hermes") + " · " + endpoint.Authority);
        BackColor = LauncherBackground;
        browser.DefaultBackgroundColor = LauncherBackground;
        Controls.Add(browser);
        feedback.InitializeComponent();
        Localize(() => feedback.Message.Text = notice.ToString());
        feedbackHost = new ElementHost { Dock = DockStyle.Bottom, Child = feedback, Visible = false };
        Controls.Add(feedbackHost);
        feedback.Retry.Click += async (_, _) => await OpenDashboardAsync();
        if (endpoint.IsLoopback)
        {
            var footer = new HermesLaunchLink();
            footer.InitializeComponent();
            footer.Link.PasswordChanged += (_, _) => footer.Redeem.IsEnabled = footer.Link.Password.Length > 0;
            footer.Redeem.Click += async (_, _) => await UseLinkAsync(footer);
            footer.Link.KeyDown += async (_, args) =>
            {
                if (args.Key != System.Windows.Input.Key.Enter || !footer.Redeem.IsEnabled) return;
                args.Handled = true;
                await UseLinkAsync(footer);
            };
            linkHost = new ElementHost { Dock = DockStyle.Bottom, Child = footer };
            Controls.Add(linkHost);
        }
        Shown += async (_, _) => await OpenDashboardAsync();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => closed.TrySetResult();
    }

    internal async Task<bool> RunAsync(bool modal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var owner = Form.ActiveForm ?? Application.OpenForms.OfType<LauncherForm>().FirstOrDefault(f => f.Visible);
        PrepareSignInWindow("Hermes", owner, PreferredSizeDip);
        SetSignInSite(endpoint.AbsoluteUri.TrimEnd('/'));
        feedbackHost.Height = LogicalToDeviceUnits(FeedbackHeightDip);
        if (linkHost != null) linkHost.Height = LogicalToDeviceUnits(LinkPanelHeightDip);
        var ui = SynchronizationContext.Current!;
        using var registration = token.Register(() => ui.Post(_ => { if (!IsDisposed && !lifetime.IsCancellationRequested) Close(); }, null));
        if (modal) ShowDialog(owner);
        else
        {
            Show(owner);
            await closed.Task;
        }
        return completed;
    }

    bool DashboardActive => !completed && !checkingAccess && !lifetime.IsCancellationRequested;

    async Task OpenDashboardAsync()
    {
        try
        {
            feedbackHost.Hide();
            restoredLoginPage = false;
            await browser.EnsureCoreWebView2Async().WaitAsync(lifetime.Token);
            if (lifetime.IsCancellationRequested || completed) return;
            var core = browser.CoreWebView2;
            if (dashboard != core)
            {
                dashboard = core;
                core.NavigationStarting += OnNavigating;
                core.NavigationCompleted += OnNavigationCompleted;
                core.WebResourceResponseReceived += OnAuthResponse;
            }
            core.Navigate(login.AbsoluteUri);
            if (ContainsFocus && linkHost?.ContainsFocus != true) browser.Focus();
        }
        catch (WebView2RuntimeNotFoundException ex) { ShowFeedback(UiMessage.From(ex)); }
        catch (Exception) { ShowFeedback(UiMessage.Resource("ReloadHermes")); }
    }

    void OnAuthResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (DashboardActive && args.Response.StatusCode >= (int)HttpStatusCode.BadRequest && args.Request.Method == "POST" &&
            Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) && IsAuthRoute(uri))
            ShowFeedback(HttpFeedback((HttpStatusCode)args.Response.StatusCode));
    }

    bool IsAuthRoute(Uri uri) => authApi.IsBaseOf(uri) || authPage.IsBaseOf(uri);

    void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!DashboardActive || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        var status = (HttpStatusCode)args.HttpStatusCode;
        if (status >= HttpStatusCode.BadRequest)
        {
            ShowFeedback(HttpFeedback(status));
            // A rejected full-page POST can leave only an error document. Return with a fresh GET.
            if (!restoredLoginPage && status is (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) &&
                browser.Source is { } uri && IsAuthRoute(uri))
            {
                restoredLoginPage = true;
                dashboard!.Navigate(login.AbsoluteUri);
            }
        }
        else if (!args.IsSuccess) ShowFeedback(UiMessage.Resource("MessageDetail", UiMessage.Resource("HermesPageFailed"), args.WebErrorStatus));
    }

    static UiMessage HttpFeedback(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => UiMessage.Resource("BadPassword"),
        HttpStatusCode.Forbidden => UiMessage.Resource("HermesDenied"),
        HttpStatusCode.TooManyRequests => UiMessage.Resource("TooManyLogins"),
        _ => UiMessage.Resource("HermesHttp", (int)status)
    };

    async void OnNavigating(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!DashboardActive || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
        if (args.IsUserInitiated && !args.IsRedirected) restoredLoginPage = false;
        var authority = uri.GetLeftPart(UriPartial.Authority);
        bool sameSite = authority == endpoint.GetLeftPart(UriPartial.Authority);
        if (sameSite && System.Web.HttpUtility.ParseQueryString(uri.Query)["error"] is { Length: > 0 })
        {
            args.Cancel = true;
            ShowFeedback(UiMessage.Resource("HermesRetryLogin"));
            return;
        }
        var path = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (path == finish.AbsoluteUri || path == endpoint.AbsoluteUri.TrimEnd('/'))
        {
            args.Cancel = true;
            await CheckAccessAsync();
        }
        else if (uri.Scheme is "http" or "https")
        {
            var site = endpoint.AbsoluteUri.TrimEnd('/');
            SetSignInSite(sameSite ? site : site + " → " + uri.Authority);
        }
    }

    Task UseLinkAsync(HermesLaunchLink footer)
    {
        if (!DashboardActive) return Task.CompletedTask;
        var link = footer.Link.Password.Trim();
        footer.Link.Clear();
        return CheckAccessAsync(link);
    }

    async Task CheckAccessAsync(string? link = null)
    {
        checkingAccess = true;
        browser.Enabled = feedback.IsEnabled = false;
        if (linkHost != null) linkHost.Enabled = false;
        try
        {
            if (link != null) await access.RedeemAsync(endpoint, link, lifetime.Token);
            else await access.RequestSocketTicketAsync(endpoint, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            completed = true;
            BeginInvoke(() => { if (!IsDisposed) Close(); });
        }
        catch (HermesSignInRequired) when (link == null)
        {
            ShowFeedback(UiMessage.Resource("HermesUnconfirmed"));
        }
        catch (Exception)
        {
            ShowFeedback(link == null ? UiLanguage.Get("HermesWebCheck")
                : UiLanguage.Get("FreshHermesLink"));
        }
        finally
        {
            checkingAccess = false;
            if (DashboardActive)
            {
                browser.Enabled = feedback.IsEnabled = true;
                if (linkHost != null) linkHost.Enabled = true;
            }
        }
    }

    UiMessage notice;
    void ShowFeedback(UiMessage message)
    {
        if (lifetime.IsCancellationRequested || completed) return;
        notice = message;
        feedback.Message.Text = notice.ToString();
        feedbackHost.Show();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (feedbackHost != null) feedbackHost.Height = LogicalToDeviceUnits(FeedbackHeightDip);
        if (linkHost != null) linkHost.Height = LogicalToDeviceUnits(LinkPanelHeightDip);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!lifetime.IsCancellationRequested) lifetime.Cancel();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
