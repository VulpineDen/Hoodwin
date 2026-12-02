internal sealed class StartupErrorForm : GameFoxForm
{
    const int DialogPaddingDip = 18, MessageWidthDip = 400, MaxMessageHeightDip = 200, ButtonWidthDip = 84;
    internal StartupErrorForm(string reason)
    {
        Text = "GameFox — Automatic connection";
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
        var heading = new Label { AutoSize = true, MaximumSize = new(MessageWidthDip, 0),
            Text = "GameFox could not restore the connection automatically." };
        var textSize = TextRenderer.MeasureText(reason, Font, new Size(MessageWidthDip, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
        var message = new TextBox { ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = BackColor, ForeColor = ForeColor,
            AccessibleName = "Connection error", Text = reason, Width = MessageWidthDip,
            Height = Math.Clamp(textSize.Height + Font.Height, Font.Height, MaxMessageHeightDip),
            ScrollBars = textSize.Height >= MaxMessageHeightDip ? ScrollBars.Vertical : ScrollBars.None,
            Margin = new Padding(0, DialogPaddingDip, 0, DialogPaddingDip) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, Width = ButtonWidthDip,
            Anchor = AnchorStyles.Right, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0xFF, 0x9D, 0x43), ForeColor = BackColor };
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
