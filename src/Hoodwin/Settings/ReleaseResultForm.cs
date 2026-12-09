internal sealed class ReleaseResultForm : HoodwinForm
{
    const int DialogPaddingDip = 18, MessageWidthDip = 360;
    readonly Label message = new() { AutoSize = true, MaximumSize = new(MessageWidthDip, 0) };
    readonly LinkLabel link = new() { AutoSize = true, MaximumSize = new(MessageWidthDip, 0),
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
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(DialogPaddingDip) };
        var close = new Button { AutoSize = true, FlatStyle = FlatStyle.Flat, Anchor = AnchorStyles.Right };
        close.Click += (_, _) => Close();
        link.LinkClicked += (_, _) => open();
        panel.Controls.AddRange([message, link, close]);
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
