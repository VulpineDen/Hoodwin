using System.Windows.Interop;

internal sealed class OverlayController : IDisposable
{
    const int MonitorIntervalMs = 250;
    const int StatusNoticeSeconds = 7;

    readonly SetupController controller;
    readonly IGameProcesses processes;
    readonly Action<string> report;
    readonly Func<AttachedWindow, IGameProcesses, ScreenshotSource> capture;
    readonly string diagnosticsPath;
    readonly OverlayHotkeys hotkeys = new();
    readonly ChatOverlay chat;
    readonly ChatPlacementController chatPlacement;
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
    string lastStatus = "";
    DateTime toastUntil;
    bool attaching, disposed;
    bool correcting;

    public OverlayController(SetupController controller, IGameProcesses processes, Action<string> report,
        Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture = null, string? diagnosticsPath = null)
    {
        this.controller = controller; this.processes = processes; this.report = report;
        this.capture = capture ?? ((window, source) => ScreenshotCapture.CaptureSource(window, source, null));
        this.diagnosticsPath = diagnosticsPath ?? CaptureDiagnostics.DefaultPath;
        chat = new(controller); chat.CloseRequested += CloseChat;
        chat.RestoreTextPresentationAllowed = () => {
            if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true || Native.IsIconic(target.Handle) || !Native.IsWindowVisible(target.Handle) || !Native.HasClientArea(target.Handle) ||
                controller.Games?.Current?.ProcessKey != target.Process.Key || activeCapture != null || screenshot != null) return false;
            var foreground = Native.GetForegroundWindow();
            if (foreground == target.Handle || foreground == chat.Handle || viewing != null && foreground == preview?.Handle) return true;
            if (suspended?.Window != preview) {
                suspended = new(chat, target, controller.InteractionChat);
            }
            return false;
        };
        chat.BeforeTextPresentationReveal = () => {
            if (viewing != null && preview is { IsVisible: true } viewer) Native.SetWindowPos(chat.Handle, viewer.Handle, 0, 0, 0, 0, Native.NoMove | Native.NoSize | Native.NoActivate);
        };
        chat.ImageOpenRequested += OpenHistoryImage;
        chat.PreviewMouseDown += (_, e) => {
            if (viewing == null) return;
            // Dismiss only: the same click must not send, drag or reopen an image.
            e.Handled = true; ReturnFromViewer();
        };
        chatPlacement = new(chat, controller, ChatPlacementContext, UpdateInputShield);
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
        var window = new ScreenshotPreview();
        window.AttachRequested += AttachScreenshot;
        window.CancelRequested += () => { if (viewing != null) ReturnFromViewer(); else CancelScreenshot(); };
        window.CorrectionRequested += enabled => {
            try { controller.SetHdrCorrection(enabled); }
            catch (Exception ex) { Notify(ex.Message); TrackVisibility(); }
        };
        return window;
    }
    void RenewPreview()
    {
        if (suspended?.Window == preview) suspended = null;
        preview.Close();
        preview = CreatePreview();
    }
    async void OnHotkey(int key, IntPtr foreground)
    {
        if (!controller.Settings.OverlayEnabled || disposed || activeCapture != null) return;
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
            Notify("GameFox: " + ex.Message);
        }
    }

    async Task AttachAsync(IntPtr foreground)
    {
        if (attaching || controller.Busy || controller.Conversation?.Pending != null)
        {
            Notify("GameFox is busy or its last operation was interrupted. Use Reconnect before attaching again.");
            return;
        }
        var selected = AttachedWindow.Capture(foreground, processes);
        var previous = target;
        CloseChat();
        ReleaseScreenshot();
        target = selected;
        lastStatus = "";
        attaching = true;
        try
        {
            const int AttachedNoticeSeconds = 2;
            const int AttachmentSettleMs = 450;
            Notify("GameFox attached · " + selected.Process.Executable, AttachedNoticeSeconds);
            await Task.Delay(AttachmentSettleMs);
            if (disposed || target != selected) return;
            if (!controller.Settings.OverlayEnabled || !selected.Valid(processes))
            {
                target = previous?.Valid(processes) == true ? previous : null;
                return;
            }
            if (!await controller.AttachAsync(selected.Process) && target == selected)
            {
                target = previous?.Valid(processes) == true ? previous : null;
                Notify(controller.Message);
            }
            Render();
        }
        finally
        {
            attaching = false;
        }
    }

    async Task ToggleChatAsync(IntPtr foreground)
    {
        if (chat.IsVisible) { CloseChat(); return; }
        if (target == null || !target.Valid(processes))
        {
            report("Focus the game and use " + controller.Settings.AttachHotkey + " to attach first.");
            return;
        }
        if (controller.SessionLifecycleEnabled && controller.Games?.Current?.ProcessKey != target.Process.Key)
        {
            report("Attach to the game before opening chat.");
            return;
        }
        if (preview.IsVisible && foreground != preview.Handle && foreground != target.Handle) return;
        if (screenshot != null) { ReleaseScreenshot(); foreground = Native.GetForegroundWindow(); }
        if (foreground != target.Handle || Native.IsIconic(target.Handle)) return;
        if (controller.Settings.SendEscapeToGame)
        {
            const int ModifierReleasePolls = 40;
            const int ModifierReleasePollMs = 25;
            var selected = target;
            for (int i = 0; i < ModifierReleasePolls && Native.HotkeyModifiersDown(); i++) await Task.Delay(ModifierReleasePollMs);
            if (disposed || !controller.Settings.OverlayEnabled || target != selected || !selected.Valid(processes) ||
                Native.GetForegroundWindow() != selected.Handle) return;
            if (Native.HotkeyModifiersDown() || !Native.SendEscape(selected.Handle))
            {
                Notify("ESC could not be sent. Disable the option or retry.");
                return;
            }
        }
        OpenChat();
    }

    void OpenChat()
    {
        suspended = null;
        response.Hide();
        Position(chat, false);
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
        if (target?.Valid(processes) != true || Native.IsIconic(target.Handle)) { report("Attach a restored game before taking a screenshot."); return; }
        if ((attaching && !controller.GameReady) || controller.Games?.Current?.ProcessKey != target.Process.Key) { Notify("Wait for the attached game's handshake before capturing."); return; }
        bool fromPanel = chat.IsVisible && foreground == chat.Handle ||
            viewing != null && preview.IsVisible && foreground == preview.Handle;
        if (foreground == IntPtr.Zero || foreground != target.Handle && !fromPanel) return;
        if (screenshot == null)
        {
            await CaptureDraftAsync(target, region, foreground);
            if (screenshot == null) return;
        }
        if (disposed || !controller.Settings.OverlayEnabled || target is null || Native.GetForegroundWindow() != target.Handle) return;
        suspended = null;
        chat.Hide();
        response.Hide();
        preview.Show();
        Position(preview, false);
        Native.SetForegroundWindow(preview.Handle);
        TrackVisibility();
        preview.FocusActions();
        await RefreshCorrectionAsync();
    }

    async Task CaptureDraftAsync(AttachedWindow selected, bool region, IntPtr foreground)
    {
        if (activeCapture != null || controller.InteractionChat is not { } selectedChat) return;
        bool SameScope() => !disposed && controller.Settings.OverlayEnabled && target == selected &&
            selectedChat == controller.InteractionChat && controller.Games?.Current?.ProcessKey == selected.Process.Key;
        var operation = new CaptureOperation(selected, processes, SameScope);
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
            if (operation.Canceled || disposed) return;
            diagnostic.Record("capture-failed");
            throw new InvalidOperationException(ex.Message + (diagnostic.LastWriteSucceeded
                ? " Details: screenshot-diagnostics.jsonl." : " Diagnostic log could not be written."), ex);
        }
        finally
        {
            activeCapture = null;
        }
    }

    async Task RefreshCorrectionAsync()
    {
        if (correcting || disposed) return;
        var draft = screenshot;
        if (draft?.Source == null || draft.HdrCorrection == controller.Settings.HdrCorrectionEnabled) return;
        correcting = true;
        try {
            while (!disposed && screenshot == draft && draft.HdrCorrection != controller.Settings.HdrCorrectionEnabled) {
                bool enabled = controller.Settings.HdrCorrectionEnabled;
                var source = draft.Source;
                TrackVisibility();
                var image = source.IsHdr ? await Task.Run(() => source.Render(enabled)) : draft.Image;
                if (disposed || screenshot != draft) return;
                draft.ReplaceImage(image, enabled); preview.SetDraft(draft);
            }
        } catch (Exception ex) {
            // The existing encoded draft remains valid; a failed conversion is never sent silently.
            if (!disposed && screenshot == draft) {
                try { controller.SetHdrCorrection(draft.HdrCorrection); } catch { }
                Notify("HDR correction failed. The previous image is retained. " + ex.Message);
            }
        } finally {
            correcting = false;
            if (!disposed) {
                TrackVisibility();
                if (screenshot != draft) _ = RefreshCorrectionAsync();
            }
        }
    }
    void AttachScreenshot()
    {
        var draft = screenshot;
        if (draft == null || !CanAttach(draft) || !preview.IsVisible || Native.GetForegroundWindow() != preview.Handle) return;
        try {
            if (!chat.AttachScreenshot(draft.Image, draft.Chat, controller.Games!.Current!.ContextKey)) return;
            // Ownership moves to the ordinary composer; no send or waiting slot is created.
            ReleaseScreenshot();
            chat.SuppressPreviewEnter();
            OpenChat();
        } catch (Exception ex) { Notify("Could not attach the screenshot. " + ex.Message); }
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
            foreground = Native.GetForegroundWindow();
            if (!ready || !chat.IsVisible || !controller.Settings.OverlayEnabled || !OwnsHistoryView(selectedView) ||
                (foreground != chat.Handle && foreground != selectedView.Target.Handle)) {
                CloseHistoryImage(returnToChat: false);
                if (!ready) Notify("The image is not available yet. Retry after it loads in chat.");
                else TrackVisibility();
                return;
            }
            suspended = null; response.Hide();
            Position(preview, false); preview.Show(); Native.SetForegroundWindow(preview.Handle);
            preview.FocusActions(); TrackVisibility();
        } catch (Exception ex) {
            if (disposed || !ReferenceEquals(viewing, selectedView)) return;
            CloseHistoryImage(returnToChat: true); Notify("Could not open the image. " + ex.Message);
        }
    }
    bool OwnsHistoryView(HistoryView view) =>
        target == view.Target && view.InteractionChat == controller.InteractionChat &&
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
        if (returnToChat && chat.IsVisible) {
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
    void Notify(string text, int seconds = StatusNoticeSeconds)
    {
        if (disposed) return;
        toast.SetText(text); toastUntil = DateTime.UtcNow.AddSeconds(seconds);
        if (target == null) report(text);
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
            if (error != null) report(error + ". All hotkeys are disabled. Choose another combination in Settings.");
        }
        if (!settings.OverlayEnabled) { activeCapture?.Cancel(); CloseChat(); HidePreview(); toast.Hide(); response.Hide(); return; }
        TrackVisibility();
        if (target == null || controller.Games?.Current?.ProcessKey != target.Process.Key) return;
        var state = controller.State == ConnectionState.CheckingExchange
            ? "GameFox · handshake in progress…"
            : controller.GameReady ? "GameFox ready · " + target.Process.Executable
            : controller.State is ConnectionState.Checking or ConnectionState.Starting ? "GameFox · checking connection…"
            : controller.State == ConnectionState.Ready ? "GameFox attached · waiting for game handshake…"
            : "GameFox needs attention · " + controller.Message;
        if (state == lastStatus) return;
        lastStatus = state;
        const int checkingNoticeSeconds = 600;
        Notify(state, controller.State is ConnectionState.Checking or ConnectionState.CheckingExchange ? checkingNoticeSeconds : StatusNoticeSeconds);
    }
    void TrackTarget()
    {
        if (target != null && !target.Valid(processes)) {
            target = null;
            activeCapture?.Cancel();
            suspended = null;
            CloseChat(); HidePreview(); toast.Hide(); response.Hide();
            lastStatus = "";
            _ = controller.CheckLostWindowAsync();
        }
        TrackVisibility();
    }
    void ReleaseSessionResources()
    {
        CloseChat(); ReleaseScreenshot(); toast.Hide(); response.Hide(); inputShield.Hide();
        suspended = null; target = null; lastStatus = "";
        chat.ReleaseSessionDraft();
    }
    void TrackVisibility()
    {
        if (disposed) return;
        if (viewing is { } view && !OwnsHistoryView(view)) {
            CloseHistoryImage(returnToChat: false);
        }
        activeCapture?.CheckSelection();
        if (activeCapture != null) { chat.Hide(); preview.Hide(); toast.Hide(); response.Hide(); inputShield.Hide(); return; }
        var foreground = Native.GetForegroundWindow();
        bool inTarget = target != null && Native.IsWindowVisible(target.Handle) && !Native.IsIconic(target.Handle) && Native.HasClientArea(target.Handle) &&
            (foreground == target.Handle || (chat.IsVisible && foreground == chat.Handle) || (preview.IsVisible && foreground == preview.Handle));
        bool allowed = inTarget && controller.Settings.OverlayEnabled;
        if (suspended != null && (!controller.Settings.OverlayEnabled || suspended.Target != target ||
            suspended.Chat != controller.InteractionChat || target?.Valid(processes) != true)) suspended = null;
        if (!allowed && controller.Settings.OverlayEnabled && target?.Valid(processes) == true && (chat.IsVisible || preview.IsVisible)) {
            suspended = new(preview.IsVisible ? preview : chat, target!, controller.InteractionChat);
        }
        if (!allowed && chat.IsVisible) chat.Hide();
        if (!allowed && preview.IsVisible) preview.Hide();
        if (allowed && foreground == target?.Handle && suspended?.Window is { } returning && !Native.HotkeyModifiersDown()) {
            suspended = null;
            if (returning == chat || viewing != null) RestorePanel(chat, chat.Show);
            if (returning == preview) RestorePanel(preview, preview.Show);
        }
        preview.Present(allowed && screenshot != null && CanAttach(screenshot),
            screenshot != null && !InCaptureScope(screenshot) ? "This screenshot belongs to another target/chat. Cancel it before capturing a new frame." : "");
        preview.SetCorrection(controller.Settings.HdrCorrectionEnabled, correcting);
        var turn = notification.Update((IReadOnlyList<ChatTurn>?)controller.Conversation?.History ?? [], controller.HistoryChat,
            target == null ? null : target.Process.Key + ":" + target.Handle,
            chat.IsVisible, allowed && !preview.IsVisible, controller.Settings.ResponseNotificationSeconds, clock.Elapsed, controller.InteractionChat);
        if (turn == null) response.Hide();
        else {
            PositionResponse(turn);
            if (!response.IsVisible) response.Show();
        }
        if (!allowed) { toast.Hide(); inputShield.Hide(); return; }
        if (chat.IsVisible) Position(chat, false);
        if (preview.IsVisible) Position(preview, false);
        UpdateInputShield();
        if (DateTime.UtcNow < toastUntil) { if (!toast.IsVisible) toast.Show(); Position(toast, true); }
        else toast.Hide();
    }
    void RestorePanel(System.Windows.Window panel, Action show)
    {
        bool activate = panel.ShowActivated;
        panel.ShowActivated = false;
        try
        {
            Position(panel, false);
            show();
        }
        finally
        {
            panel.ShowActivated = activate;
        }
    }
    void UpdateInputShield()
    {
        // Keep the chat reachable beneath a history viewer; its first click only closes the viewer.
        var panel = viewing != null && chat.IsVisible ? chat : preview.IsVisible ? (System.Windows.Window)preview : chat.IsVisible ? chat : null;
        if (panel == null || target?.Valid(processes) != true || Native.ClientBounds(target.Handle) is not { } bounds) { inputShield.Hide(); return; }
        inputShield.Place(bounds, new WindowInteropHelper(panel).Handle);
    }
    void OutsidePanelClicked()
    {
        if (disposed || !controller.Settings.OverlayEnabled || target?.Valid(processes) != true) return;
        var foreground = Native.GetForegroundWindow();
        if (foreground != target.Handle && foreground != chat.Handle && foreground != preview.Handle) return;
        CloseChat(); ReleaseScreenshot();
    }
    void PositionResponse(ChatTurn turn)
    {
        const int responseMarginDip = 24;
        if (target == null) return;
        var bounds = Screen.FromHandle(target.Handle).Bounds;
        var handle = new WindowInteropHelper(response).EnsureHandle();
        var scale = Math.Max(1, Native.GetDpiForWindow(handle)) / (double)Native.DipsPerInch;
        var margin = (int)(responseMarginDip * scale);
        response.AnchorBottomRight(bounds.Right - margin, bounds.Bottom - margin);
        response.Present(turn, controller.Busy && controller.State is ConnectionState.Ready or ConnectionState.CheckingExchange,
            controller.Settings.ChatHotkey.ToString(), bounds.Width / scale, bounds.Height / scale, controller.AgentName, controller.Conversation?.Buffer, controller.Settings.ExperimentalTextRender);
        var width = (int)Math.Ceiling(response.Width * scale); var height = (int)Math.Ceiling(response.Height * scale);
        Native.SetWindowPos(handle, Native.Topmost, bounds.Right - width - margin, bounds.Bottom - height - margin, width, height, Native.NoActivate);
    }
    (Rectangle Area, double Scale)? ChatPlacementContext()
    {
        if (target?.Valid(processes) != true || Native.IsIconic(target.Handle) || Native.ClientBounds(target.Handle) is not { } client) return null;
        return (ChatPlacement.Available(client, Screen.FromHandle(target.Handle).WorkingArea),
            Math.Max(Native.DipsPerInch, Native.GetDpiForWindow(target.Handle)) / (double)Native.DipsPerInch);
    }
    void Position(System.Windows.Window window, bool top)
    {
        const int horizontalClearancePx = 32;
        const int verticalClearancePx = 48;
        const int statusInsetPx = 24;
        if (target == null) return;
        if (window == chat) { chatPlacement.Place(preserveZOrder: viewing != null && preview.IsVisible); return; }
        var bounds = Screen.FromHandle(target.Handle).Bounds;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var scale = Math.Max(1, Native.GetDpiForWindow(handle)) / (double)Native.DipsPerInch;
        var width = (int)Math.Min((top ? StatusToast.PanelWidthDip : ScreenshotPreview.PanelWidthDip) * scale, bounds.Width - horizontalClearancePx);
        var height = (int)Math.Min((top ? StatusToast.PanelHeightDip : ScreenshotPreview.PanelHeightDip) * scale, bounds.Height - verticalClearancePx);
        Native.SetWindowPos(handle, Native.Topmost, bounds.Left + (bounds.Width - width) / 2,
            top ? bounds.Top + statusInsetPx : bounds.Top + (bounds.Height - height) / 2, width, height, Native.NoActivate);
    }
    public void Dispose()
    {
        disposed = true; controller.Changed -= Render; controller.SessionResourcesReleased -= ReleaseSessionResources; timer.Stop(); timer.Dispose(); hotkeys.Dispose();
        if (controller.Conversation != null) controller.Conversation.Changed -= TrackVisibility;
        activeCapture?.Cancel(); screenshot?.Release(); screenshot = null; preview.SetDraft(null);
        CloseChat(); chat.Close(); toast.Close(); response.Close(); preview.Close(); inputShield.Close();
    }
}
