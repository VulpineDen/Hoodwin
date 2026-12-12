internal sealed partial class OverlayController
{
    // One session owns the raw capture, encoded draft and history-image lease
    // displayed by its preview. The overlay controls foreground and placement.
    sealed class OverlayImageSession
    {
        readonly OverlayController host;
        readonly SetupController controller;
        readonly IGameProcesses processes;
        readonly Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture;
        readonly string diagnosticsPath;
        ScreenshotPreview preview;
        ScreenshotDraft? screenshot;
        CaptureOperation? activeCapture;
        bool correcting;
        sealed record HistoryView(ChatTurn Turn, ResponseImage Image, AttachedWindow Target, string Context, string? InteractionChat);
        HistoryView? viewing;

        internal ScreenshotPreview Preview => preview;
        internal bool HasDraft => screenshot != null;
        internal bool ViewingHistory => viewing != null;
        internal bool Capturing => activeCapture != null;
        internal IntPtr? SelectionWindow => activeCapture?.Selector?.Handle;

        internal OverlayImageSession(OverlayController host, Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture, string? diagnosticsPath)
        {
            this.host = host;
            controller = host.controller;
            processes = host.processes;
            this.capture = capture;
            this.diagnosticsPath = diagnosticsPath ?? Path.Combine(controller.DiagnosticsDirectory, CaptureDiagnostics.FileName);
            preview = CreatePreview();
        }

        ScreenshotPreview CreatePreview()
        {
            var window = new ScreenshotPreview { ShowActivated = false };
            host.ConfigurePreviewWindow(window);
            window.AttachRequested += AttachScreenshot;
            window.CancelRequested += Dismiss;
            window.CorrectionRequested += enabled => {
                try { controller.SetHdrCorrection(enabled); }
                catch (Exception ex) { host.Notify(UiMessage.From(ex)); host.TrackVisibility(); }
            };
            return window;
        }

        void RenewPreview()
        {
            host.ForgetPreviewWindow(preview);
            preview.Close();
            preview = CreatePreview();
        }

        internal void Dismiss()
        {
            if (ViewingHistory) {
                CloseHistoryImage(returnToChat: true);
                host.TrackVisibility();
            } else CancelDraft();
        }

        internal void CancelCapture() => activeCapture?.Cancel();

        internal Action? ScreenshotDismissal() => preview.IsVisible && !ViewingHistory && screenshot is { } draft
            ? () => { if (preview.IsVisible && ReferenceEquals(screenshot, draft)) CancelDraft(); }
            : null;

        internal void CancelDraft()
        {
            CancelCapture();
            screenshot?.Release();
            screenshot = null;
            preview.SetDraft(null);
            host.HidePreview();
        }

        internal void EndSession()
        {
            CancelCapture();
            activeCapture = null;
            correcting = false;
            CloseHistoryImage(returnToChat: false);
            CancelDraft();
        }

        internal void CheckScope()
        {
            if (viewing is { } view && !OwnsHistoryView(view)) CloseHistoryImage(returnToChat: false);
            activeCapture?.CheckSelection();
        }

        internal void UpdatePreview(bool clientAvailable)
        {
            preview.Present(clientAvailable && screenshot != null && CanAttach(screenshot),
                screenshot != null && !InCaptureScope(screenshot) ? UiLanguage.Get("ShotOtherChat") : "");
            preview.SetCorrection(controller.Settings.HdrCorrectionEnabled, correcting);
        }

        internal async Task CaptureDraftAsync(AttachedWindow selected, bool region, IntPtr foreground)
        {
            if (activeCapture != null || controller.InteractionChat is not { } selectedChat) return;
            bool SameScope() => !host.disposed && controller.Settings.OverlayEnabled && ReferenceEquals(host.target, selected) &&
                selectedChat == controller.InteractionChat && controller.Games?.Current?.ProcessKey == selected.Process.Key;
            var operation = new CaptureOperation(selected, processes, SameScope, controller.DraftImageBudget,
                controller.Settings.CompressImagesBeforeSending);
            var diagnostic = host.CaptureLog(diagnosticsPath, selected);
            bool windowCapture = controller.Settings.UseWindowsGraphicsCapture;
            activeCapture = operation;
            try
            {
                diagnostic.Record("before-hide");
                if (!await host.PrepareCaptureForegroundAsync(selected, foreground, operation, SameScope, diagnostic)) return;
                diagnostic.Record("after-hide");
                var draft = await operation.CaptureAsync(capture, selectedChat, region, controller.Settings.HdrCorrectionEnabled,
                    controller.Settings.RegionDimmingPercent, windowCapture, diagnostic);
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

        internal async Task RefreshCorrectionAsync()
        {
            if (correcting || host.disposed) return;
            var draft = screenshot;
            if (draft?.Source == null || draft.HdrCorrection == controller.Settings.HdrCorrectionEnabled) return;
            var attachment = host.target;
            correcting = true;
            try {
                while (!host.disposed && screenshot == draft && draft.HdrCorrection != controller.Settings.HdrCorrectionEnabled) {
                    bool enabled = controller.Settings.HdrCorrectionEnabled;
                    var source = draft.Source;
                    host.TrackVisibility();
                    var budget = controller.DraftImageBudget;
                    bool compress = controller.Settings.CompressImagesBeforeSending;
                    var image = source.IsHdr ? await Task.Run(() => source.Render(enabled, maxBytes: budget, compress: compress)) : draft.Image;
                    if (host.disposed || screenshot != draft) return;
                    draft.ReplaceImage(image, enabled); preview.SetDraft(draft);
                }
            } catch (Exception ex) {
                // The existing encoded draft remains valid; a failed conversion is never sent silently.
                if (!host.disposed && screenshot == draft) {
                    try { controller.SetHdrCorrection(draft.HdrCorrection); } catch { }
                    host.Notify(UiMessage.WithDetail("HdrFailed", ex));
                }
            } finally {
                if (ReferenceEquals(host.target, attachment)) {
                    correcting = false;
                    if (!host.disposed) {
                        host.TrackVisibility();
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
                if (!host.chat.AttachScreenshot(draft.Image, draft.Chat, controller.Games!.Current!.ContextKey, fromEnter)) return;
                // Ownership moves to the ordinary composer; no send or waiting slot is created.
                CancelDraft();
                host.OpenChat();
            } catch (Exception ex) { host.Notify(UiMessage.WithDetail("AttachScreenshotError", ex)); }
        }
        bool InCaptureScope(ScreenshotDraft draft) => draft.Matches(controller.InteractionChat, host.target) &&
            controller.Games?.Current?.ProcessKey == draft.Target.Process.Key;

        bool CanAttach(ScreenshotDraft draft) => viewing == null && !host.disposed && controller.Settings.OverlayEnabled &&
            (!host.attaching || controller.GameReady) && !correcting && draft.HdrCorrection == controller.Settings.HdrCorrectionEnabled &&
            InCaptureScope(draft) && draft.Target.Valid(processes) && !Native.IsIconic(draft.Target.Handle) && Native.HasClientArea(draft.Target.Handle);

        internal async Task OpenHistoryImageAsync(ChatTurn turn, ResponseImage image, AttachedWindow selected, string context, HistoryImageCache cache)
        {
            // A new chat retains its original local draft scope after the website assigns the remote history ID.
            var selectedView = new HistoryView(turn, image, selected, context, controller.InteractionChat);
            if (!OwnsHistoryView(selectedView)) return;
            // Capture and viewing never retain independent drafts behind the shared window.
            if (!ViewingHistory) CancelDraft();
            // Terminal viewing closes its HWND. Never reuse a previous image's layered surface.
            if (preview.Handle != IntPtr.Zero) RenewPreview();
            viewing = selectedView;
            var window = preview;
            host.chat.SetImageViewing(true);
            try {
                window.SetHistoryImage(image, cache);
                bool ready = await window.WaitForHistoryImageAsync();
                if (host.disposed || !ReferenceEquals(viewing, selectedView)) return;
                if (!ready || !controller.Settings.OverlayEnabled || !OwnsHistoryView(selectedView) ||
                    !host.ChatCanReturn) {
                    CloseHistoryImage(returnToChat: false);
                    if (!ready) host.Notify(UiMessage.Resource("NotAvailableYet"));
                    else host.TrackVisibility();
                    return;
                }
                host.PresentHistoryWindow(selectedView.Target, selectedView.InteractionChat);
            } catch (Exception ex) {
                if (host.disposed || !ReferenceEquals(viewing, selectedView)) return;
                CloseHistoryImage(returnToChat: true); host.Notify(UiMessage.WithDetail("OpenImageError", ex));
            }
        }
        bool OwnsHistoryView(HistoryView view) =>
            ReferenceEquals(host.target, view.Target) && view.InteractionChat == controller.InteractionChat &&
            view.Context == controller.Games?.Current?.ContextKey && view.Target.Valid(processes) &&
            controller.Conversation is { } conversation && conversation.History.Contains(view.Turn) &&
            (view.Turn.SentImage == view.Image || view.Turn.ResponseImages.Contains(view.Image)) &&
            conversation.Buffer.Images.Contains(view.Image);

        internal void CloseHistoryImage(bool returnToChat)
        {
            if (viewing == null) return;
            viewing = null;
            host.chat.SetImageViewing(false);
            preview.SetDraft(null);
            host.CloseViewerWindow(returnToChat);
            if (!host.disposed) RenewPreview();
        }
    }
}
