internal sealed class GameSessionPanel : UserControl
{
    const int DimmingStepPercent = 5;
    const int HotkeyInputWidth = 240;
    const int OptionInputWidth = 100;
    static readonly Size StatusMaximumSize = new(540, 0);

    readonly SetupController controller;
    readonly TextBox attach = new() { Width = HotkeyInputWidth };
    readonly TextBox chat = new() { Width = HotkeyInputWidth };
    readonly TextBox screenshot = new() { Width = HotkeyInputWidth };
    readonly TextBox region = new() { Width = HotkeyInputWidth };
    readonly NumericUpDown regionDimming = new() { Minimum = RegionSelection.MinDimmingPercent, Maximum = RegionSelection.MaxDimmingPercent, Increment = DimmingStepPercent, Value = RegionSelection.DefaultDimmingPercent, Width = OptionInputWidth };
    readonly CheckBox escape = new() { Text = "Send ESC to the game when opening chat", AutoSize = true };
    readonly CheckBox hdrCorrection = new() { Text = "HDR correction (saved immediately)", AutoSize = true };
    readonly CheckBox autoScroll = new() { Text = "Auto-scroll (saved immediately)", AutoSize = true };
    readonly CheckBox hideGamePrefix = new() { Text = "Hide game prefix in chat", AutoSize = true };
    readonly NumericUpDown responseSeconds = new() { Minimum = ResponseNotification.MinSeconds, Maximum = ResponseNotification.MaxSeconds, Value = ResponseNotification.DefaultSeconds, Width = OptionInputWidth };
    readonly Label status = new() { AutoSize = true, MaximumSize = StatusMaximumSize };
    readonly Label feedback = new() { AutoSize = true, MaximumSize = StatusMaximumSize };
    bool loaded;
    public GameSessionPanel(SetupController controller)
    {
        const float OverlayTitleFontSizePoints = 16;
        var helpTextMaximumSize = new Size(490, 0);
        var instructionsMargin = new Padding(3, 12, 3, 16);
        var autoScrollHelpMargin = new Padding(3, 3, 3, 12);
        var optionLabelMargin = new Padding(3, 12, 3, 3);
        this.controller = controller; Dock = DockStyle.Fill;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = SettingsLayout.PagePadding };
        panel.Controls.Add(new Label { Text = "Overlay and explicit attachment", AutoSize = true, Font = new Font(Font.FontFamily, OverlayTitleFontSizePoints, FontStyle.Bold) });
        panel.Controls.Add(new Label { Text = "Focus the game and press Attach. Chat opens separately.\r\nEnter: newline. Ctrl+Enter: send. Esc: close chat.", AutoSize = true, Margin = instructionsMargin });
        panel.Controls.Add(autoScroll);
        panel.Controls.Add(new Label { Text = "Follow new messages and responses in chat. Restored history opens at the latest message either way.", AutoSize = true, MaximumSize = helpTextMaximumSize, Margin = autoScrollHelpMargin });
        autoScroll.CheckedChanged += (_, _) => {
            try { controller.SetChatAutoScroll(autoScroll.Checked); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                autoScroll.Checked = controller.Settings.ChatAutoScrollEnabled;
                feedback.Text = "Could not save auto-scroll preference. " + ex.Message;
            }
        };
        panel.Controls.Add(hideGamePrefix);
        hideGamePrefix.CheckedChanged += (_, _) => {
            try { controller.SetHideGamePrefix(hideGamePrefix.Checked); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                hideGamePrefix.Checked = controller.Settings.HideGamePrefix;
                feedback.Text = "Could not save game prefix preference. " + ex.Message;
            }
        };
        panel.Controls.Add(new Label { Text = "Attachment hotkey", AutoSize = true }); panel.Controls.Add(attach);
        panel.Controls.Add(new Label { Text = "Chat toggle hotkey", AutoSize = true }); panel.Controls.Add(chat);
        panel.Controls.Add(new Label { Text = "Screenshot preview hotkey (Send is a separate button)", AutoSize = true }); panel.Controls.Add(screenshot);
        panel.Controls.Add(new Label { Text = "Region selection hotkey (drag inside the game; Esc cancels)", AutoSize = true }); panel.Controls.Add(region);
        panel.Controls.Add(new Label { Text = "Examples: Ctrl+Alt+F8, Ctrl+Shift+G. Use distinct combinations.", AutoSize = true });
        panel.Controls.Add(new Label { Text = "Region selection dimming (%)", AutoSize = true, Margin = optionLabelMargin });
        panel.Controls.Add(regionDimming);
        panel.Controls.Add(new Label { Text = $"{RegionSelection.MinDimmingPercent}%: no dimming · {RegionSelection.MaxDimmingPercent}%: black outside the selection · Default: {RegionSelection.DefaultDimmingPercent}%", AutoSize = true, MaximumSize = helpTextMaximumSize });
        panel.Controls.Add(hdrCorrection);
        hdrCorrection.CheckedChanged += (_, _) => {
            try { controller.SetHdrCorrection(hdrCorrection.Checked); }
            catch (Exception ex) { hdrCorrection.Checked = controller.Settings.HdrCorrectionEnabled; feedback.Text = ex.Message; }
        };
        panel.Controls.Add(escape);
        panel.Controls.Add(new Label { Text = "ESC is optional and does not guarantee a pause. It is never sent on close.", AutoSize = true });
        panel.Controls.Add(new Label { Text = "Click outside to hide chat and keep its draft. An open capture preview is cancelled.", AutoSize = true, MaximumSize = helpTextMaximumSize });
        panel.Controls.Add(new Label { Text = $"Response notification: seconds after completion ({ResponseNotification.MinSeconds}–{ResponseNotification.MaxSeconds})", AutoSize = true, Margin = optionLabelMargin });
        panel.Controls.Add(responseSeconds);
        var save = new Button { Text = "Apply", AutoSize = true };
        save.Click += (_, _) => {
            try { controller.SetHotkeys(HotkeySpec.Parse(attach.Text), HotkeySpec.Parse(chat.Text), escape.Checked, (int)responseSeconds.Value, HotkeySpec.Parse(screenshot.Text), HotkeySpec.Parse(region.Text), (int)regionDimming.Value); feedback.Text = "Saved. If a hotkey is in use, the tray reports the conflict."; }
            catch (Exception ex) { feedback.Text = ex.Message; }
        };
        panel.Controls.Add(save); panel.Controls.Add(feedback); panel.Controls.Add(status); Controls.Add(panel);
        controller.Changed += Render;
        Disposed += (_, _) => controller.Changed -= Render;
        Render();
    }
    void Render()
    {
        if (IsDisposed) return;
        autoScroll.Checked = controller.Settings.ChatAutoScrollEnabled;
        hideGamePrefix.Checked = controller.Settings.HideGamePrefix;
        hdrCorrection.Checked = controller.Settings.HdrCorrectionEnabled;
        if (!loaded && controller.State != ConnectionState.Starting) {
            attach.Text = controller.Settings.AttachHotkey.ToString(); chat.Text = controller.Settings.ChatHotkey.ToString();
            screenshot.Text = controller.Settings.ScreenshotHotkey.ToString();
            region.Text = controller.Settings.RegionHotkey.ToString();
            regionDimming.Value = controller.Settings.RegionDimmingPercent;
            escape.Checked = controller.Settings.SendEscapeToGame;
            responseSeconds.Value = controller.Settings.ResponseNotificationSeconds; loaded = true;
        }
        status.Text = controller.Games?.Status ?? "No target attached.";
    }
}
