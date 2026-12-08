internal sealed class StartupErrorForm : HoodwinForm
{
    const int DialogPaddingDip = 18, MessageWidthDip = 400, MaxMessageHeightDip = 200, ButtonWidthDip = 84;
    internal StartupErrorForm(UiMessage reason)
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = LauncherBackground;
        ForeColor = Color.White;
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(DialogPaddingDip) };
        var heading = new Label { AutoSize = true, MaximumSize = new(MessageWidthDip, 0) };
        var message = new TextBox { ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = BackColor, ForeColor = ForeColor,
            Width = MessageWidthDip,
            Margin = new Padding(0, DialogPaddingDip, 0, DialogPaddingDip) };
        var ok = new Button { DialogResult = DialogResult.OK, AutoSize = true, Width = ButtonWidthDip,
            Anchor = AnchorStyles.Right, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0xFF, 0x9D, 0x43), ForeColor = BackColor };
        Localize(() =>
        {
            Text = "Hoodwin — " + UiLanguage.Get("AutoConnection");
            heading.Text = UiLanguage.Get("AutoRestoreFailed");
            message.AccessibleName = UiLanguage.Get("ConnectionError");
            message.Text = reason.ToString();
            var size = TextRenderer.MeasureText(message.Text, Font, new Size(MessageWidthDip, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            message.Height = Math.Clamp(size.Height + Font.Height, Font.Height, MaxMessageHeightDip);
            message.ScrollBars = size.Height >= MaxMessageHeightDip ? ScrollBars.Vertical : ScrollBars.None;
            ok.Text = UiLanguage.Get("Understood");
        });
        panel.Controls.AddRange([heading, message, ok]);
        Controls.Add(panel);
        AcceptButton = CancelButton = ok;
        ActiveControl = ok;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkTitleBar();
    }
}
