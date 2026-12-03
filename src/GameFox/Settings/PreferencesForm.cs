using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal sealed class PreferencesForm : GameFoxForm
{
    static readonly Size PreferredClientSizeDip = new(820, 648);
    static readonly Size MinimumClientSizeDip = new(460, 340);
    readonly PreferencesView view;

    internal PreferencesForm(SetupController controller)
    {
        Text = "GameFox — Preferences";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = PreferredClientSizeDip;
        BackColor = LauncherBackground;
        view = new PreferencesView(controller, Close);
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var work = Screen.FromControl(Owner ?? this).WorkingArea;
        var minimum = SizeFromClientSize(LogicalToDeviceUnits(MinimumClientSizeDip));
        MinimumSize = new Size(Math.Min(minimum.Width, work.Width), Math.Min(minimum.Height, work.Height));
        var size = SizeFromClientSize(LogicalToDeviceUnits(PreferredClientSizeDip));
        Size = new Size(Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height));
        if (Owner != null) CenterToParent();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkTitleBar();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        view.CommitTimeout();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Caption Close and Alt+F4 can arrive before WPF moves keyboard focus.
        if (!view.CommitTimeout() && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = MessageBox.Show(this, view.TimeoutMessage.Text + "\n\nClose without saving this change?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) view?.Release();
        base.Dispose(disposing);
    }
}
