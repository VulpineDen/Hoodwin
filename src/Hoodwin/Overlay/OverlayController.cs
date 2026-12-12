using System.Windows.Interop;

internal sealed partial class OverlayController : IDisposable
{
    const int MonitorIntervalMs = 250;
    const int StatusNoticeSeconds = 7;
    const int AttachmentNoticeSeconds = 2;

    readonly SetupController controller;
    readonly IGameProcesses processes;
    readonly Action<string> report;
    readonly OverlayHotkeys hotkeys = new();
    internal OverlayHotkeys Shortcuts => hotkeys;
    readonly ChatOverlay chat;
    readonly ChatPlacementController chatPlacement;
    readonly GameWindowEvents gameWindowEvents;
    readonly PreviewEscape previewEscape;
    readonly StatusToast toast = new();
    readonly ResponseToast response = new();
    readonly ResponseNotification notification = new();
    readonly OverlayImageSession images;
    ScreenshotPreview Preview => images.Preview;
    readonly GameInputShield inputShield = new();
    sealed record SuspendedPanel(System.Windows.Window Window, AttachedWindow Target, string? Chat);
    SuspendedPanel? suspended;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer timer = new() { Interval = MonitorIntervalMs };
    AttachedWindow? target;
    (bool enabled, HotkeySpec attach, HotkeySpec chat, HotkeySpec screenshot, HotkeySpec region)? configured;
    UiMessage? lastStatus;
    DateTime toastUntil;
    bool attaching, disposed;
    System.Windows.Size responseFit;

    public OverlayController(SetupController controller, IGameProcesses processes, Action<string> report,
        Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture = null, string? diagnosticsPath = null)
    {
        this.controller = controller; this.processes = processes; this.report = report;
        chat = new(controller) { ShowActivated = false }; chat.CloseRequested += CloseChat;
        chat.Closing += PanelClosing;
        gameWindowEvents = new(chat.Dispatcher, RefreshOverlayPlacement);
        chat.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        inputShield.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        toast.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        response.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
        images = new OverlayImageSession(this, capture, diagnosticsPath);
        previewEscape = new(chat.Dispatcher, GetScreenshotDismissal);
        chat.RestoreTextPresentationAllowed = () => {
            if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true ||
                controller.Games?.Current?.ProcessKey != target.Process.Key || images.Capturing || images.HasDraft) return false;
            if (OverlayClient().HasValue) return true;
            if (suspended?.Window != Preview) suspended = new(chat, target, controller.InteractionChat);
            return false;
        };
        chat.BeforeNativeReveal = () => { PositionChat(); SyncWindowOrder(); };
        chat.MayFocusAfterPresentation = () => CanFocusPanel(chat.Handle);
        chat.ImageOpenRequested += OpenHistoryImage;
        chat.PreviewMouseDown += (_, e) => {
            if (!images.ViewingHistory) return;
            // Dismiss only: the same click must not send, drag or reopen an image.
            e.Handled = true; images.Dismiss();
        };
        chatPlacement = new(chat, controller, ChatPlacementContext, SyncWindowOrder);
        inputShield.OutsideClicked += OutsidePanelClicked;
        hotkeys.Pressed += OnHotkey;
        controller.Changed += Render;
        controller.SessionResourcesReleased += ReleaseSessionResources;
        if (controller.Conversation != null) controller.Conversation.Changed += TrackVisibility;
        timer.Tick += (_, _) => TrackTarget(); timer.Start();
    }
    void ConfigurePreviewWindow(ScreenshotPreview window)
    {
        window.BeforeNativeReveal = SyncWindowOrder;
        window.Closing += PanelClosing;
        window.MayFocusAfterPresentation = () => CanFocusPanel(window.Handle);
        window.DpiChanged += (_, _) => gameWindowEvents.QueueRefresh();
    }

    void ForgetPreviewWindow(ScreenshotPreview window)
    {
        if (suspended?.Window == window) suspended = null;
        window.Closing -= PanelClosing;
    }

    void PanelClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (disposed || sender is not System.Windows.Window panel) return;
        e.Cancel = true;
        // WPF disallows Hide or a second Close while a Closing event is being raised.
        panel.Dispatcher.BeginInvoke(new Action(() => {
            if (disposed || !panel.IsVisible) return;
            if (panel == chat) CloseChat();
            else if (panel == Preview) images.Dismiss();
        }));
    }
    async void OnHotkey(int key, IntPtr foreground)
    {
        if (!controller.Settings.OverlayEnabled || disposed) return;
        if (images.Capturing && key != OverlayHotkeys.AttachId) return;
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
            foreground != IntPtr.Zero && foreground == images.SelectionWindow) &&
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
        if (controller.Games?.Current?.ProcessKey != target.Process.Key)
        {
            report(UiLanguage.Get("ReadyOpenChat"));
            return;
        }
        if (foreground != target.Handle && (!Preview.IsVisible || foreground != Preview.Handle)) return;
        if (images.HasDraft) { images.CancelDraft(); foreground = Native.GetForegroundWindow(); }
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
        if (Preview.IsVisible && !images.ViewingHistory) {
            if (foreground == Preview.Handle || foreground == target?.Handle) Preview.FocusActions();
            return;
        }
        var selected = target;
        if (selected?.Valid(processes) != true || Native.IsIconic(selected.Handle)) { report(UiLanguage.Get("FocusRestored")); return; }
        bool fromPanel = chat.IsVisible && foreground == chat.Handle ||
            images.ViewingHistory && Preview.IsVisible && foreground == Preview.Handle;
        if (foreground == IntPtr.Zero || foreground != selected.Handle && !fromPanel) return;
        if ((attaching && !controller.GameReady) || controller.Games?.Current?.ProcessKey != selected.Process.Key) { Notify(UiMessage.Resource("AttachBeforeCapture")); return; }
        if (PreviewFrame() == null) return;
        if (!images.HasDraft)
        {
            await images.CaptureDraftAsync(selected, region, foreground);
            if (!images.HasDraft) return;
        }
        if (disposed || !controller.Settings.OverlayEnabled || !ReferenceEquals(target, selected) || Native.GetForegroundWindow() != selected.Handle ||
            PreviewFrame() is not { } frame) return;
        suspended = null;
        chat.Hide();
        response.Hide();
        Preview.ShowAt(frame);
        Native.SetForegroundWindow(Preview.Handle);
        TrackVisibility();
        Preview.FocusActions();
        await images.RefreshCorrectionAsync();
    }

    async Task<bool> PrepareCaptureForegroundAsync(AttachedWindow selected, IntPtr foreground, CaptureOperation operation,
        Func<bool> scopeIsCurrent, CaptureDiagnostics diagnostic)
    {
        // Request the game while the initiating panel still owns foreground.
        // Hiding it first lets Windows choose the next window in Z order.
        var currentForeground = Native.GetForegroundWindow();
        if (currentForeground != selected.Handle) {
            if (currentForeground != foreground) return false;
            Native.SetForegroundWindow(selected.Handle);
        }
        suspended = null;
        images.CloseHistoryImage(returnToChat: false);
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
            while (!operation.Canceled && scopeIsCurrent() && waiting.ElapsedMilliseconds < ActivationWaitMs) {
                var current = Native.GetForegroundWindow();
                if (current == selected.Handle || (current != IntPtr.Zero && current != foreground)) break;
                await Task.Delay(ActivationPollMs);
            }
        }
        if (operation.Canceled || !scopeIsCurrent() || Native.GetForegroundWindow() != selected.Handle)
        {
            diagnostic.Record("capture-aborted");
            return false;
        }
        return true;
    }

    CaptureDiagnostics CaptureLog(string diagnosticsPath, AttachedWindow selected) =>
        new CaptureDiagnostics(diagnosticsPath, selected, () => [
            new("chat", chat.Handle, chat.IsVisible), new("preview", Preview.Handle, Preview.IsVisible),
            new("status", toast.Handle, toast.IsVisible), new("response", response.Handle, response.IsVisible),
            new("input-shield", inputShield.Handle, inputShield.IsVisible)
        ]);

    async void OpenHistoryImage(ChatTurn turn, ResponseImage image)
    {
        var foreground = Native.GetForegroundWindow();
        if (disposed || images.Capturing || !controller.Settings.OverlayEnabled || !chat.IsVisible ||
            target == null || Native.IsIconic(target.Handle) || (foreground != chat.Handle && foreground != target.Handle) ||
            controller.Games?.Current is not { } game || game.ProcessKey != target.Process.Key ||
            controller.Conversation is not { } conversation) return;
        await images.OpenHistoryImageAsync(turn, image, target, game.ContextKey, conversation.Buffer.Images);
    }

    bool ChatCanReturn => chat.IsVisible || suspended?.Window == chat;

    void PresentHistoryWindow(AttachedWindow selected, string? interactionChat)
    {
        if (PreviewFrame() is not { } frame) {
            suspended = new(Preview, selected, interactionChat);
            return;
        }
        suspended = null; response.Hide();
        Preview.ShowAt(frame);
        if (GameOrPanelForeground(Native.GetForegroundWindow())) {
            Native.SetForegroundWindow(Preview.Handle);
            Preview.FocusActions();
        }
        TrackVisibility();
    }

    void CloseViewerWindow(bool returnToChat)
    {
        if (suspended?.Window == Preview) suspended = null;
        bool hadFocus = Preview.IsVisible && Native.GetForegroundWindow() == Preview.Handle;
        Preview.Hide(); inputShield.Hide();
        if (returnToChat && chat.IsVisible && (hadFocus || GameOrPanelForeground(Native.GetForegroundWindow()))) {
            Native.SetForegroundWindow(chat.Handle); chat.Activate();
        } else if (hadFocus && target?.Valid(processes) == true && !Native.IsIconic(target.Handle)) Native.SetForegroundWindow(target.Handle);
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
        HidePanel(Preview);
        TrackVisibility();
    }
    public void CloseChat()
    {
        images.CloseHistoryImage(returnToChat: false);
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
        _ = images.RefreshCorrectionAsync();
        var settings = controller.Settings;
        var desired = (settings.OverlayEnabled, settings.AttachHotkey, settings.ChatHotkey, settings.ScreenshotHotkey, settings.RegionHotkey);
        if (configured != desired) {
            configured = desired;
            var error = hotkeys.Configure(desired.OverlayEnabled, desired.AttachHotkey, desired.ChatHotkey, desired.ScreenshotHotkey, desired.RegionHotkey);
            if (error != null) report(error + ". " + UiLanguage.Get("HotkeysDisabled"));
        }
        if (!settings.OverlayEnabled) { images.CancelCapture(); CloseChat(); HidePreview(); toast.Hide(); response.Hide(); return; }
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
            images.CancelCapture();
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
        images.EndSession();
        CloseChat(); toast.Hide(); response.Hide(); inputShield.Hide();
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
        images.CheckScope();
        if (images.Capturing) {
            chat.Hide(); Preview.Hide(); toast.Hide(); response.Hide(); inputShield.Hide();
            previewEscape.Update(false);
            return;
        }
        var client = OverlayClient();
        if (suspended != null && (!controller.Settings.OverlayEnabled || !ReferenceEquals(suspended.Target, target) ||
            suspended.Chat != controller.InteractionChat || target?.Valid(processes) != true)) suspended = null;
        if (client is { } bounds) {
            var previewFrame = Preview.IsVisible || suspended?.Window == Preview ? ScreenshotPreview.Frame(bounds) : null;
            if (suspended?.Window is { } returning) {
                suspended = null;
                if (returning == chat || images.ViewingHistory) { PositionChat(); chat.Show(); }
                if (returning == Preview && previewFrame is { } restoreFrame) Preview.ShowAt(restoreFrame);
            }
            if (chat.IsVisible) PositionChat();
            if (Preview.IsVisible && previewFrame is { } frame) Preview.Place(frame);
            if ((chat.IsVisible || Preview.IsVisible) && GameOrPanelForeground(Native.GetForegroundWindow()))
                inputShield.Place(bounds);
            else inputShield.Hide();
        } else {
            if ((chat.IsVisible || Preview.IsVisible) && controller.Settings.OverlayEnabled && target?.Valid(processes) == true)
                suspended = new(Preview.IsVisible ? Preview : chat, target, controller.InteractionChat);
            chat.Hide(); Preview.Hide(); inputShield.Hide();
        }
        images.UpdatePreview(client.HasValue);
        previewEscape.Update(Preview.IsVisible && images.HasDraft && !images.ViewingHistory);
        RefreshPassiveOverlays(client, placementOnly);
        SyncWindowOrder();
    }
    bool GameOrPanelForeground(IntPtr foreground) => foreground != IntPtr.Zero &&
        (foreground == target?.Handle || chat.IsVisible && foreground == chat.Handle || Preview.IsVisible && foreground == Preview.Handle);
    Action? GetScreenshotDismissal()
    {
        if (disposed || !controller.Settings.OverlayEnabled || !Preview.IsVisible) return null;
        var foreground = Native.GetForegroundWindow();
        return foreground == Preview.Handle ||
            target is { } game && foreground == game.Handle && Native.ProcessId(game.Handle) == game.Process.Pid
                ? images.ScreenshotDismissal() : null;
    }
    bool CanFocusPanel(IntPtr panel)
    {
        var foreground = Native.GetForegroundWindow();
        return foreground != IntPtr.Zero && (foreground == panel || foreground == target?.Handle);
    }
    void SyncWindowOrder()
    {
        if (disposed || target == null || (!chat.IsVisible && !Preview.IsVisible && !response.IsVisible && !toast.IsVisible && !inputShield.IsVisible)) return;
        OverlayWindowOrder.Sync(target.Handle, toast.IsVisible ? toast.Handle : IntPtr.Zero,
            Preview.IsVisible ? Preview.Handle : IntPtr.Zero, chat.IsVisible ? chat.Handle : IntPtr.Zero,
            response.IsVisible ? response.Handle : IntPtr.Zero, inputShield.IsVisible ? inputShield.Handle : IntPtr.Zero);
    }
    void OutsidePanelClicked()
    {
        if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true) return;
        var foreground = Native.GetForegroundWindow();
        if (foreground != target.Handle && foreground != chat.Handle && foreground != Preview.Handle) return;
        CloseChat(); images.CancelDraft();
    }
    void RefreshPassivePlacement()
    {
        RefreshPassiveOverlays(!images.Capturing ? OverlayClient() : null, placementOnly: true);
        SyncWindowOrder();
    }

    void RefreshPassiveOverlays(Rectangle? area, bool placementOnly)
    {
        if (disposed) return;
        var conversation = controller.Conversation;
        var turn = notification.Update((IReadOnlyList<ChatTurn>?)conversation?.History ?? [], controller.HistoryChat,
            target == null ? null : target.Process.Key + ":" + target.Handle,
            chat.IsVisible, area.HasValue && !Preview.IsVisible, controller.Settings.ResponseNotificationSeconds, clock.Elapsed, controller.InteractionChat);
        if (conversation == null || turn == null || area is not { } responseArea) response.Hide();
        else {
            var available = response.FitIn(responseArea, controller.Settings.ResponsePopupPosition);
            response.Animate = controller.Settings.AnimateResponsePopup;
            if (!placementOnly || available != responseFit || !response.IsVisible) {
                responseFit = available;
                response.Present(turn, controller.Busy && controller.State is ConnectionState.Ready or ConnectionState.CheckingExchange,
                    controller.Settings.ChatHotkey.ToString(), available.Width, available.Height, controller.AgentName,
                    conversation.Buffer, controller.Settings.ExperimentalTextRender);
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
        previewEscape.Dispose();
        if (controller.Conversation != null) controller.Conversation.Changed -= TrackVisibility;
        images.EndSession();
        CloseChat(); chat.Close(); toast.Close(); response.Close(); Preview.Close(); inputShield.Close();
    }
}
