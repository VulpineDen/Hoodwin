using System.Windows.Forms.Integration;
using Hoodwin.Desktop;

internal sealed class OpenClawSignInForm : HoodwinForm
{
    static readonly Size PreferredSizeDip = new(494, 536);
    static readonly Size MinimumSizeDip = new(380, 360);
    static readonly TimeSpan AccessCheckTimeout = TimeSpan.FromSeconds(45);
    readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly OpenClawSignInView view = new();
    CancellationTokenSource? checking;
    bool authorized, dismissed;

    internal OpenClawSignInForm(Uri endpoint, bool signedOutDevice, OpenClawChannel channel,
        Func<OpenClawCredential?, CancellationToken, Task<bool>> verify)
    {
        MinimizeBox = MaximizeBox = false;
        BackColor = LauncherBackground;
        view.InitializeComponent();
        view.Header.InitializeComponent();
        UiMessage status = default;
        void SetStatus(UiMessage value) { status = value; view.Status.Text = status.ToString(); }
        Localize(() =>
        {
            view.Header.ProviderTitle.Text = UiLanguage.Format("ProviderLogin", "OpenClaw");
            Text = view.Header.ProviderTitle.Text + " · " + endpoint.Authority;
            view.Status.Text = status.ToString();
        });
        view.Header.Site.Text = endpoint.AbsoluteUri;
        view.Header.Site.ToolTip = endpoint.AbsoluteUri;
        view.Header.Fox.Source = LauncherView.Artwork("fox-header-preferences");
        view.Header.CloseButton.Visibility = System.Windows.Visibility.Collapsed;
        view.Mascot.Source = LauncherView.Artwork("openclaw-sign-in-mascot");
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });

        OpenClawCredential? pendingCredential = null;
        bool awaitingPairing = channel.PairingPending;
        bool CanCheckDevice() => awaitingPairing || signedOutDevice;
        void UpdateSubmit() => view.Submit.IsEnabled = checking == null && (CanCheckDevice() ||
            !string.IsNullOrWhiteSpace(view.Token.Password) || !string.IsNullOrWhiteSpace(view.Password.Password));
        if (channel.PairingPending) SetStatus(channel.AccessNotice);
        else if (signedOutDevice) SetStatus(UiMessage.Resource("PairedEmpty"));
        view.Token.PasswordChanged += (_, _) => UpdateSubmit();
        view.Password.PasswordChanged += (_, _) => UpdateSubmit();
        view.Submit.Click += async (_, _) => await CheckAsync();
        view.Cancel.Click += (_, _) => Close();
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == System.Windows.Input.Key.Enter && view.Submit.IsEnabled && !view.Cancel.IsKeyboardFocused)
            {
                e.Handled = true;
                _ = CheckAsync();
            }
        };
        UpdateSubmit();
        Shown += (_, _) => { if (CanCheckDevice()) view.Submit.Focus(); else view.Token.Focus(); };
        FormClosing += (_, e) =>
        {
            if (checking == null) return;
            dismissed = true;
            e.Cancel = true;
            checking.Cancel();
        };
        FormClosed += (_, _) =>
        {
            pendingCredential = null;
            view.Token.Clear();
            view.Password.Clear();
            if (Owner is { Visible: true, Disposing: false, WindowState: not FormWindowState.Minimized } owner) owner.Activate();
            closed.TrySetResult();
        };

        async Task CheckAsync()
        {
            if (!view.Submit.IsEnabled || checking != null) return;
            using var timeout = new CancellationTokenSource(AccessCheckTimeout);
            checking = timeout;
            view.Token.IsEnabled = view.Password.IsEnabled = view.Submit.IsEnabled = false;
            SetStatus(UiMessage.Resource("CheckingGateway"));
            try
            {
                var credential = pendingCredential;
                var token = view.Token.Password;
                if (!string.IsNullOrWhiteSpace(token)) credential = new("token", token);
                else
                {
                    var password = view.Password.Password;
                    if (!string.IsNullOrWhiteSpace(password)) credential = new("password", password);
                }
                authorized = await verify(credential, timeout.Token);
                if (!authorized && !dismissed)
                {
                    awaitingPairing = channel.PairingPending;
                    pendingCredential = awaitingPairing ? credential : null;
                    if (awaitingPairing)
                    {
                        view.Token.Clear();
                        view.Password.Clear();
                    }
                    SetStatus(awaitingPairing ? channel.AccessNotice : UiMessage.Resource("GatewayDenied"));
                }
            }
            catch (OperationCanceledException) { if (!dismissed) SetStatus(UiMessage.Resource("AccessTimeout")); }
            catch (Exception ex) { if (!dismissed) SetStatus(UiMessage.From(ex)); }
            finally { checking = null; }
            if (IsDisposed) return;
            if (dismissed || authorized) Close();
            else
            {
                view.Token.IsEnabled = view.Password.IsEnabled = true;
                UpdateSubmit();
                if (awaitingPairing) view.Submit.Focus();
                else if (view.Password.Password.Length > 0 && string.IsNullOrWhiteSpace(view.Token.Password)) view.Password.Focus();
                else view.Token.Focus();
            }
        }
    }

    internal async Task<bool> RunAsync(bool modal = false)
    {
        var owner = Form.ActiveForm as LauncherForm ??
            Application.OpenForms.OfType<LauncherForm>().FirstOrDefault(f => f.Visible && f.WindowState != FormWindowState.Minimized) ??
            Form.ActiveForm;
        ShowInTaskbar = owner == null;
        PositionOver(owner, PreferredSizeDip, MinimumSizeDip);
        UseDarkTitleBar();
        if (modal) ShowDialog(owner);
        else
        {
            Show(owner);
            await closed.Task;
        }
        return authorized && !dismissed;
    }
}
