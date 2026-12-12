using System.Windows.Forms.Integration;
using System.Runtime.InteropServices;
using Hoodwin.Desktop;

internal sealed partial class LauncherForm : HoodwinForm
{
    static readonly Size MinimumClientSizeDip = new(554, 600);
    readonly LauncherView view;
    readonly SetupController controller;
    readonly Func<SetupBrowser>? createChatGptLanguageTestBrowser;
    HoodwinForm? codexLogin;
    PreferencesForm? preferences;
    AboutForm? about;
    SetupBrowser? chatGptLanguageTestBrowser;
    bool minimumUpdateQueued;
    event Action<string>? StartupFailed;
    bool captionClose;
    bool hiddenForHandshake;

    internal LauncherForm(SetupController controller, Action exit, OverlayHotkeys hotkeys,
        Func<CommonDialog, IWin32Window, DialogResult?>? showDialog = null,
        Action<Uri>? openProjectPage = null, Func<SetupBrowser>? createChatGptLanguageTestBrowser = null)
    {
        this.controller = controller;
        this.createChatGptLanguageTestBrowser = createChatGptLanguageTestBrowser;
        Text = "Hoodwin";
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = MinimumClientSizeDip;
        BackColor = LauncherBackground;
        view = new LauncherView(controller, () =>
        {
            if (preferences == null || preferences.IsDisposed) preferences = new PreferencesForm(controller, hotkeys);
            if (!preferences.Visible) preferences.Show(this);
            if (preferences.WindowState == FormWindowState.Minimized) preferences.WindowState = FormWindowState.Normal;
            preferences.Activate();
        }, () =>
        {
            if (about == null || about.IsDisposed) about = new AboutForm(this, openProjectPage);
            about.Open();
        }, exit, ChooseCodexFolder, BrowseCodexAsync);
        view.KoFiLink.Click += (_, _) =>
        {
            ClearLinkFocusAfterMouseClick(view.KoFiLink, view.Page);
            ProjectLinks.OpenKoFi(this, openProjectPage);
        };
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
        view.Page.SizeChanged += (_, _) => QueueMinimumSizeUpdate();
        controller.Changed += ShowCodexLogin;

        DialogResult ShowOwned(CommonDialog dialog) => showDialog?.Invoke(dialog, this) ?? dialog.ShowDialog(this);

        string? ChooseCodexFolder()
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = UiLanguage.Get("SelectWorkspace"),
                UseDescriptionForTitle = true
            };
            return ShowOwned(dialog) == DialogResult.OK ? dialog.SelectedPath : null;
        }

        async Task BrowseCodexAsync()
        {
            using var dialog = new OpenFileDialog
            {
                Title = UiLanguage.Get("SelectCodexFile"),
                Filter = "Codex CLI (codex.exe)|codex.exe",
                CheckFileExists = true,
                RestoreDirectory = true
            };
            if (ShowOwned(dialog) == DialogResult.OK)
                await controller.SelectExecutableAsync(dialog.FileName, inPicker: true);
        }
    }

    internal async Task OpenChatGptLanguageTestAsync()
    {
        if (createChatGptLanguageTestBrowser == null || !Visible || !view.ChatGptSelected ||
            controller.EndingApplication || controller.SigningOut) return;
        if (chatGptLanguageTestBrowser is { } existing)
        {
            if (existing.Visible) existing.Activate();
            return;
        }

        SetupBrowser? browser = null;
        try
        {
            browser = createChatGptLanguageTestBrowser();
            chatGptLanguageTestBrowser = browser;
            browser.Disposed += (_, _) => chatGptLanguageTestBrowser = null;
            await browser.InitializeLanguageTestWindowAsync();
            if (Visible && view.ChatGptSelected && !controller.EndingApplication && !controller.SigningOut)
                browser.ShowSignIn();
            else
                browser.Dispose();
        }
        catch (Exception ex)
        {
            browser?.Dispose();
            if (!IsDisposed && !Disposing && !controller.EndingApplication)
                MessageBox.Show(this, UiMessage.WithDetail("ChatPageFailed", ex).ToString(),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal async Task StartAsync()
    {
        OpenLauncher();
        var failure = await view.StartAsync();
        if (failure is not { } reason || IsDisposed || controller.EndingApplication) return;
        OpenLauncher();
        StartupFailed?.Invoke(reason.ToString());
        using var dialog = new StartupErrorForm(reason);
        dialog.ShowDialog(this);
    }

    internal void OpenLauncher() { hiddenForHandshake = false; Show(); WindowState = FormWindowState.Normal; Activate(); }
    internal void ConnectTray(Action notifyReady, Action<string> notifyAttention, Action notifyStillRunning, Action<string> notifySlowHandshake)
    {
        ConnectionState lastState = controller.State;
        controller.ReadyForAttachment += OnReady;
        controller.ConnectionVerified += FinishHandshake;
        controller.SlowHandshake += OnSlowHandshake;
        controller.Changed += OnStateChanged;
        StartupFailed += notifyAttention;
        FormClosing += OnClose;
        Disposed += (_, _) =>
        {
            controller.ReadyForAttachment -= OnReady;
            controller.ConnectionVerified -= FinishHandshake;
            controller.SlowHandshake -= OnSlowHandshake;
            controller.Changed -= OnStateChanged;
            StartupFailed -= notifyAttention;
            FormClosing -= OnClose;
        };
        void OnReady()
        {
            if (!controller.Settings.MinimizeToTrayWhenReady) return;
            notifyReady();
            if (Visible)
            {
                hiddenForHandshake = true;
                Hide();
            }
        }
        void FinishHandshake() => hiddenForHandshake = false;
        void OnSlowHandshake(UiMessage warning)
        {
            if (!Visible || WindowState == FormWindowState.Minimized) notifySlowHandshake(warning.ToString());
        }
        void OnStateChanged()
        {
            var previous = lastState;
            lastState = controller.State;
            if (previous != lastState && controller.ConnectionNeedsAttention && !controller.EndingApplication &&
                !controller.CancellingConnection && !view.RestoringConnection)
            {
                if (hiddenForHandshake) OpenLauncher();
                notifyAttention(controller.Message);
            }
        }
        void OnClose(object? sender, FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
            if (captionClose && !view.RestoringConnection && !controller.EndingApplication) notifyStillRunning();
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int WmNonClientLeftButtonDown = 0x00A1, WmNonClientHitTest = 0x0084, HitCloseButton = 20;
        const int WmSystemCommand = 0x0112, SystemClose = 0xF060, SystemCommandMask = 0xFFF0;
        bool captionCommand = message.Msg == WmSystemCommand && ((long)message.WParam & SystemCommandMask) == SystemClose &&
            message.LParam != 0 && message.LParam != -1 && SendMessageW(Handle, WmNonClientHitTest, 0, message.LParam) == HitCloseButton;
        if (captionCommand || message.Msg == WmNonClientLeftButtonDown && message.WParam == HitCloseButton)
        {
            // Windows tracks the caption press and sends Close only if it is released on the button.
            bool previous = captionClose;
            captionClose = true;
            try { base.WndProc(ref message); }
            finally { captionClose = previous; }
        }
        else base.WndProc(ref message);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint SendMessageW(nint window, int message, nint wParam, nint lParam);

    void QueueMinimumSizeUpdate()
    {
        if (minimumUpdateQueued || !IsHandleCreated || Disposing || IsDisposed || view == null) return;
        minimumUpdateQueued = true;
        BeginInvoke(UpdateMinimumSize);
    }

    void UpdateMinimumSize()
    {
        minimumUpdateQueued = false;
        if (Disposing || IsDisposed || WindowState == FormWindowState.Minimized) return;

        var workArea = Screen.FromHandle(Handle).WorkingArea;
        // The WPF page reports its full height, including wrapped status text and recovery actions.
        var pageHeightDip = Math.Max(MinimumClientSizeDip.Height, view.Page.ActualHeight);
        var minimumClient = new Size(LogicalToDeviceUnits(MinimumClientSizeDip.Width),
            (int)Math.Ceiling(pageHeightDip * DeviceDpi / DesignDpi));
        var natural = SizeFromClientSize(minimumClient);
        var minimum = new Size(Math.Min(natural.Width, workArea.Width), Math.Min(natural.Height, workArea.Height));
        if (MinimumSize == minimum) return;
        bool wasOnScreen = workArea.Contains(Bounds);
        MinimumSize = minimum;
        if (WindowState != FormWindowState.Normal) return;
        var bounds = Bounds;
        if (natural.Width > workArea.Width) { bounds.X = workArea.Left; bounds.Width = workArea.Width; }
        if (natural.Height > workArea.Height) { bounds.Y = workArea.Top; bounds.Height = workArea.Height; }
        if (wasOnScreen)
            bounds.Location = new Point(Math.Min(bounds.X, workArea.Right - bounds.Width), Math.Min(bounds.Y, workArea.Bottom - bounds.Height));
        if (Bounds != bounds) Bounds = bounds;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        QueueMinimumSizeUpdate();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        QueueMinimumSizeUpdate();
    }

    void ShowCodexLogin()
    {
        if (!controller.SigningIn || !controller.PickerUsesCodex)
        {
            codexLogin?.Close();
            return;
        }
        if (codexLogin != null) return;
        const int MessagePaddingPixels = 20;
        codexLogin = new HoodwinForm { StartPosition = FormStartPosition.CenterParent,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = BackColor, ForeColor = Color.White };
        var instructions = new Label { AutoSize = true, Padding = new Padding(MessagePaddingPixels) };
        codexLogin.Controls.Add(instructions);
        var login = codexLogin;
        login.Localize(() =>
        {
            login.Text = UiLanguage.Get("LocalCodexLogin");
            instructions.Text = UiLanguage.Get("CodexLoginHelp");
        });
        codexLogin.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || !controller.SigningIn) return;
            e.Cancel = true;
            controller.CancelPickerSignIn();
        };
        codexLogin.FormClosed += (_, _) => codexLogin = null;
        codexLogin.Show(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkTitleBar();
        QueueMinimumSizeUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            CloseUpdates();
            controller.Changed -= ShowCodexLogin;
            codexLogin?.Dispose();
            chatGptLanguageTestBrowser?.Dispose();
            view.Release();
            preferences?.Dispose();
            about?.Dispose();
        }
        base.Dispose(disposing);
    }
}
