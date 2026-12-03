using System.Globalization;
using System.Windows;
using System.Windows.Input;
using W = System.Windows.Controls;

namespace GameFox.Desktop;

public partial class PreferencesView : W.UserControl
{
    const int TimeoutStepSeconds = 1;
    readonly SetupController controller;
    bool initialized, released, rendering, timeoutEdited;
    bool archiveActionPending, measuring, measureAgain;
    int? measuredRevision;

    internal PreferencesView(SetupController controller, Action close)
    {
        this.controller = controller;
        InitializeComponent();
        Fox.Source = LauncherView.Artwork("fox-header-preferences");
        TimeoutHint.Text = $"Maximum time to wait for the next handshake ({HandshakeLimits.MinSeconds}–{HandshakeLimits.MaxSeconds} seconds).";
        OverlayLimits.Text = $"Dimming: {RegionSelection.MinDimmingPercent}–{RegionSelection.MaxDimmingPercent}%. Notification: {ResponseNotification.MinSeconds}–{ResponseNotification.MaxSeconds} seconds after completion.";
        MemoryLimits.Text = $"Text: {HistoryLimits.MinTextMiB}–{HistoryLimits.MaxTextMiB} MiB. Images: {HistoryLimits.MinImageMiB}–{HistoryLimits.MaxImageMiB} MiB. History depth and initial load: {HistoryLimits.MinHistoryTurns}–{HistoryLimits.MaxHistoryTurns} turns.";

        CloseButton.Click += (_, _) => close();
        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != Tabs) return;
            if (e.RemovedItems.Contains(GeneralTab)) CommitTimeout();
            ClearConfirmation.Visibility = Visibility.Collapsed;
            FooterHint.Visibility = GeneralTab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
            if (MemoryTab.IsSelected) _ = MeasureArchiveAsync();
        };
        TimeoutInput.TextChanged += (_, _) => timeoutEdited = true;
        TimeoutEditor.IsKeyboardFocusWithinChanged += (_, e) => { if (Equals(e.NewValue, false)) CommitTimeout(); };
        TimeoutInput.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Up && e.Key != Key.Down) return;
            StepTimeout(e.Key == Key.Up ? TimeoutStepSeconds : -TimeoutStepSeconds);
            e.Handled = true;
        };
        IncreaseTimeout.Click += (_, _) => StepTimeout(TimeoutStepSeconds);
        DecreaseTimeout.Click += (_, _) => StepTimeout(-TimeoutStepSeconds);

        ConnectSwitch(OverlayEnabled, controller.SaveOverlayEnabled, GeneralMessage);
        ConnectSwitch(Experimental, value => controller.SetExperimentalTextRender(value), GeneralMessage);
        ConnectSwitch(MinimizeReady, controller.SetMinimizeToTrayWhenReady, GeneralMessage);
        ConnectSwitch(AutoScroll, controller.SetChatAutoScroll, OverlayMessage);
        ConnectSwitch(HidePrefix, controller.SetHideGamePrefix, OverlayMessage);
        ConnectSwitch(Hdr, controller.SetHdrCorrection, OverlayMessage);
        ConnectSwitch(Timing, controller.SetDebugTiming, DebugMessage);
        ApplyOverlay.Click += (_, _) => ApplyOverlaySettings();
        ApplyMemory.Click += async (_, _) => await RunArchiveActionAsync(ApplyMemorySettingsAsync, MemoryResult,
            "Saved. The limits apply to this session and future launches.");
        async void ChangeHistorySaving(object sender, RoutedEventArgs e)
        {
            if (!rendering) await RunArchiveActionAsync(
                () => controller.SetSaveHistoryAsync(SaveHistory.IsChecked == true), ArchiveResult);
        }
        SaveHistory.Checked += ChangeHistorySaving;
        SaveHistory.Unchecked += ChangeHistorySaving;
        OpenFolder.Click += (_, _) =>
        {
            try { controller.Conversation?.Archive.OpenFolder(); ArchiveResult.Text = ""; }
            catch (Exception ex) when (IsPreferenceError(ex) || ex is System.ComponentModel.Win32Exception)
            { ArchiveResult.Text = "Could not open the history folder. " + ex.Message; }
        };
        RefreshSize.Click += async (_, _) => await MeasureArchiveAsync();
        ClearHistory.Click += (_, _) => { ClearConfirmation.Visibility = Visibility.Visible; CancelClear.Focus(); };
        CancelClear.Click += (_, _) => { ClearConfirmation.Visibility = Visibility.Collapsed; ClearHistory.Focus(); };
        ConfirmClear.Click += async (_, _) =>
        {
            ClearConfirmation.Visibility = Visibility.Collapsed;
            await RunArchiveActionAsync(() => controller.Conversation!.ClearSavedHistoryAsync(), ArchiveResult, "Local history cleared.");
            if (!released) ClearHistory.Focus();
        };
        RetryHistory.Click += async (_, _) => await RunArchiveActionAsync(async () =>
        {
            await controller.ApplySavedHistoryLimitsAsync();
            MemoryResult.Text = "";
        }, ArchiveResult, "History saved.");

        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Render();
    }

    internal void Release()
    {
        released = true;
        controller.Changed -= Render;
        if (controller.Conversation != null) controller.Conversation.Changed -= Render;
    }

    static bool IsPreferenceError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;

    static bool TryNumber(string text, out int number) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number);

    static int ReadNumber(W.TextBox field, string label)
    {
        if (TryNumber(field.Text, out int number)) return number;
        throw new InvalidDataException(label + " must be a whole number.");
    }

    void StepTimeout(int step)
    {
        int current = TryNumber(TimeoutInput.Text, out int draft) ? draft : controller.Settings.HandshakeTimeoutSeconds;
        int bounded = Math.Clamp(current, HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds);
        TimeoutInput.Focus();
        TimeoutInput.Text = Math.Clamp(bounded + step, HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds).ToString();
        TimeoutInput.SelectAll();
    }

    internal bool CommitTimeout()
    {
        if (!initialized || !timeoutEdited || released) return true;
        if (!TryNumber(TimeoutInput.Text, out int seconds) || seconds is < HandshakeLimits.MinSeconds or > HandshakeLimits.MaxSeconds)
        {
            TimeoutMessage.Text = $"Enter a whole number from {HandshakeLimits.MinSeconds} to {HandshakeLimits.MaxSeconds}. Saved value: {controller.Settings.HandshakeTimeoutSeconds} seconds.";
            return true; // An incomplete draft never prevents leaving the page or closing the window.
        }
        try
        {
            controller.SetHandshakeTimeoutSeconds(seconds);
            ShowSavedTimeout();
            TimeoutMessage.Text = "";
            return true;
        }
        catch (Exception ex) when (IsPreferenceError(ex))
        {
            TimeoutMessage.Text = "Could not save handshake timeout. " + ex.Message;
            return false;
        }
    }

    void ShowSavedTimeout()
    {
        string saved = controller.Settings.HandshakeTimeoutSeconds.ToString();
        if (TimeoutInput.Text != saved) TimeoutInput.Text = saved;
        timeoutEdited = false;
    }

    void ConnectSwitch(W.CheckBox box, Action<bool> save, W.TextBlock feedback)
    {
        void Change(object sender, RoutedEventArgs e)
        {
            if (rendering) return;
            try { save(box.IsChecked == true); feedback.Text = ""; }
            catch (Exception ex) when (IsPreferenceError(ex)) { feedback.Text = "Could not save preference. " + ex.Message; }
            Render();
        }
        box.Checked += Change;
        box.Unchecked += Change;
    }

    void ApplyOverlaySettings()
    {
        try
        {
            controller.SetHotkeys(HotkeySpec.Parse(AttachKey.Text), HotkeySpec.Parse(ChatKey.Text), EscapeGame.IsChecked == true,
                ReadNumber(Duration, "Notification duration"), HotkeySpec.Parse(CaptureKey.Text), HotkeySpec.Parse(RegionKey.Text),
                ReadNumber(Dim, "Region dimming"));
            OverlayResult.Text = "Saved. If a shortcut is in use, the tray reports the conflict.";
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { OverlayResult.Text = ex.Message; }
    }

    Task ApplyMemorySettingsAsync() => controller.SetHistoryMemoryAsync(ReadNumber(TextBudget, "Text budget"),
        ReadNumber(ImageBudget, "Image budget"), ReadNumber(Depth, "History depth"), ReadNumber(Preload, "Initial load"));

    async Task RunArchiveActionAsync(Func<Task> action, W.TextBlock feedback, string success = "")
    {
        if (archiveActionPending) return;
        archiveActionPending = true;
        try
        {
            var pending = action();
            Render();
            await pending;
            feedback.Text = success;
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { feedback.Text = ex.Message; }
        finally { archiveActionPending = false; Render(); }
    }

    async Task MeasureArchiveAsync()
    {
        if (released || !MemoryTab.IsSelected || controller.Conversation is not { } conversation) return;
        if (measuring) { measureAgain = true; return; }
        measuring = true;
        try
        {
            do
            {
                measureAgain = false;
                measuredRevision = conversation.ArchiveRevision;
                var size = await conversation.SavedHistorySizeAsync();
                if (!released) ArchiveSize.Text = $"Saved history: {size / (double)HistoryLimits.BytesPerMiB:N2} MiB ({size:N0} bytes)";
            } while (measureAgain && !released && MemoryTab.IsSelected);
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { if (!released) ArchiveSize.Text = "Saved history size unavailable. " + ex.Message; }
        finally { measuring = false; }
    }

    void Render()
    {
        if (released) return;
        Tabs.IsEnabled = controller.SettingsLoaded;
        if (!controller.SettingsLoaded) return;
        rendering = true;
        var settings = controller.Settings;
        if (!initialized)
        {
            AttachKey.Text = settings.AttachHotkey.ToString();
            ChatKey.Text = settings.ChatHotkey.ToString();
            CaptureKey.Text = settings.ScreenshotHotkey.ToString();
            RegionKey.Text = settings.RegionHotkey.ToString();
            Dim.Text = settings.RegionDimmingPercent.ToString();
            Duration.Text = settings.ResponseNotificationSeconds.ToString();
            EscapeGame.IsChecked = settings.SendEscapeToGame;
            TextBudget.Text = settings.HistoryTextMemoryMiB.ToString();
            ImageBudget.Text = settings.HistoryImageMemoryMiB.ToString();
            Depth.Text = settings.HistoryDepth.ToString();
            Preload.Text = settings.HistoryPreload.ToString();
            initialized = true;
        }
        if (!timeoutEdited) ShowSavedTimeout();
        OverlayEnabled.IsChecked = settings.OverlayEnabled;
        Experimental.IsChecked = settings.ExperimentalTextRender;
        Experimental.IsEnabled = controller.CanChangeTextRender;
        MinimizeReady.IsChecked = settings.MinimizeToTrayWhenReady;
        Hdr.IsChecked = settings.HdrCorrectionEnabled;
        AutoScroll.IsChecked = settings.ChatAutoScrollEnabled;
        HidePrefix.IsChecked = settings.HideGamePrefix;
        GameStatus.Text = controller.Games?.Status ?? "No target attached.";
        Timing.IsChecked = settings.DebugStartupTimingEnabled;
        TimingStatus.Text = Timing.IsChecked == true ? "Timing diagnostics enabled." : "Timing diagnostics disabled. Existing log files are retained.";
        SaveHistory.IsChecked = settings.SaveHistoryEnabled;
        var conversation = controller.Conversation;
        bool archiveAvailable = conversation != null && !conversation.HistoryBusy && !archiveActionPending;
        ApplyMemory.IsEnabled = !archiveActionPending && conversation?.HistoryBusy != true;
        SaveHistory.IsEnabled = ClearHistory.IsEnabled = ConfirmClear.IsEnabled = RetryHistory.IsEnabled = archiveAvailable;
        OpenFolder.IsEnabled = RefreshSize.IsEnabled = conversation != null;
        ArchiveNotice.Text = conversation?.ArchiveNotice ?? "";
        RetryHistory.Visibility = conversation?.ArchiveNotice == null ? Visibility.Collapsed : Visibility.Visible;
        rendering = false;
        if (MemoryTab.IsSelected && archiveAvailable && measuredRevision != conversation!.ArchiveRevision)
            _ = MeasureArchiveAsync();
    }
}
