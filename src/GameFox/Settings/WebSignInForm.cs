using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal abstract class WebSignInForm : GameFoxForm
{
    const int SignInHeaderHeightDip = 72;
    static readonly Size MinimumVisibleWindowSizeDip = new(510, 420);
    ProviderSignInHeader? header;
    ElementHost? headerHost;

    protected void SetSignInSite(string site)
    {
        if (header == null) return;
        header.Site.Text = site;
        header.Site.ToolTip = site;
    }

    protected void HideSignInHeader() => headerHost?.Hide();

    protected void PrepareSignInWindow(string title, Form? owner, Size preferredSizeDip)
    {
        if (headerHost == null)
        {
            header = new ProviderSignInHeader();
            header.InitializeComponent();
            header.ProviderTitle.Text = title;
            header.Fox.Source = LauncherView.Artwork("fox-header-preferences");
            header.CloseButton.Click += (_, _) => Close();
            headerHost = new ElementHost { Dock = DockStyle.Top, Child = header };
            Controls.Add(headerHost);
        }
        ShowInTaskbar = owner == null;
        PositionOver(owner, preferredSizeDip, MinimumVisibleWindowSizeDip);
        headerHost.Height = (int)Math.Round((double)SignInHeaderHeightDip * (owner?.DeviceDpi ?? DeviceDpi) / DesignDpi);
        headerHost.Show();
        UseDarkTitleBar();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (headerHost != null) headerHost.Height = LogicalToDeviceUnits(SignInHeaderHeightDip);
    }
}
