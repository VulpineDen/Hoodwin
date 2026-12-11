using System.Windows.Interop;

internal sealed class OverlayController : IDisposable
{
    const int MonitorIntervalMs = 250;
    const int StatusNoticeSeconds = 7;
    const int AttachmentNoticeSeconds = 2;

    readonly SetupController controller;
    readonly IGameProcesses processes;
    readonly Action<string> report;
    readonly Func<AttachedWindow, IGameProcesses, ScreenshotSource> capture;
    readonly string diagnosticsPath;
    readonly OverlayHotkeys hotkeys = new();
    internal OverlayHotkeys Shortcuts => hotkeys;
    readonly ChatOverlay chat;
    readonly ChatPlacementController chatPlacement;
    readonly GameWindowEvents gameWindowEvents;
    readonly StatusToast toast = new();
    readonly ResponseToast response = new();
    readonly ResponseNotification notification = new();
    ScreenshotPreview preview;
    readonly GameInputShield inputShield = new();
    ScreenshotDraft? screenshot;
    sealed record HistoryView(ChatTurn Turn, ResponseImage Image, AttachedWindow Target, string Context, string? InteractionChat);
    HistoryView? viewing;
    CaptureOperation? activeCapture;
    sealed record SuspendedPanel(System.Windows.Window Window, AttachedWindow Target, string? Chat);
    SuspendedPanel? suspended;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer timer = new() { Interval = MonitorIntervalMs };
    AttachedWindow? target;
    (bool enabled, HotkeySpec attach, HotkeySpec chat, HotkeySpec screenshot, HotkeySpec region)? configured;
    UiMessage? lastStatus;
    DateTime toastUntil;
    bool attaching, disposed;
    bool correcting;
    System.Windows.Size responseFit;

    public OverlayController(SetupController controller, IGameProcesses processes, Action<string> report,
        Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture = null, string? diagnosticsPath = null)
    {
        this.controller = controller; this.processes = processes; this.report = report;
        this.capture = capture ?? ((window, source) => ScreenshotCapture.CaptureSource(window, source, null));
        this.diagnosticsPath = diagnosticsPath ?? Path.Combine(controller.DiagnosticsDirectory, CaptureDiagnostics.FileName);
        chat = new(controller) { ShowActivated = false }; chat.CloseRequested += CloseChat;
        chat.Closing += PanelClosing;
        gameWindowEvents = new(chat.Dispatcher, RefreshOverlayPlacement);
        chat.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        inputShield.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        toast.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        response.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        chat.RestoreTextPresentationAllowed = () => {
            if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true ||
                controller.Games?.Current?.ProcessKey != target.Process.Key || activeCapture != null || screenshot != null) return false;
            if (OverlayClient().HasValue) return true;
            if (suspended?.Window != preview) suspended = new(chat, target, controller.InteractionChat);
            return false;
        };
        chat.BeforeNativeReveal = () => { PositionChat(); SyncWindowOrder(); };
        chat.MayFocusAfterPresentation = () => CanFocusPanel(chat.Handle);
        chat.ImageOpenRequested += OpenHistoryImage;
        chat.PreviewMouseDown += (_, e) => {
            if (viewing == null) return;
            // Dismiss only: the same click must not send, drag or reopen an image.
            e.Handled = true; ReturnFromViewer();
        };
        chatPlacement = new(chat, controller, ChatPlacementContext, SyncWindowOrder);
        preview = CreatePreview();
        inputShield.OutsideClicked += OutsidePanelClicked;
        hotkeys.Pressed += OnHotkey;
        controller.Changed += Render;
        controller.SessionResourcesReleased += ReleaseSessionResources;
        if (controller.Conversation != null) controller.Conversation.Changed += TrackVisibility;
        timer.Tick += (_, _) => TrackTarget(); timer.Start();
    }
    ScreenshotPreview CreatePreview()
    {
        var window = new ScreenshotPreview { ShowActivated = false, BeforeNativeReveal = SyncWindowOrder };
        window.Closing += PanelClosing;
        window.MayFocusAfterPresentation = () => CanFocusPanel(window.Handle);
        window.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        window.AttachRequested += AttachScreenshot;
        window.CancelRequested += DismissPreview;
        window.CorrectionRequested += enabled => {
            try { controller.SetHdrCorrection(enabled); }
            catch (Exception ex) { Notify(UiMessage.From(ex)); TrackVisibility(); }
        };
        return window;
    }
    void RenewPreview()
    {
        if (suspended?.Window == preview) suspended = null;
        preview.Closing -= PanelClosing;
        preview.Close();
        preview = CreatePreview();
    }
    void PanelClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (disposed || sender is not System.Windows.Window panel) return;
        e.Cancel = true;
        // WPF disallows Hide or a second Close while a Closing event is being raised.
        panel.Dispatcher.BeginInvoke(new Action(() => {
            if (disposed || !panel.IsVisible) return;
            if (panel == chat) CloseChat();
            else if (panel == preview) DismissPreview();
        }));
    }
    void DismissPreview()
    {
        if (viewing != null) ReturnFromViewer();
        else CancelScreenshot();
    }
    async void OnHotkey(int key, IntPtr foreground)
    {
        if (!controller.Settings.OverlayEnabled || disposed) return;
        if (activeCapture != null && key != OverlayHotkeys.AttachId) return;
        try
        {
            switch (key)
            {
                case OverlayHotkeys.AttachId:
                    await AttachAsync(foreground);
                    break;
                case OverlayHotkeys.ChatId:
                    await ToggleChatAsync(foreground);
                    break;
                case OverlayHotkeys.ScreenshotId:
                case OverlayHotkeys.RegionId:
                    await OpenCaptureAsync(foreground, key == OverlayHotkeys.RegionId);
                    break;
            }
        }
        catch (Exception ex)
        {
            Notify("Hoodwin: " + ex.Message);
        }
    }

    async Task AttachAsync(IntPtr foreground)
    {
        if (target is { } current && (GameOrPanelForeground(foreground) ||
            foreground != IntPtr.Zero && foreground == activeCapture?.Selector?.Handle) &&
            controller.Games?.Current?.ProcessKey == current.Process.Key && current.Valid(processes))
        {
            Notify(UiMessage.Resource("AlreadyAttached"), AttachmentNoticeSeconds);
            return;
        }
        if (attaching) return;
        bool replacingWindow = target != null && target.Handle != foreground;
        if (!controller.CanAttach && !(replacingWindow && controller.CanSwitchWhileReceiving))
        {
            Notify(UiMessage.Resource("OverlayBusy"));
            return;
        }
        var selected = AttachedWindow.Capture(foreground, processes);
        attaching = true;
        try
        {
            void ConfirmAttachment()
            {
                if (disposed) return;
                target = selected;
                lastStatus = null;
                if (controller.Settings.OverlayEnabled)
                    Notify(UiMessage.Resource("AttachedGame", selected.Process.Executable), AttachmentNoticeSeconds);
            }
            if (!await controller.AttachAsync(selected.Process, ConfirmAttachment,
                () => !disposed && selected.Valid(processes), replacingWindow))
                Notify(controller.Message.Length > 0 ? controller.CurrentMessage : UiMessage.Resource("FocusAttach"));
            Render();
        }
        finally
        {
            attaching = false;
        }
    }

    async Task ToggleChatAsync(IntPtr foreground)
    {
        if (chat.IsVisible) {
            if (GameOrPanelForeground(foreground)) CloseChat();
            return;
        }
        if (target == null || !target.Valid(processes))
        {
            report(UiLanguage.Format("FocusHotkey", controller.Settings.AttachHotkey));
            return;
        }
        if (controller.SessionLifecycleEnabled && controller.Games?.Current?.ProcessKey != target.Process.Key)
        {
            report(UiLanguage.Get("ReadyOpenChat"));
            return;
        }
        if (foreground != target.Handle && (!preview.IsVisible || foreground != preview.Handle)) return;
        if (screenshot != null) { ReleaseScreenshot(); foreground = Native.GetForegroundWindow(); }
        if (foreground != target.Handle || Native.IsIconic(target.Handle)) return;
        if (controller.Settings.SendEscapeToGame)
        {
            const int ModifierReleasePolls = 40;
            const int ModifierReleasePollMs = 25;
            var selected = target;
            for (int i = 0; i < ModifierReleasePolls && Native.HotkeyModifiersDown(); i++) await Task.Delay(ModifierReleasePollMs);
            if (disposed || !controller.Settings.OverlayEnabled || !ReferenceEquals(target, selected) || !selected.Valid(processes) ||
                Native.GetForegroundWindow() != selected.Handle) return;
            if (Native.HotkeyModifiersDown() || !Native.SendEscape(selected.Handle))
            {
                Notify(UiMessage.Resource("EscFailed"));
                return;
            }
        }
        OpenChat();
    }

    void OpenChat()
    {
        suspended = null;
        response.Hide();
        PositionChat();
        chat.Show();
        Native.SetForegroundWindow(chat.Handle);
        chat.FocusComposer();
        TrackVisibility();
    }

    async Task OpenCaptureAsync(IntPtr foreground, bool region)
    {
        if (preview.IsVisible && viewing == null) {
            if (foreground == preview.Handle || foreground == target?.Handle) preview.FocusActions();
            return;
        }
        var selected = target;
        if (selected?.Valid(processes) != true || Native.IsIconic(selected.Handle)) { report(UiLanguage.Get("FocusRestored")); return; }
        bool fromPanel = chat.IsVisible && foreground == chat.Handle ||
            viewing != null && preview.IsVisible && foreground == preview.Handle;
        if (foreground == IntPtr.Zero || foreground != selected.Handle && !fromPanel) return;
        if ((attaching && !controller.GameReady) || controller.Games?.Current?.ProcessKey != selected.Process.Key) { Notify(UiMessage.Resource("AttachBeforeCapture")); return; }
        if (PreviewFrame() == null) return;
        if (screenshot == null)
        {
            await CaptureDraftAsync(selected, region, foreground);
            if (screenshot == null) return;
        }
        if (disposed || !controller.Settings.OverlayEnabled || !ReferenceEquals(target, selected) || Native.GetForegroundWindow() != selected.Handle ||
            PreviewFrame() is not { } frame) return;
        suspended = null;
        chat.Hide();
        response.Hide();
        preview.ShowAt(frame);
        Native.SetForegroundWindow(preview.Handle);
        TrackVisibility();
        preview.FocusActions();
        await RefreshCorrectionAsync();
    }

    async Task CaptureDraftAsync(AttachedWindow selected, bool region, IntPtr foreground)
    {
        if (activeCapture != null || controller.InteractionChat is not { } selectedChat) return;
        bool SameScope() => !disposed && controller.Settings.OverlayEnabled && ReferenceEquals(target, selected) &&
            selectedChat == controller.InteractionChat && controller.Games?.Current?.ProcessKey == selected.Process.Key;
        var operation = new CaptureOperation(selected, processes, SameScope, controller.DraftImageBudget,
            controller.Settings.CompressImagesBeforeSending);
        var diagnostic = new CaptureDiagnostics(diagnosticsPath, selected, () => [
            new("chat", chat.Handle, chat.IsVisible), new("preview", preview.Handle, preview.IsVisible),
            new("status", toast.Handle, toast.IsVisible), new("response", response.Handle, response.IsVisible),
            new("input-shield", inputShield.Handle, inputShield.IsVisible)
        ]);
        activeCapture = operation;
        try
        {
            diagnostic.Record("before-hide");
            // Request the game while the initiating panel still owns foreground.
            // Hiding it first lets Windows choose the next window in Z order.
            var currentForeground = Native.GetForegroundWindow();
            if (currentForeground != selected.Handle) {
                if (currentForeground != foreground) return;
                Native.SetForegroundWindow(selected.Handle);
            }
            suspended = null;
            CloseHistoryImage(returnToChat: false);
            chat.Hide();
            toast.Hide();
            response.Hide();
            inputShield.Hide();
            const int CaptureHideSettleMs = 100;
            await Task.Delay(CaptureHideSettleMs);
            if (foreground != selected.Handle) {
                // Windows can finish activation on the game's input thread after
                // SetForegroundWindow returns. Never reassert focus after a switch.
                const int ActivationPollMs = 20, ActivationWaitMs = 500;
                var waiting = System.Diagnostics.Stopwatch.StartNew();
                while (!operation.Canceled && SameScope() && waiting.ElapsedMilliseconds < ActivationWaitMs) {
                    var current = Native.GetForegroundWindow();
                    if (current == selected.Handle || (current != IntPtr.Zero && current != foreground)) break;
                    await Task.Delay(ActivationPollMs);
                }
            }
            if (operation.Canceled || !SameScope() || Native.GetForegroundWindow() != selected.Handle)
            {
                diagnostic.Record("capture-aborted");
                return;
            }
            diagnostic.Record("after-hide");
            var draft = await operation.CaptureAsync(capture, selectedChat, region, controller.Settings.HdrCorrectionEnabled,
                controller.Settings.RegionDimmingPercent, diagnostic);
            if (draft == null || operation.Canceled || !SameScope()) return;
            screenshot = draft;
            preview.SetDraft(draft);
        }
        catch (Exception ex)
        {
            if (operation.Canceled || !SameScope()) return;
            diagnostic.Record("capture-failed");
            var detail = diagnostic.LastWriteSucceeded ? UiMessage.Resource("DiagnosticFile", "screenshot-diagnostics.jsonl") : UiMessage.Resource("CantWriteLog");
            throw UiMessage.Resource("MessageDetail", UiMessage.From(ex), detail).AsException(text => new InvalidOperationException(text, ex));
        }
        finally
        {
            if (ReferenceEquals(activeCapture, operation)) activeCapture = null;
        }
    }

    async Task RefreshCorrectionAsync()
    {
        if (correcting || disposed) return;
        var draft = screenshot;
        if (draft?.Source == null || draft.HdrCorrection == controller.Settings.HdrCorrectionEnabled) return;
        var attachment = target;
        correcting = true;
        try {
            while (!disposed && screenshot == draft && draft.HdrCorrection != controller.Settings.HdrCorrectionEnabled) {
                bool enabled = controller.Settings.HdrCorrectionEnabled;
                var source = draft.Source;
                TrackVisibility();
                var budget = controller.DraftImageBudget;
                bool compress = controller.Settings.CompressImagesBeforeSending;
                var image = source.IsHdr ? await Task.Run(() => source.Render(enabled, maxBytes: budget, compress: compress)) : draft.Image;
                if (disposed || screenshot != draft) return;
                draft.ReplaceImage(image, enabled); preview.SetDraft(draft);
            }
        } catch (Exception ex) {
            // The existing encoded draft remains valid; a failed conversion is never sent silently.
            if (!disposed && screenshot == draft) {
                try { controller.SetHdrCorrection(draft.HdrCorrection); } catch { }
                Notify(UiMessage.WithDetail("HdrFailed", ex));
            }
        } finally {
            if (ReferenceEquals(target, attachment)) {
                correcting = false;
                if (!disposed) {
                    TrackVisibility();
                    if (screenshot != draft) _ = RefreshCorrectionAsync();
                }
            }
        }
    }
    void AttachScreenshot(bool fromEnter)
    {
        var draft = screenshot;
        if (draft == null || !CanAttach(draft) || !preview.IsVisible || Native.GetForegroundWindow() != preview.Handle) return;
        try {
            if (!chat.AttachScreenshot(draft.Image, draft.Chat, controller.Games!.Current!.ContextKey, fromEnter)) return;
            // Ownership moves to the ordinary composer; no send or waiting slot is created.
            ReleaseScreenshot();
            OpenChat();
        } catch (Exception ex) { Notify(UiMessage.WithDetail("AttachScreenshotError", ex)); }
    }
    bool InCaptureScope(ScreenshotDraft draft) => draft.Matches(controller.InteractionChat, target) &&
        controller.Games?.Current?.ProcessKey == draft.Target.Process.Key;

    bool CanAttach(ScreenshotDraft draft) => viewing == null && !disposed && controller.Settings.OverlayEnabled &&
        (!attaching || controller.GameReady) && !correcting && draft.HdrCorrection == controller.Settings.HdrCorrectionEnabled &&
        InCaptureScope(draft) && draft.Target.Valid(processes) && !Native.IsIconic(draft.Target.Handle) && Native.HasClientArea(draft.Target.Handle);

    void CancelScreenshot() => ReleaseScreenshot();
    async void OpenHistoryImage(ChatTurn turn, ResponseImage image)
    {
        var foreground = Native.GetForegroundWindow();
        if (disposed || activeCapture != null || !controller.Settings.OverlayEnabled || !chat.IsVisible ||
            target == null || Native.IsIconic(target.Handle) || (foreground != chat.Handle && foreground != target.Handle) ||
            controller.Games?.Current is not { } game || game.ProcessKey != target.Process.Key ||
            controller.Conversation is not { } conversation) return;
        // A new chat retains its original local draft scope after the website assigns the remote history ID.
        var selectedView = new HistoryView(turn, image, target, game.ContextKey, controller.InteractionChat);
        if (!OwnsHistoryView(selectedView)) return;
        // Capture and viewing never retain independent drafts behind the shared window.
        ReleaseScreenshot();
        // Terminal viewing closes its HWND. Never reuse a previous image's layered surface.
        if (preview.Handle != IntPtr.Zero) RenewPreview();
        viewing = selectedView;
        var window = preview;
        chat.SetImageViewing(true);
        try {
            window.SetHistoryImage(image, conversation.Buffer.Images);
            bool ready = await window.WaitForHistoryImageAsync();
            if (disposed || !ReferenceEquals(viewing, selectedView)) return;
            if (!ready || !controller.Settings.OverlayEnabled || !OwnsHistoryView(selectedView) ||
                (!chat.IsVisible && suspended?.Window != chat)) {
                CloseHistoryImage(returnToChat: false);
                if (!ready) Notify(UiMessage.Resource("NotAvailableYet"));
                else TrackVisibility();
                return;
            }
            if (PreviewFrame() is not { } frame) {
                suspended = new(preview, selectedView.Target, selectedView.InteractionChat);
                return;
            }
            suspended = null; response.Hide();
            preview.ShowAt(frame);
            if (GameOrPanelForeground(Native.GetForegroundWindow())) {
                Native.SetForegroundWindow(preview.Handle);
                preview.FocusActions();
            }
            TrackVisibility();
        } catch (Exception ex) {
            if (disposed || !ReferenceEquals(viewing, selectedView)) return;
            CloseHistoryImage(returnToChat: true); Notify(UiMessage.WithDetail("OpenImageError", ex));
        }
    }
    bool OwnsHistoryView(HistoryView view) =>
        ReferenceEquals(target, view.Target) && view.InteractionChat == controller.InteractionChat &&
        view.Context == controller.Games?.Current?.ContextKey && view.Target.Valid(processes) &&
        controller.Conversation is { } conversation && conversation.History.Contains(view.Turn) &&
        (view.Turn.SentImage == view.Image || view.Turn.ResponseImages.Contains(view.Image)) &&
        conversation.Buffer.Images.Contains(view.Image);

    void ReturnFromViewer()
    {
        CloseHistoryImage(returnToChat: true);
        TrackVisibility();
    }

    void CloseHistoryImage(bool returnToChat)
    {
        if (viewing == null) return;
        viewing = null;
        chat.SetImageViewing(false);
        preview.SetDraft(null);
        if (suspended?.Window == preview) suspended = null;
        bool hadFocus = preview.IsVisible && Native.GetForegroundWindow() == preview.Handle;
        preview.Hide(); inputShield.Hide();
        if (!disposed) RenewPreview();
        if (returnToChat && chat.IsVisible && (hadFocus || GameOrPanelForeground(Native.GetForegroundWindow()))) {
            Native.SetForegroundWindow(chat.Handle); chat.Activate();
        } else if (hadFocus && target?.Valid(processes) == true && !Native.IsIconic(target.Handle)) Native.SetForegroundWindow(target.Handle);
    }
    void ReleaseScreenshot()
    {
        activeCapture?.Cancel();
        screenshot?.Release(); screenshot = null;
        if (viewing == null) { preview.SetDraft(null); HidePreview(); }
    }
    void HidePanel(System.Windows.Window panel)
    {
        if (suspended?.Window == panel) suspended = null;
        inputShield.Hide();
        bool hadFocus = panel.IsVisible && Native.GetForegroundWindow() == new WindowInteropHelper(panel).Handle;
        panel.Hide();
        if (hadFocus && target?.Valid(processes) == true && Native.IsWindowVisible(target.Handle) &&
            Native.HasClientArea(target.Handle) && !Native.IsIconic(target.Handle)) Native.SetForegroundWindow(target.Handle);
    }
    void HidePreview()
    {
        HidePanel(preview);
        TrackVisibility();
    }
    public void CloseChat()
    {
        CloseHistoryImage(returnToChat: false);
        HidePanel(chat);
        TrackVisibility();
    }
    void Notify(UiMessage text, int seconds = StatusNoticeSeconds)
    {
        if (disposed) return;
        toast.SetText(text); toastUntil = DateTime.UtcNow.AddSeconds(seconds);
        if (target == null) report(text.ToString());
        TrackVisibility();
    }
    void Render()
    {
        if (disposed || controller.State == ConnectionState.Starting) return;
        _ = RefreshCorrectionAsync();
        var settings = controller.Settings;
        var desired = (settings.OverlayEnabled, settings.AttachHotkey, settings.ChatHotkey, settings.ScreenshotHotkey, settings.RegionHotkey);
        if (configured != desired) {
            configured = desired;
            var error = hotkeys.Configure(desired.OverlayEnabled, desired.AttachHotkey, desired.ChatHotkey, desired.ScreenshotHotkey, desired.RegionHotkey);
            if (error != null) report(error + ". " + UiLanguage.Get("HotkeysDisabled"));
        }
        if (!settings.OverlayEnabled) { activeCapture?.Cancel(); CloseChat(); HidePreview(); toast.Hide(); response.Hide(); return; }
        TrackVisibility();
        if (target == null || controller.Games?.Current?.ProcessKey != target.Process.Key) return;
        UiMessage? connectionError = controller.ConnectionNeedsAttention ? controller.CurrentMessage : (UiMessage?)null;
        if (Nullable.Equals(connectionError, lastStatus)) return;
        lastStatus = connectionError;
        if (connectionError is { } problem && problem.ToString().Length > 0) Notify(UiMessage.Resource("NeedAttentionDetail", problem));
    }
    void TrackTarget()
    {
        if (target != null && !target.Valid(processes)) {
            var lostTarget = target.Process;
            target = null;
            activeCapture?.Cancel();
            suspended = null;
            CloseChat(); HidePreview(); toast.Hide(); response.Hide();
            lastStatus = null;
            _ = controller.CheckLostWindowAsync(lostTarget);
        }
        RefreshOverlayPlacement();
    }
    void ReleaseSessionResources()
    {
        var previous = target;
        var foreground = Native.GetForegroundWindow();
        bool returnFocus = previous != null && foreground != previous.Handle && GameOrPanelForeground(foreground);
        target = null;
        suspended = null;
        lastStatus = null;
        toastUntil = default;
        activeCapture?.Cancel();
        activeCapture = null;
        correcting = false;
        CloseChat(); ReleaseScreenshot(); toast.Hide(); response.Hide(); inputShield.Hide();
        chat.ReleaseSessionDraft();
        if (returnFocus && previous!.Valid(processes) && Native.IsWindowVisible(previous.Handle) &&
            Native.HasClientArea(previous.Handle) && !Native.IsIconic(previous.Handle))
            Native.SetForegroundWindow(previous.Handle);
    }
    void TrackVisibility() => UpdateOverlayWindows(placementOnly: false);
    void RefreshOverlayPlacement() => UpdateOverlayWindows(placementOnly: true);

    void UpdateOverlayWindows(bool placementOnly)
    {
        if (disposed) return;
        gameWindowEvents.Watch(controller.Settings.OverlayEnabled ? target : null);
        if (viewing is { } view && !OwnsHistoryView(view)) {
            CloseHistoryImage(returnToChat: false);
        }
        activeCapture?.CheckSelection();
        if (activeCapture != null) {
            chat.Hide(); preview.Hide(); toast.Hide(); response.Hide(); inputShield.Hide();
            return;
        }
        var client = OverlayClient();
        if (suspended != null && (!controller.Settings.OverlayEnabled || !ReferenceEquals(suspended.Target, target) ||
            suspended.Chat != controller.InteractionChat || target?.Valid(processes) != true)) suspended = null;
        if (client is { } bounds) {
            var previewFrame = preview.IsVisible || suspended?.Window == preview ? ScreenshotPreview.Frame(bounds) : null;
            if (suspended?.Window is { } returning) {
                suspended = null;
                if (returning == chat || viewing != null) { PositionChat(); chat.Show(); }
                if (returning == preview && previewFrame is { } restoreFrame) preview.ShowAt(restoreFrame);
            }
            if (chat.IsVisible) PositionChat();
            if (preview.IsVisible && previewFrame is { } frame) preview.Place(frame);
            if ((chat.IsVisible || preview.IsVisible) && GameOrPanelForeground(Native.GetForegroundWindow()))
                inputShield.Place(bounds);
            else inputShield.Hide();
        } else {
            if ((chat.IsVisible || preview.IsVisible) && controller.Settings.OverlayEnabled && target?.Valid(processes) == true)
                suspended = new(preview.IsVisible ? preview : chat, target, controller.InteractionChat);
            chat.Hide(); preview.Hide(); inputShield.Hide();
        }
        preview.Present(client.HasValue && screenshot != null && CanAttach(screenshot),
            screenshot != null && !InCaptureScope(screenshot) ? UiLanguage.Get("ShotOtherChat") : "");
        preview.SetCorrection(controller.Settings.HdrCorrectionEnabled, correcting);
        RefreshPassiveOverlays(client, placementOnly);
        SyncWindowOrder();
    }
    bool GameOrPanelForeground(IntPtr foreground) => foreground != IntPtr.Zero &&
        (foreground == target?.Handle || chat.IsVisible && foreground == chat.Handle || preview.IsVisible && foreground == preview.Handle);
    bool CanFocusPanel(IntPtr panel)
    {
        var foreground = Native.GetForegroundWindow();
        return foreground != IntPtr.Zero && (foreground == panel || foreground == target?.Handle);
    }
    void SyncWindowOrder()
    {
        if (disposed || target == null || (!chat.IsVisible && !preview.IsVisible && !response.IsVisible && !toast.IsVisible && !inputShield.IsVisible)) return;
        OverlayWindowOrder.Sync(target.Handle, toast.IsVisible ? toast.Handle : IntPtr.Zero,
            preview.IsVisible ? preview.Handle : IntPtr.Zero, chat.IsVisible ? chat.Handle : IntPtr.Zero,
            response.IsVisible ? response.Handle : IntPtr.Zero, inputShield.IsVisible ? inputShield.Handle : IntPtr.Zero);
    }
    void OutsidePanelClicked()
    {
        if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true) return;
        var foreground = Native.GetForegroundWindow();
        if (foreground != target.Handle && foreground != chat.Handle && foreground != preview.Handle) return;
        CloseChat(); ReleaseScreenshot();
    }
    void RefreshPassivePlacement()
    {
        RefreshPassiveOverlays(activeCapture == null ? OverlayClient() : null, placementOnly: true);
        SyncWindowOrder();
    }

    void RefreshPassiveOverlays(Rectangle? area, bool placementOnly)
    {
        if (disposed) return;
        var turn = notification.Update((IReadOnlyList<ChatTurn>?)controller.Conversation?.History ?? [], controller.HistoryChat,
            target == null ? null : target.Process.Key + ":" + target.Handle,
            chat.IsVisible, area.HasValue && !preview.IsVisible, controller.Settings.ResponseNotificationSeconds, clock.Elapsed, controller.InteractionChat);
        if (turn == null || area is not { } responseArea) response.Hide();
        else {
            var available = response.FitIn(responseArea, controller.Settings.ResponsePopupPosition);
            response.Animate = controller.Settings.AnimateResponsePopup;
            if (!placementOnly || available != responseFit || !response.IsVisible) {
                responseFit = available;
                response.Present(turn, controller.Busy && controller.State is ConnectionState.Ready or ConnectionState.CheckingExchange,
                    controller.Settings.ChatHotkey.ToString(), available.Width, available.Height, controller.AgentName,
                    controller.Conversation?.Buffer, controller.Settings.ExperimentalTextRender);
            }
            response.ApplyPlacement();
            response.ShowPlaced(RefreshPassivePlacement);
        }
        if (area is { } statusArea && DateTime.UtcNow < toastUntil) {
            toast.FitContent(toast.FitIn(statusArea));
            toast.ApplyPlacement();
            toast.ShowPlaced(RefreshPassivePlacement);
        } else toast.Hide();
    }

    Rectangle? OverlayClient()
    {
        if (!controller.Settings.OverlayEnabled || target is not { } game) return null;
        if (Native.ProcessId(game.Handle) != game.Process.Pid || !Native.IsWindowVisible(game.Handle) ||
            Native.IsIconic(game.Handle) || Native.IsCloaked(game.Handle)) return null;
        return Native.ClientBounds(game.Handle);
    }
    (Rectangle Area, double Scale)? ChatPlacementContext()
    {
        if (target == null || OverlayClient() is not { } client) return null;
        return (client, Math.Max(Native.DipsPerInch, Native.GetDpiForWindow(target.Handle)) / (double)Native.DipsPerInch);
    }
    Rectangle? PreviewFrame()
    {
        return OverlayClient() is { } client ? ScreenshotPreview.Frame(client) : null;
    }

    void PositionChat() => chatPlacement.Place();
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; controller.Changed -= Render; controller.SessionResourcesReleased -= ReleaseSessionResources; timer.Stop(); timer.Dispose(); hotkeys.Dispose();
        gameWindowEvents.Dispose();
        if (controller.Conversation != null) controller.Conversation.Changed -= TrackVisibility;
        activeCapture?.Cancel(); screenshot?.Release(); screenshot = null; preview.SetDraft(null);
        CloseChat(); chat.Close(); toast.Close(); response.Close(); preview.Close(); inputShield.Close();
    }
}
