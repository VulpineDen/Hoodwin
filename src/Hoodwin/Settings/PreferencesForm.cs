using System.Windows.Forms.Integration;
using Hoodwin.Desktop;

internal sealed class PreferencesForm : HoodwinForm
{
    static readonly Size PreferredClientSizeDip = new(820, 648);
    static readonly Size MinimumClientSizeDip = new(460, 340);
    readonly PreferencesView view;

    internal PreferencesForm(SetupController controller, OverlayHotkeys? hotkeys = null)
    {
        Localize(() => Text = "Hoodwin — " + UiLanguage.Get("Preferences"));
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = PreferredClientSizeDip;
        BackColor = LauncherBackground;
        view = new PreferencesView(controller, Close, hotkeys);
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
        view.CancelShortcut();
        view.CommitEdits();
    }

    protected override void WndProc(ref Message message)
    {
        const int WmNcLeftButtonDown = 0x00A1, WmNcRightButtonDown = 0x00A4, WmNcMiddleButtonDown = 0x00A7;
        // The native caption and sizing border are outside the WPF input route.
        if (message.Msg is WmNcLeftButtonDown or WmNcRightButtonDown or WmNcMiddleButtonDown)
        {
            view?.CancelShortcut();
            view?.EndEditing();
        }
        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Caption Close and Alt+F4 can arrive before WPF moves keyboard focus.
        if (view.CommitEdits() is { } failure && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = MessageBox.Show(this, failure + "\n\n" + UiLanguage.Get("CloseUnsaved"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        base.OnFormClosing(e);
        if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && Owner is { Visible: true } caller)
            caller.Activate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) view?.Release();
        base.Dispose(disposing);
    }
}
