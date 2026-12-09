internal sealed class ReleaseResultForm : HoodwinForm
{
    const int DialogPaddingDip = 22, MessageWidthDip = 300, ButtonGapDip = 16;
    static readonly Size CloseButtonMinimumDip = new(96, 32);
    readonly Label message = new() { AutoSize = true, MaximumSize = new(MessageWidthDip, 0),
        Anchor = AnchorStyles.None, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty };
    readonly LinkLabel link = new() { AutoSize = true, MaximumSize = new(MessageWidthDip, 0),
        Anchor = AnchorStyles.None, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty,
        LinkColor = Color.FromArgb(0xDD, 0xB3, 0x8F), TabStop = true };
    ReleaseResult current = new("UpdateChecking");

    internal ReleaseResultForm(Action open)
    {
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = LauncherBackground;
        ForeColor = Color.White;
        var panel = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(DialogPaddingDip) };
        panel.ColumnStyles.Add(new(SizeType.Absolute, MessageWidthDip));
        var close = new Button { AutoSize = true, MinimumSize = CloseButtonMinimumDip,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x2D, 0x31, 0x3A),
            Anchor = AnchorStyles.None, Margin = new(0, ButtonGapDip, 0, 0) };
        close.FlatAppearance.BorderColor = Color.FromArgb(0x54, 0x59, 0x62);
        close.Click += (_, _) => Close();
        link.LinkClicked += (_, _) => open();
        panel.Controls.Add(message, 0, 0);
        panel.Controls.Add(link, 0, 1);
        panel.Controls.Add(close, 0, 2);
        Controls.Add(panel);
        CancelButton = close;
        Localize(() => {
            Text = "Hoodwin — " + UiLanguage.Get("CheckUpdates");
            close.Text = UiLanguage.Get("Close");
            Display(current);
        });
        Shown += (_, _) => CenterToParent();
    }

    internal void Display(ReleaseResult result)
    {
        current = result;
        bool available = result.Available != null;
        link.Text = available ? result.Text : "";
        message.Text = available ? "" : result.Text;
        link.Visible = available;
        message.Visible = !available;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkTitleBar();
    }
}
