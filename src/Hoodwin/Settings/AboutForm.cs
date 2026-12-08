using System.Windows.Forms.Integration;
using Hoodwin.Desktop;

internal sealed class AboutForm : HoodwinForm
{
    static readonly Size ClientSizeDip = new(360, 232);
    readonly LauncherForm launcher;

    internal AboutForm(LauncherForm launcher)
    {
        this.launcher = launcher;
        Localize(() => Text = "Hoodwin — " + UiLanguage.Get("About"));
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = ClientSizeDip;
        BackColor = LauncherBackground;
        var view = new AboutView();
        view.InitializeComponent();
        view.Fox.Source = LauncherView.Artwork("fox-face");
        view.CloseButton.Click += (_, _) => Close();
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
        SizeChanged += Recenter;
        launcher.LocationChanged += Recenter;
        launcher.SizeChanged += Recenter;
        Shown += (_, _) => view.CloseButton.Focus();
    }

    internal void Open()
    {
        CenterOnLauncher();
        if (!Visible) Show(launcher);
        Activate();
    }

    void Recenter(object? sender, EventArgs e) => CenterOnLauncher();

    void CenterOnLauncher()
    {
        if (launcher.WindowState == FormWindowState.Minimized) return;
        var bounds = launcher.Bounds;
        Location = new Point(bounds.Left + (bounds.Width - Width) / 2, bounds.Top + (bounds.Height - Height) / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            launcher.LocationChanged -= Recenter;
            launcher.SizeChanged -= Recenter;
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkTitleBar();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (Owner is { Visible: true } launcher) launcher.Activate();
    }
}
