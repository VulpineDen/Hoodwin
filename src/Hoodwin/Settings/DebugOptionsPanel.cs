internal sealed class DebugOptionsPanel : UserControl
{
    static readonly int[] RowHeights = [48, 42, 72, 64, 64, SettingsLayout.FillRemainingHeight];

    readonly SetupController controller;
    readonly CheckBox timing = new() { Text = "Enable connection timing diagnostics", AutoSize = true };
    readonly Label status = new() { Dock = DockStyle.Fill };
    bool updating;

    public DebugOptionsPanel(SetupController controller)
    {
        this.controller = controller;
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = SettingsLayout.PagePadding, ColumnCount = 1, RowCount = RowHeights.Length };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in RowHeights)
            layout.RowStyles.Add(height == SettingsLayout.FillRemainingHeight
                ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        layout.Controls.Add(new Label { Text = "Debug options", Font = new Font(Font.FontFamily, SettingsLayout.PageHeadingFontSizePoints, FontStyle.Bold), Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(timing, 0, 1);
        layout.Controls.Add(new Label {
            Text = "Off by default. Changes apply immediately and are saved for the next launch. Enable this before reproducing a slow connection, then turn it off when finished.",
            Dock = DockStyle.Fill
        }, 0, 2);
        layout.Controls.Add(new Label {
            Text = "Records connection phases and timings in a bounded local log. Message text, chat identifiers, images and credentials are not recorded. Nothing is uploaded.",
            Dock = DockStyle.Fill
        }, 0, 3);
        layout.Controls.Add(status, 0, 4);
        Controls.Add(layout);
        timing.CheckedChanged += (_, _) => {
            if (updating) return;
            try { controller.SetDebugTiming(timing.Checked); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Render();
                status.Text = "The debug setting could not be saved. " + ex.Message;
            }
        };
        controller.Changed += Render;
        Disposed += (_, _) => controller.Changed -= Render;
        Render();
    }

    void Render()
    {
        if (IsDisposed) return;
        updating = true;
        timing.Checked = controller.Settings.DebugStartupTimingEnabled;
        status.Text = timing.Checked
            ? "Timing diagnostics: enabled. Turn this option off after reproducing the issue."
            : "Timing diagnostics: disabled. Existing diagnostic files are retained.";
        updating = false;
    }
}
