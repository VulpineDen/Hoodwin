using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal sealed class AboutForm : GameFoxForm
{
    static readonly Size ClientSizeDip = new(360, 232);

    internal AboutForm()
    {
        Text = "GameFox — About";
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = ClientSizeDip;
        BackColor = LauncherBackground;
        var view = new AboutView();
        view.InitializeComponent();
        view.Fox.Source = LauncherView.Artwork("fox-face");
        view.CloseButton.Click += (_, _) => Close();
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
        Shown += (_, _) => view.CloseButton.Focus();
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
