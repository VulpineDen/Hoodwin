using System.Windows;
using System.Windows.Input;
using W = System.Windows.Controls;

namespace Hoodwin.Desktop;

public partial class PreferencesView : W.UserControl
{
    const int TimeoutStepSeconds = 1;
    readonly SetupController controller;
    readonly Dictionary<ResponsePopupPosition, W.ComboBoxItem> popupPositions = new();
    bool released, rendering;
    bool archiveActionPending, measuring, measureAgain;
    int? measuredRevision;

    internal PreferencesView(SetupController controller, Action close, OverlayHotkeys? hotkeys = null)
    {
        this.controller = controller;
        InitializeComponent();
        OpenDataFolder.CommandParameter = controller.DataDirectory;
        Fox.Source = LauncherView.Artwork("fox-header-preferences");
        TimeoutHint.Text = $"Maximum time to wait for the next handshake ({HandshakeLimits.MinSeconds}–{HandshakeLimits.MaxSeconds} seconds).";
        DimmingHint.Text = $"Darken the area outside your selection, from {RegionSelection.MinDimmingPercent}% (clear) to {RegionSelection.MaxDimmingPercent}% (black).";
        DurationHint.Text = $"Keep the response popup visible for {ResponseNotification.MinSeconds}–{ResponseNotification.MaxSeconds} seconds after the reply finishes.";
        TextBudgetHint.Text = $"Limit the memory used for chat history text to {HistoryLimits.MinTextMiB}–{HistoryLimits.MaxTextMiB} MiB.";
        ImageBudgetHint.Text = $"Limit the memory used for cached chat images to {HistoryLimits.MinImageMiB}–{HistoryLimits.MaxImageMiB} MiB.";
        DepthHint.Text = $"Keep {HistoryLimits.MinHistoryTurns}–{HistoryLimits.MaxHistoryTurns} completed turns. Lowering this limit permanently removes turns beyond it and their images.";
        PreloadHint.Text = $"Choose how many recent turns to load when chat opens ({HistoryLimits.MinHistoryTurns}–{HistoryLimits.MaxHistoryTurns} turns).";

        ConnectEditors();
        ConnectShortcutButtons(hotkeys);
        CloseButton.Click += (_, _) => close();
        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != Tabs) return;
            CancelShortcut();
            CommitEdits();
            ClearConfirmation.Visibility = Visibility.Collapsed;
            FooterHint.Visibility = GeneralTab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
            if (MemoryTab.IsSelected) _ = MeasureArchiveAsync();
        };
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
        ConnectSwitch(CompressImages, controller.SetCompressImagesBeforeSending, CompressionMessage);
        ConnectSwitch(AutoScroll, controller.SetChatAutoScroll, OverlayMessage);
        ConnectSwitch(AnimatePopup, controller.SetAnimateResponsePopup, OverlayMessage);
        ConnectSwitch(CtrlEnterToSend, controller.SetUseCtrlEnterToSend, OverlayMessage);
        ConnectSwitch(TranslucentMessages, controller.SetTranslucentMessageBackgrounds, OverlayMessage);
        ConnectSwitch(HidePrefix, controller.SetHideGamePrefix, OverlayMessage);
        ConnectSwitch(Hdr, controller.SetHdrCorrection, OverlayMessage);
        ConnectSwitch(Timing, controller.SetDebugTiming, DebugMessage);
        ConnectSwitch(EscapeGame, value => controller.SetHotkeys(controller.Settings.AttachHotkey, controller.Settings.ChatHotkey, value), OverlayMessage);
        void AddPosition(ResponsePopupPosition position, string label)
        {
            var item = new W.ComboBoxItem { Content = label, Tag = position };
            popupPositions.Add(position, item);
            PopupPosition.Items.Add(item);
        }
        AddPosition(ResponsePopupPosition.BottomLeft, "Bottom left");
        AddPosition(ResponsePopupPosition.BottomCenter, "Bottom center");
        AddPosition(ResponsePopupPosition.BottomRight, "Bottom right");
        PopupPosition.SelectionChanged += (_, e) =>
        {
            if (rendering || e.AddedItems.Count == 0 || e.AddedItems[0] is not W.ComboBoxItem { Tag: ResponsePopupPosition position }) return;
            try { controller.SetResponsePopupPosition(position); OverlayMessage.Text = ""; }
            catch (Exception ex) when (IsPreferenceError(ex)) { OverlayMessage.Text = "Could not save preference. " + ex.Message; }
            Render();
        };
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
            memoryApplyError = null;
            ShowEditorFeedback(MemoryResult);
        }, ArchiveResult, "History saved.");

        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Render();
    }

    void OpenDataFolderExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        try { WindowsFolder.Open((string)e.Parameter); DataFolderMessage.Text = ""; }
        catch (Exception ex) when (IsPreferenceError(ex) || ex is System.ComponentModel.Win32Exception)
        { DataFolderMessage.Text = "Could not open the data folder. " + ex.Message; }
        e.Handled = true;
    }

    internal void Release()
    {
        CancelShortcut();
        localHotkeys?.Dispose();
        released = true;
        controller.Changed -= Render;
        if (controller.Conversation != null) controller.Conversation.Changed -= Render;
    }

    static bool IsPreferenceError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;

    void StepTimeout(int step)
    {
        int bounded = BoundedNumber(TimeoutInput.Text, HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds)
            ?? controller.Settings.HandshakeTimeoutSeconds;
        TimeoutInput.Focus();
        TimeoutInput.Text = Math.Clamp(bounded + step, HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds).ToString();
        TimeoutInput.SelectAll();
        CommitEditor(TimeoutInput);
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
        RenderShortcuts(settings);
        foreach (var (field, editor) in editors)
            if (!edited.Contains(field)) ShowSavedField(field, editor);
        EscapeGame.IsChecked = settings.SendEscapeToGame;
        OverlayEnabled.IsChecked = settings.OverlayEnabled;
        Experimental.IsChecked = settings.ExperimentalTextRender;
        Experimental.IsEnabled = controller.CanChangeTextRender;
        MinimizeReady.IsChecked = settings.MinimizeToTrayWhenReady;
        CompressImages.IsChecked = settings.CompressImagesBeforeSending;
        Hdr.IsChecked = settings.HdrCorrectionEnabled;
        AutoScroll.IsChecked = settings.ChatAutoScrollEnabled;
        AnimatePopup.IsChecked = settings.AnimateResponsePopup;
        CtrlEnterToSend.IsChecked = settings.UseCtrlEnterToSend;
        TranslucentMessages.IsChecked = settings.TranslucentMessageBackgrounds;
        PopupPosition.SelectedItem = popupPositions[settings.ResponsePopupPosition];
        HidePrefix.IsChecked = settings.HideGamePrefix;
        GameStatus.Text = controller.Games?.Status ?? "No target attached.";
        Timing.IsChecked = settings.DebugStartupTimingEnabled;
        TimingStatus.Text = Timing.IsChecked == true ? "Timing diagnostics enabled." : "Timing diagnostics disabled. Existing log files are retained.";
        SaveHistory.IsChecked = settings.SaveHistoryEnabled;
        var conversation = controller.Conversation;
        bool archiveAvailable = conversation != null && !conversation.HistoryBusy && !archiveActionPending;
        SaveHistory.IsEnabled = ClearHistory.IsEnabled = ConfirmClear.IsEnabled = RetryHistory.IsEnabled = archiveAvailable;
        OpenFolder.IsEnabled = RefreshSize.IsEnabled = conversation != null;
        ArchiveNotice.Text = conversation?.ArchiveNotice ?? "";
        RetryHistory.Visibility = conversation?.ArchiveNotice == null ? Visibility.Collapsed : Visibility.Visible;
        rendering = false;
        if (MemoryTab.IsSelected && archiveAvailable && measuredRevision != conversation!.ArchiveRevision)
            _ = MeasureArchiveAsync();
    }
}
