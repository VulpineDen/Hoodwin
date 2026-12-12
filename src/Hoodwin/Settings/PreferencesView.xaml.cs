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

    internal PreferencesView(SetupController controller, Action close, OverlayHotkeys hotkeys)
    {
        this.controller = controller;
        InitializeComponent();
        LanguagePicker.ItemsSource = UiLanguage.Choices;
        LanguagePicker.SelectionChanged += (_, _) =>
        {
            if (rendering || LanguagePicker.SelectedValue is not string tag) return;
            try { controller.SetUiLanguage(tag); Feedback(GeneralMessage, default); }
            catch (Exception ex) when (IsPreferenceError(ex)) { Feedback(GeneralMessage, UiMessage.WithDetail("SavePreferenceError", ex)); }
            Render();
        };
        OpenDataFolder.CommandParameter = controller.DataDirectory;
        Fox.Source = LauncherView.Artwork("fox-header-preferences");
        ConnectEditors();
        recorder = hotkeys;
        ConnectShortcutButtons();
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
        ConnectSwitch(UseWindowsGraphicsCapture, controller.SetUseWindowsGraphicsCapture, GeneralMessage);
        ConnectSwitch(CompressImages, controller.SetCompressImagesBeforeSending, CompressionMessage);
        ConnectSwitch(AutoScroll, controller.SetChatAutoScroll, OverlayMessage);
        ConnectSwitch(AnimatePopup, controller.SetAnimateResponsePopup, OverlayMessage);
        ConnectSwitch(CtrlEnterToSend, controller.SetUseCtrlEnterToSend, OverlayMessage);
        ConnectSwitch(TranslucentMessages, controller.SetTranslucentMessageBackgrounds, OverlayMessage);
        ConnectSwitch(HidePrefix, controller.SetHideGamePrefix, OverlayMessage);
        ConnectSwitch(Hdr, controller.SetHdrCorrection, OverlayMessage);
        ConnectSwitch(Timing, controller.SetDebugTiming, DebugMessage);
        ConnectSwitch(ChatGptHandshakeDiagnostics, controller.SetDebugChatGptHandshake, DebugMessage);
        ConnectSwitch(ChatGptDomDiagnostics, controller.SetDebugChatGptDom, DebugMessage);
        ConnectSwitch(EscapeGame, value => controller.SetHotkeys(controller.Settings.AttachHotkey, controller.Settings.ChatHotkey, value), OverlayMessage);
        void AddPosition(ResponsePopupPosition position)
        {
            var item = new W.ComboBoxItem { Tag = position };
            popupPositions.Add(position, item);
            PopupPosition.Items.Add(item);
        }
        AddPosition(ResponsePopupPosition.BottomLeft);
        AddPosition(ResponsePopupPosition.BottomCenter);
        AddPosition(ResponsePopupPosition.BottomRight);
        PopupPosition.SelectionChanged += (_, e) =>
        {
            if (rendering || e.AddedItems.Count == 0 || e.AddedItems[0] is not W.ComboBoxItem { Tag: ResponsePopupPosition position }) return;
            try { controller.SetResponsePopupPosition(position); Feedback(OverlayMessage, default); }
            catch (Exception ex) when (IsPreferenceError(ex)) { Feedback(OverlayMessage, UiMessage.WithDetail("SavePreferenceError", ex)); }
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
            try { controller.Conversation?.Archive.OpenFolder(); Feedback(ArchiveResult, default); }
            catch (Exception ex) when (IsPreferenceError(ex) || ex is System.ComponentModel.Win32Exception)
            { Feedback(ArchiveResult, UiMessage.WithDetail("ArchiveFolderError", ex)); }
        };
        RefreshSize.Click += async (_, _) => await MeasureArchiveAsync();
        ClearHistory.Click += (_, _) => { ClearConfirmation.Visibility = Visibility.Visible; CancelClear.Focus(); };
        CancelClear.Click += (_, _) => { ClearConfirmation.Visibility = Visibility.Collapsed; ClearHistory.Focus(); };
        ConfirmClear.Click += async (_, _) =>
        {
            ClearConfirmation.Visibility = Visibility.Collapsed;
            await RunArchiveActionAsync(() => controller.Conversation!.ClearSavedHistoryAsync(), ArchiveResult, UiMessage.Resource("Cleared"));
            if (!released) ClearHistory.Focus();
        };
        RetryHistory.Click += async (_, _) => await RunArchiveActionAsync(async () =>
        {
            await controller.ApplySavedHistoryLimitsAsync();
            memoryApplyError = null;
            ShowEditorFeedback(MemoryResult);
        }, ArchiveResult, UiMessage.Resource("HistorySaved"));

        Localize();
        UiLanguage.Current.Changed += Localize;
        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Render();
    }

    readonly Dictionary<W.TextBlock, UiMessage> visibleFeedback = new();
    void Feedback(W.TextBlock field, UiMessage message)
    {
        if (message.ToString().Length == 0) visibleFeedback.Remove(field);
        else visibleFeedback[field] = message;
        field.Text = message.ToString();
    }

    void Localize()
    {
        foreach (var (field, message) in visibleFeedback) field.Text = message.ToString();
        foreach (var field in editErrors.Keys.Select(key => editors[key].Feedback).Distinct()) ShowEditorFeedback(field);
        if (memoryApplyError.HasValue) ShowEditorFeedback(MemoryResult);
        TimeoutHint.Text = UiLanguage.Format("TimeoutHint", HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds);
        DimmingHint.Text = UiLanguage.Format("DimmingHint", RegionSelection.MinDimmingPercent, RegionSelection.MaxDimmingPercent);
        DurationHint.Text = UiLanguage.Format("DurationHint", ResponseNotification.MinSeconds, ResponseNotification.MaxSeconds);
        TextBudgetHint.Text = UiLanguage.Format("TextBudgetHint", HistoryLimits.MinTextMiB, HistoryLimits.MaxTextMiB);
        ImageBudgetHint.Text = UiLanguage.Format("ImageBudgetHint", HistoryLimits.MinImageMiB, HistoryLimits.MaxImageMiB);
        DepthHint.Text = UiLanguage.Format("DepthHint", HistoryLimits.MinHistoryTurns, HistoryLimits.MaxHistoryTurns);
        PreloadHint.Text = UiLanguage.Format("PreloadHint", HistoryLimits.MinHistoryTurns, HistoryLimits.MaxHistoryTurns);
        foreach (var (position, item) in popupPositions) item.Content = UiLanguage.Get(position.ToString());
        if (archiveBytes is { } size) ShowArchiveSize(size);
    }

    long? archiveBytes;
    void ShowArchiveSize(long size)
    {
        archiveBytes = size;
        visibleFeedback.Remove(ArchiveSize);
        ArchiveSize.Text = UiLanguage.Format("ArchiveSize", size / (double)HistoryLimits.BytesPerMiB, size);
    }

    void OpenDataFolderExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        try { WindowsFolder.Open((string)e.Parameter); Feedback(DataFolderMessage, default); }
        catch (Exception ex) when (IsPreferenceError(ex) || ex is System.ComponentModel.Win32Exception)
        { Feedback(DataFolderMessage, UiMessage.WithDetail("FolderError", ex)); }
        e.Handled = true;
    }

    internal void Release()
    {
        CancelShortcut();
        released = true;
        UiLanguage.Current.Changed -= Localize;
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
            try { save(box.IsChecked == true); Feedback(feedback, default); }
            catch (Exception ex) when (IsPreferenceError(ex)) { Feedback(feedback, UiMessage.WithDetail("SavePreferenceError", ex)); }
            Render();
        }
        box.Checked += Change;
        box.Unchecked += Change;
    }

    async Task RunArchiveActionAsync(Func<Task> action, W.TextBlock feedback, UiMessage success = default)
    {
        if (archiveActionPending) return;
        archiveActionPending = true;
        try
        {
            var pending = action();
            Render();
            await pending;
            Feedback(feedback, success);
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { Feedback(feedback, UiMessage.From(ex)); }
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
                measuredRevision = conversation.SessionHistory.ArchiveRevision;
                var size = await conversation.SessionHistory.SavedHistorySizeAsync();
                if (!released) ShowArchiveSize(size);
            } while (measureAgain && !released && MemoryTab.IsSelected);
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { if (!released) { archiveBytes = null; Feedback(ArchiveSize, UiMessage.WithDetail("ArchiveSizeError", ex)); } }
        finally { measuring = false; }
    }

    void Render()
    {
        if (released) return;
        Tabs.IsEnabled = controller.SettingsLoaded;
        if (!controller.SettingsLoaded) return;
        rendering = true;
        var settings = controller.Settings;
        LanguagePicker.SelectedValue = UiLanguage.Supported(settings.UiLanguage) ?? "en";
        RenderShortcuts(settings);
        foreach (var (field, editor) in editors)
            if (!edited.Contains(field)) ShowSavedField(field, editor);
        EscapeGame.IsChecked = settings.SendEscapeToGame;
        OverlayEnabled.IsChecked = settings.OverlayEnabled;
        Experimental.IsChecked = settings.ExperimentalTextRender;
        Experimental.IsEnabled = controller.CanChangeTextRender;
        MinimizeReady.IsChecked = settings.MinimizeToTrayWhenReady;
        CompressImages.IsChecked = settings.CompressImagesBeforeSending;
        UseWindowsGraphicsCapture.IsChecked = settings.UseWindowsGraphicsCapture;
        Hdr.IsChecked = settings.HdrCorrectionEnabled;
        AutoScroll.IsChecked = settings.ChatAutoScrollEnabled;
        AnimatePopup.IsChecked = settings.AnimateResponsePopup;
        CtrlEnterToSend.IsChecked = settings.UseCtrlEnterToSend;
        TranslucentMessages.IsChecked = settings.TranslucentMessageBackgrounds;
        PopupPosition.SelectedItem = popupPositions[settings.ResponsePopupPosition];
        HidePrefix.IsChecked = settings.HideGamePrefix;
        GameStatus.Text = controller.Games?.Status ?? UiLanguage.Get("NoTarget");
        Timing.IsChecked = settings.DebugStartupTimingEnabled;
        ChatGptHandshakeDiagnostics.IsChecked = settings.DebugChatGptHandshakeEnabled;
        ChatGptDomDiagnostics.IsChecked = settings.DebugChatGptDomEnabled;
        TimingStatus.Text = Timing.IsChecked == true ? UiLanguage.Get("TimingEnabled") : UiLanguage.Get("TimingDisabled");
        SaveHistory.IsChecked = settings.SaveHistoryEnabled;
        var conversation = controller.Conversation;
        bool archiveAvailable = conversation != null && !conversation.SessionHistory.HistoryBusy && !archiveActionPending;
        SaveHistory.IsEnabled = ClearHistory.IsEnabled = ConfirmClear.IsEnabled = RetryHistory.IsEnabled = archiveAvailable;
        OpenFolder.IsEnabled = RefreshSize.IsEnabled = conversation != null;
        ArchiveNotice.Text = conversation?.SessionHistory.ArchiveNotice ?? "";
        RetryHistory.Visibility = conversation?.SessionHistory.ArchiveNotice == null ? Visibility.Collapsed : Visibility.Visible;
        rendering = false;
        if (MemoryTab.IsSelected && archiveAvailable && measuredRevision != conversation!.SessionHistory.ArchiveRevision)
            _ = MeasureArchiveAsync();
    }
}
