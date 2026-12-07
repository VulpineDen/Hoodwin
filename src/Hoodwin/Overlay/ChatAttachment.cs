using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class ChatOverlay
{
    static readonly W.Thickness AttachmentPadding = new(8);
    static readonly W.CornerRadius AttachmentCorners = new(6);

    static readonly W.Thickness AttachmentBottomSpacing = new W.Thickness(0, 0, 0, 8);

    const int AttachmentHeightDip = 80;
    const int AttachmentMaxWidthDip = 160;

    readonly Func<W.IDataObject?> readClipboard;
    readonly C.Border attachmentPanel = new() { Visibility = W.Visibility.Collapsed, Margin = AttachmentBottomSpacing, Padding = AttachmentPadding,
        Background = OverlayChrome.Surface, CornerRadius = AttachmentCorners };
    readonly C.Image attachmentImage = new() { Height = AttachmentHeightDip, MaxWidth = AttachmentMaxWidthDip, Stretch = M.Stretch.Uniform, HorizontalAlignment = W.HorizontalAlignment.Left };
    readonly C.Button removeAttachment = new() { Content = "×", ToolTip = "Remove image", Padding = OverlayChrome.CompactButtonPadding, VerticalAlignment = W.VerticalAlignment.Center };
    readonly C.Button discardPreviousImage = new() { Content = "Discard previous image", Padding = OverlayChrome.CompactButtonPadding, Margin = AttachmentBottomSpacing,
        HorizontalAlignment = W.HorizontalAlignment.Right, Visibility = W.Visibility.Collapsed };
    ImageSelection? attachment;
    string? attachmentChat, attachmentSession;
    string attachmentNotice = "";
    bool attachmentClosed;
    int attachmentVersion;
    internal Task PasteOperation { get; private set; } = Task.CompletedTask;
    bool AttachmentScopeMatches => attachmentChat == controller.InteractionChat && attachmentSession == controller.Games?.Current?.ContextKey;

    void InitializeAttachment(C.StackPanel parent)
    {
        removeAttachment.Style = discardPreviousImage.Style = (W.Style)FindResource("OverlayDismissButton");
        var row = new C.DockPanel();
        C.DockPanel.SetDock(removeAttachment, C.Dock.Right); row.Children.Add(removeAttachment);
        row.Children.Add(attachmentImage); attachmentPanel.Child = row;
        parent.Children.Add(discardPreviousImage); parent.Children.Add(attachmentPanel);
        removeAttachment.Click += async (_, _) => await RemoveAttachmentAsync();
        discardPreviousImage.Click += async (_, _) => await DiscardPreviousImageAsync();
    }
    // Returning false leaves WPF's normal text paste completely untouched.
    internal bool TryPasteImage(bool repeat = false) => TryPasteImage(readClipboard, repeat);

    bool TryPasteImage(Func<W.IDataObject?> source, bool repeat = false)
    {
        try {
            var data = source();
            if (!ClipboardImage.ContainsImage(data)) return false;
            if (repeat || controller.PreparingComposerImage) return true;
            if (!controller.Settings.OverlayEnabled || controller.Games?.Current == null) {
                attachmentNotice = "Attach a game before pasting an image."; Render(); return true;
            }
            PasteOperation = PrepareAttachmentAsync(data!);
        } catch (Exception ex) {
            attachmentNotice = "Could not paste the image. " + ex.Message; Render();
        }
        return true;
    }
    async Task PrepareAttachmentAsync(W.IDataObject data)
    {
        int version = ++attachmentVersion;
        string? chat = controller.InteractionChat, session = controller.Games?.Current?.ContextKey;
        attachmentNotice = "Preparing image…";
        controller.SetPreparingComposerImage(true);
        bool StillCurrent() => version == attachmentVersion && !attachmentClosed && chat == controller.InteractionChat &&
            session == controller.Games?.Current?.ContextKey && controller.Settings.OverlayEnabled;
        try {
            const int maxClipboardReads = 3, retryDelayMs = 60;
            for (int attempt = 1; StillCurrent(); attempt++) {
                Bitmap pixels;
                try { pixels = ClipboardImage.ReadPixels(data); }
                catch (Exception ex) when (attempt < maxClipboardReads &&
                    ex is ClipboardImage.UnavailableException or System.Runtime.InteropServices.ExternalException) {
                    // Retry the same OLE data object selected by this paste, never reopen the clipboard.
                    await Task.Delay(retryDelayMs);
                    continue;
                }
                using (pixels) {
                    var budget = controller.DraftImageBudget;
                    bool compress = controller.Settings.CompressImagesBeforeSending;
                    var image = await Task.Run(() => ScreenshotEncoding.Encode(pixels, "clipboard", budget, compress));
                    if (StillCurrent()) SetAttachment(image, chat!, session!);
                }
                break;
            }
        } catch (Exception ex) { if (version == attachmentVersion) attachmentNotice = "Could not paste the image. " + ex.Message; }
        finally { if (version == attachmentVersion) controller.SetPreparingComposerImage(false); if (!attachmentClosed) Render(); }
    }
    void SetAttachment(ImageSelection image, string chat, string session)
    {
        const double thumbnailMaxWidthPx = 160d;
        const double thumbnailMaxHeightPx = 90d;
        using var stream = new MemoryStream(image.Bytes, false);
        using var decoded = new Bitmap(stream);
        double scale = Math.Min(1, Math.Min(thumbnailMaxWidthPx / decoded.Width, thumbnailMaxHeightPx / decoded.Height));
        stream.Position = 0;
        var thumbnail = new BitmapImage(); thumbnail.BeginInit(); thumbnail.CacheOption = BitmapCacheOption.OnLoad;
        thumbnail.DecodePixelWidth = Math.Max(1, (int)(decoded.Width * scale)); thumbnail.DecodePixelHeight = Math.Max(1, (int)(decoded.Height * scale));
        thumbnail.StreamSource = stream; thumbnail.EndInit(); thumbnail.Freeze();
        attachment = image; attachmentChat = chat; attachmentSession = session;
        attachmentImage.Source = thumbnail; attachmentNotice = "";
    }
    internal bool AttachScreenshot(ImageSelection image, string chat, string session, bool fromEnter = false)
    {
        if (attachmentClosed || !controller.Settings.OverlayEnabled || chat != controller.InteractionChat || session != controller.Games?.Current?.ContextKey) return false;
        // The preview already owns the selected encoding. Only its thumbnail is decoded.
        SetAttachment(image, chat, session);
        if (fromEnter) suppressPreviewEnter = true;
        attachmentVersion++;
        controller.SetPreparingComposerImage(false);
        Render(); return true;
    }
    internal Task RemoveAttachmentAsync()
    {
        if (controller.PreparingComposerImage) return Task.CompletedTask;
        ClearAttachment();
        if (!attachmentClosed) { Render(); if (IsVisible) composer.Focus(); }
        return Task.CompletedTask;
    }
    void ClearAttachment()
    {
        attachmentVersion++;
        attachment = null; attachmentChat = attachmentSession = null;
        attachmentImage.Source = null; attachmentPanel.Visibility = W.Visibility.Collapsed; attachmentNotice = "";
        controller.SetPreparingComposerImage(false);
    }
    internal void ReleaseSessionDraft()
    {
        ClearAttachment();
        if (!attachmentClosed) Render();
    }
    internal async Task SendComposerAsync()
    {
        if (!controller.CanSend) return;
        if (attachment == null) { await controller.SendTextAsync(composer.Text); return; }
        if (!AttachmentScopeMatches) return;
        await controller.SendImageAsync(attachmentChat!, composer.Text, attachment, ClearAttachment);
    }
    internal async Task RetryComposerAsync()
    {
        await controller.ConnectAsync();
    }
    internal async Task DiscardPreviousImageAsync()
    {
        if (controller.HasQueuedMessage) await controller.DiscardQueuedMessageAsync();
        else await controller.DiscardImageAsync();
        if (!attachmentClosed) Render();
    }
    void RenderAttachment()
    {
        if (attachmentClosed) return;
        if (attachment != null && !AttachmentScopeMatches) ClearAttachment();
        composer.IsReadOnly = false;
        attachmentPanel.Visibility = attachment == null ? W.Visibility.Collapsed : W.Visibility.Visible;
        removeAttachment.IsEnabled = !controller.PreparingComposerImage;
        send.IsEnabled = controller.CanSend;
        send.Content = controller.Settings.UseCtrlEnterToSend ? "Send  ·  Ctrl+Enter" : "Send  ·  Enter";
        var pending = controller.Conversation?.Pending;
        bool unsent = pending is { ImageName: not null, MayHaveSent: false };
        discardPreviousImage.Content = controller.HasQueuedMessage ? "Discard waiting message" : "Discard previous image";
        discardPreviousImage.Visibility = (unsent || controller.HasQueuedMessage) && !controller.Busy ? W.Visibility.Visible : W.Visibility.Collapsed;
        retry.Content = "Connect";
        retry.IsEnabled = controller.CanConnect;
        retry.Visibility = !controller.Busy && (controller.HasQueuedMessage || pending != null) ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (unsent && !controller.Busy) status.Text += "\nPrevious image not sent. Press FOX IT! or discard the image. It will stay unsent.";
        else if (pending is { ImageName: not null, MessageId: null } && !controller.Busy) status.Text += "\nConnection interrupted. Connect will not resend the message or read its old response.";
        if (attachmentNotice.Length > 0) status.Text += "\n" + attachmentNotice;
    }
}
