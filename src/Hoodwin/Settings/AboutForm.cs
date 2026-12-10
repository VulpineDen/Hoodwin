using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using Hoodwin.Desktop;
using TextBlock = System.Windows.Controls.TextBlock;

internal sealed class AboutForm : HoodwinForm
{
    static readonly Size ClientSizeDip = new(360, 338);
    static readonly Uri KoFiPage = new("https://ko-fi.com/hoodwin");
    const string Author = "Vladyslav Merdov";
    readonly LauncherForm launcher;

    internal AboutForm(LauncherForm launcher, Action<Uri>? openPage = null)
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
        view.KoFiBadge.Source = LauncherView.Artwork("ko-fi-button");
        var assembly = typeof(AboutForm).Assembly;
        var productVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version!.ToString();
        view.VersionText.SetBinding(TextBlock.TextProperty, UiLanguage.Binding("AboutVersion", productVersion));
        view.AuthorText.SetBinding(TextBlock.TextProperty, UiLanguage.Binding("AboutCreatedBy", Author));
        view.KoFiButton.Click += (_, _) => OpenSupportPage(openPage ?? OpenBrowser);
        view.CloseButton.Click += (_, _) => Close();
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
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

    void OpenSupportPage(Action<Uri> openPage)
    {
        try { openPage(KoFiPage); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, UiLanguage.Get("AboutOpenKoFiFailed") + Environment.NewLine + KoFiPage.AbsoluteUri,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static void OpenBrowser(Uri page)
    {
        using var browser = Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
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
