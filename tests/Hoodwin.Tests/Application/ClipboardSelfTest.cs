using System.Reflection;
using System.Drawing.Imaging;
using C = System.Windows.Controls;
using IDataObject = System.Windows.IDataObject;
using DataFormats = System.Windows.DataFormats;
using System.Windows.Media.Imaging;

// Injected clipboard objects only: never inspect or overwrite the user's clipboard.
internal static class ClipboardSelfTest
{
    sealed class ImageData(byte[]? bytes = null, bool bitmap = false, bool fail = false, int delayedReads = 0) : IDataObject
    {
        internal readonly List<string> Reads = [];
        public object? GetData(string format, bool autoConvert) {
            Reads.Add(format);
            if (fail) throw new System.Runtime.InteropServices.ExternalException("Synthetic clipboard unavailable");
            if (Reads.Count <= delayedReads) return null;
            if (format == "PNG") return bytes;
            if (format == DataFormats.Bitmap && bitmap) {
                using var stream = new MemoryStream(Pixels(Color.CornflowerBlue));
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            throw new Exception("Unexpected clipboard read: " + format);
        }
        public bool GetDataPresent(string format, bool autoConvert) => format == "PNG" ? bytes != null || fail : format == DataFormats.Bitmap && bitmap;
        public object? GetData(string format) => GetData(format, true);
        public object? GetData(Type format) => throw new NotSupportedException();
        public bool GetDataPresent(string format) => GetDataPresent(format, true);
        public bool GetDataPresent(Type format) => false;
        public string[] GetFormats() => throw new NotSupportedException();
        public string[] GetFormats(bool autoConvert) => throw new NotSupportedException();
        public void SetData(string format, object? data, bool autoConvert) => throw new NotSupportedException();
        public void SetData(string format, object? data) => throw new NotSupportedException();
        public void SetData(Type format, object? data) => throw new NotSupportedException();
        public void SetData(object? data) => throw new NotSupportedException();
    }
    static byte[] Pixels(Color color)
    {
        using var pixels = new Bitmap(24, 16); using (var g = Graphics.FromImage(pixels)) g.Clear(color);
        using var stream = new MemoryStream(); pixels.Save(stream, ImageFormat.Png); return stream.ToArray();
    }
    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("clipboard: " + name, pass);
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "clipboard-fixture") };
        var store = new SettingsStore(Path.Combine(directory, "clipboard-settings.json")); store.Save(new() { ConversationId = chatId });
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "clipboard-user")));
        var games = new GameSessions(processes, Path.Combine(directory, "clipboard-game.json"));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "clipboard-service.json")), games: games, conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        controller.SetExperimentalTextRender(true);
        IDataObject? data = new ImageData(Pixels(Color.FromArgb(96, 240, 80, 20)));
        int reads = 0;
        var window = new ChatOverlay(controller, () => { reads++; return data; });
        // The full overlay controller supplies this connection in production.
        controller.SessionResourcesReleased += window.ReleaseSessionDraft;
        T? Field<T>(string name) => (T?)typeof(ChatOverlay).GetField(name, flags)!.GetValue(window);
        var composer = Field<ComposerText>("composer")!;
        try {
            Check("construction and ordinary render do not read clipboard", reads == 0);
            window.Show(); window.UpdateLayout();
            var send = Field<C.Button>("send")!;
            var emoji = Field<C.CheckBox>("experimentalText")!;
            var frame = (C.Border)send.Template.FindName("Frame", send);
            var track = (C.Border)emoji.Template.FindName("SwitchTrack", emoji);
            bool KeepsOrange() => emoji.IsChecked == true && frame.Opacity == 1 &&
                OverlayPaletteChecks.HasFoxItFill(frame.Background) && OverlayPaletteChecks.HasFoxItFill(track.Background);
            composer.Text = "Keep this text\nSecond line";
            bool renderBlockedDuringPaste = false;
            void ObservePreparation()
            {
                if (!controller.CanSend)
                    renderBlockedDuringPaste = KeepsOrange() && !send.IsEnabled && !emoji.IsEnabled &&
                        !controller.SetExperimentalTextRender(!controller.Settings.ExperimentalTextRender);
            }
            controller.Changed += ObservePreparation;
            try
            {
                Check("explicit image paste consumes Ctrl+V", window.TryPasteImage());
                await window.PasteOperation;
            }
            finally { controller.Changed -= ObservePreparation; }
            Check("Send and checked emoji keep their orange fill during and after image preparation",
                renderBlockedDuringPaste && send.IsEnabled && emoji.IsEnabled && KeepsOrange());
            var first = Field<ImageSelection>("attachment")!;
            using (var stream = new MemoryStream(first.Bytes)) using (var decoded = new Bitmap(stream))
                Check("a small paste stays PNG and preserves transparency", first.Source == "clipboard" && first.Mime == "image/png" &&
                    decoded.RawFormat.Guid == ImageFormat.Png.Guid && decoded.Size == new Size(24, 16) && decoded.GetPixel(0, 0).A == 96 && Field<C.Image>("attachmentImage")!.Source != null);
            Check("paste preserves text, sends nothing and reads only image content", composer.Text == "Keep this text\nSecond line" && browser.Sends == 0 && ((ImageData)data).Reads.SequenceEqual(["PNG"]));
            window.UpdateLayout(); await Task.Delay(80);
            var render = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            render.Render(window);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(render));
            using (var file = File.Create(Path.Combine(directory, "clipboard-preview-layout.png"))) encoder.Save(file);
            window.Hide();
            Check("hiding chat preserves the unsent attachment and comment", ReferenceEquals(first, Field<ImageSelection>("attachment")) && composer.Text.StartsWith("Keep"));
            await ClipboardHistoryChecks.RunAsync(window, composer, () => reads,
                () => Field<ImageSelection>("attachment"), Check);
            var delayed = new ImageData(Pixels(Color.Gold), delayedReads: 1);
            data = delayed;
            int beforeRetry = reads;
            window.TryPasteImage();
            data = new ImageData(Pixels(Color.Blue));
            await window.PasteOperation;
            using (var stream = new MemoryStream(Field<ImageSelection>("attachment")!.Bytes))
            using (var decoded = new Bitmap(stream))
                Check("delayed rendering retries the selected image without reopening the clipboard",
                    reads == beforeRetry + 1 && delayed.Reads.Count == 2 && decoded.GetPixel(0, 0).ToArgb() == Color.Gold.ToArgb());
            data = new ImageData(Pixels(Color.SeaGreen)); window.TryPasteImage(); await window.PasteOperation;
            var second = Field<ImageSelection>("attachment")!;
            Check("repeated paste replaces a single image with a unique receipt name", second.Name != first.Name && !ReferenceEquals(first, second) && composer.Text.StartsWith("Keep"));
            data = new ImageData(); composer.Select(5, 4);
            controller.SetPreparingComposerImage(true);
            Check("text-only paste is not handled or read by the image path", !window.TryPasteImage() && ((ImageData)data).Reads.Count == 0 && composer.SelectionStart == 5 && composer.SelectionLength == 4 && ReferenceEquals(second, Field<ImageSelection>("attachment")));
            controller.SetPreparingComposerImage(false);
            data = null; Check("empty clipboard leaves normal paste and draft alone", !window.TryPasteImage() && ReferenceEquals(second, Field<ImageSelection>("attachment")));
            data = new ImageData(fail: true); window.TryPasteImage(); await window.PasteOperation;
            Check("clipboard failure leaves existing image and text intact", ReferenceEquals(second, Field<ImageSelection>("attachment")) && composer.Text.StartsWith("Keep") && Field<C.TextBlock>("status")!.Text.Contains("Could not paste"));
            data = new ImageData([1, 2, 3]); window.TryPasteImage();
            Check("damaged image is rejected without replacing attachment", ReferenceEquals(second, Field<ImageSelection>("attachment")));
            var oversized = Pixels(Color.Blue); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(16, 4), 64000001);
            data = new ImageData(oversized); window.TryPasteImage();
            Check("oversized dimensions are rejected before decoding", ReferenceEquals(second, Field<ImageSelection>("attachment")) && Field<C.TextBlock>("status")!.Text.Contains("64 million"));
            data = new ImageData(bitmap: true); window.TryPasteImage(); await window.PasteOperation;
            using (var stream = new MemoryStream(Field<ImageSelection>("attachment")!.Bytes)) using (var decoded = new Bitmap(stream))
                Check("standard clipboard bitmap becomes an image without reading files", decoded.GetPixel(0, 0).ToArgb() == Color.CornflowerBlue.ToArgb() && ((ImageData)data).Reads.SequenceEqual([DataFormats.Bitmap]));
            await window.RemoveAttachmentAsync();
            Check("remove releases image and thumbnail but preserves comment", Field<ImageSelection>("attachment") == null && Field<C.Image>("attachmentImage")!.Source == null && composer.Text.StartsWith("Keep"));
            await window.SendComposerAsync();
            Check("removed image is absent from the next text-only send", browser.LastRequest?.ImageBytes == null && browser.Sends == 1);

            await ClipboardHistoryChecks.CheckUploadLimitAsync(window, composer, selected => data = selected,
                () => Field<ImageSelection>("attachment"), controller, Check);
            data = new ImageData(Pixels(Color.Orange));
            composer.Text = "Image with comment";
            byte[] payload = Field<ImageSelection>("attachment")!.Bytes;
            browser.Pause = true; browser.UploadReady = new TaskCompletionSource<bool>();
            var active = window.SendComposerAsync();
            Check("Send clears image and text immediately before upload acknowledgement", Field<ImageSelection>("attachment") == null && composer.Text.Length == 0 && controller.Busy && conversation.Pending?.ImageBytes != null);
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Next comment";
            var nextDraft = Field<ImageSelection>("attachment");
            Check("Send and checked emoji retain their fill throughout a pending upload", KeepsOrange() && !send.IsEnabled && !emoji.IsEnabled);
            Check("next image and text can be prepared while upload is still pending", nextDraft != null && !composer.IsReadOnly && !Field<C.Button>("send")!.IsEnabled);
            browser.UploadReady.TrySetResult(true);
            for (int i = 0; i < 100 && browser.Sends != 2; i++) await Task.Delay(10);
            Check("upload uses its frozen image/comment without touching the next draft", browser.LastRequest?.SubmittedText == "[Hoodwin | game=clipboard-fixture] Image with comment" && ReferenceEquals(browser.LastRequest.ImageBytes, payload) && ReferenceEquals(nextDraft, Field<ImageSelection>("attachment")) && composer.Text == "Next comment");
            Check("the fixture transport receives the compressed JPEG with matching MIME and extension",
                browser.LastRequest?.ImageMime == "image/jpeg" && browser.LastRequest.ImageName?.EndsWith(".jpg") == true &&
                browser.LastRequest.ImageBytes!.AsSpan().SequenceEqual(payload) && payload.Length <= controller.DraftImageBudget);
            await window.SendComposerAsync();
            Check("Send during streaming never queues another submission", browser.Sends == 2);
            browser.Release.TrySetResult(true); await active; browser.Pause = false; browser.UploadReady = null;
            Check("response completion preserves the next image and text", ReferenceEquals(nextDraft, Field<ImageSelection>("attachment")) && composer.Text == "Next comment");

            browser.FailPreparation = true; await window.SendComposerAsync();
            string failedName = conversation.Pending!.ImageName!;
            Check("pre-send failure retains a separate retry payload with an empty editable composer", conversation.Pending?.ImageBytes != null && Field<ImageSelection>("attachment") == null && conversation.Pending?.MayHaveSent == false && composer.Text.Length == 0 && !composer.IsReadOnly);
            data = new ImageData(Pixels(Color.Purple)); window.TryPasteImage(); await window.PasteOperation; composer.Text = "After failure";
            nextDraft = Field<ImageSelection>("attachment");
            Check("pasting after failure never replaces or discards the previous receipt", browser.Discards == 0 && conversation.Pending?.ImageName == failedName && nextDraft != null && nextDraft.Name != failedName);
            browser.FailPreparation = false;
            var callsBeforeReconnect = browser.UserCalls;
            var sendsBeforeReconnect = browser.Sends;
            await window.RetryComposerAsync();
            Check("Reconnect retires the unsent image without invoking the sender and preserves next text",
                browser.UserCalls == callsBeforeReconnect && browser.Sends == sendsBeforeReconnect && browser.Discards == 0 &&
                conversation.Pending == null && games.Current == null &&
                Field<ImageSelection>("attachment") == null && composer.Text == "After failure" && controller.LastRecoveryRecord != null);
            await controller.AttachAsync(processes.Process);
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "New explicitly submitted image";
            browser.Uncertain = true; await window.SendComposerAsync();
            string uncertainName = conversation.Pending!.ImageName!;
            int sends = browser.Sends;
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "After failure";
            await window.DiscardPreviousImageAsync(); await window.RemoveAttachmentAsync();
            Check("uncertain payload is protected while next attachment can be removed", conversation.Pending?.MayHaveSent == true && conversation.Pending.ImageName == uncertainName && Field<ImageSelection>("attachment") == null && composer.Text == "After failure" && browser.Sends == sends);
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Future text";
            nextDraft = Field<ImageSelection>("attachment");
            browser.Uncertain = false; callsBeforeReconnect = browser.UserCalls; await window.RetryComposerAsync();
            Check("Reconnect never reads or resends an uncertain image and releases game-scoped drafts",
                browser.UserCalls == callsBeforeReconnect && browser.Sends == sends && conversation.Pending == null && games.Current == null &&
                Field<ImageSelection>("attachment") == null && composer.Text == "Future text");

            await controller.AttachAsync(processes.Process);
            window.TryPasteImage(); await window.PasteOperation;
            browser.FailPreparation = true; await window.SendComposerAsync();
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Keep after removal";
            nextDraft = Field<ImageSelection>("attachment");
            await window.DiscardPreviousImageAsync(); browser.FailPreparation = false;
            Check("discard clears only the known-unsent previous receipt", conversation.Pending == null && ReferenceEquals(nextDraft, Field<ImageSelection>("attachment")) && composer.Text == "Keep after removal");
            controller.SetOverlay(false); controller.SetOverlay(true);
            Check("Overlay Off/On retains unsent attachment", Field<ImageSelection>("attachment") != null);

            await controller.ReconnectAsync();
            Check("attachment is ready for the failed-screenshot recovery test", await controller.AttachAsync(processes.Process));
            if (!window.IsVisible) window.Show();
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Region question";
            var returnedImage = Field<ImageSelection>("attachment");
            int safeSends = browser.Sends;
            browser.ReturnUnsentImage = true;
            await window.SendComposerAsync();
            for (int attempt = 0; attempt < 100 && !controller.CanSend; attempt++) await Task.Delay(20);
            Check($"known pre-send failure restores the caption and bytes and keeps the connection usable (ready={controller.GameReady}, canSend={controller.CanSend}, pending={conversation.Pending != null}, returned={Field<ImageSelection>("attachment") == returnedImage}, caption={composer.Text == "Region question"}, returnable={conversation.ReturnableImageId != null}, allowed={controller.CanReturnImageDraft}, visible={window.IsVisible}, scheduled={Field<string>("scheduledImageReturn") != null}, composerEmpty={composer.Text.Length == 0}, state={controller.State}, status={controller.Message})",
                browser.Sends == safeSends && conversation.Pending == null && Field<ImageSelection>("attachment") == returnedImage &&
                composer.Text == "Region question" && controller.CanSend);
            browser.ReturnUnsentImage = false;
            await window.SendComposerAsync();
            Check("only the explicit retry sends the restored screenshot", browser.Sends == safeSends + 1 &&
                browser.LastRequest?.Text == "Region question" && ReferenceEquals(browser.LastRequest.ImageBytes, returnedImage!.Bytes));

            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Older question";
            returnedImage = Field<ImageSelection>("attachment");
            browser.UploadReady = new();
            browser.ReturnUnsentImage = true;
            var rejected = window.SendComposerAsync();
            window.TryPasteImage(); await window.PasteOperation; composer.Text = "Newer draft";
            nextDraft = Field<ImageSelection>("attachment");
            browser.UploadReady.SetResult(true);
            await rejected;
            browser.UploadReady = null; browser.ReturnUnsentImage = false;
            Check("the returned image never replaces a newer draft", conversation.ReturnableImageId != null &&
                Field<ImageSelection>("attachment") == nextDraft && composer.Text == "Newer draft");
            await window.RemoveAttachmentAsync();
            composer.Text = "";
            for (int attempt = 0; attempt < 100 && !controller.CanSend; attempt++) await Task.Delay(20);
            Check("clearing the newer composer restores the previous screenshot and question", conversation.Pending == null &&
                Field<ImageSelection>("attachment") == returnedImage && composer.Text == "Older question" &&
                browser.Sends == safeSends + 1 && controller.CanSend);
            browser.ReturnUnsentImage = browser.FailDraftCleanup = true;
            await window.SendComposerAsync();
            for (int attempt = 0; attempt < 100 && !controller.CanSend; attempt++) await Task.Delay(20);
            Check("refused WebView cleanup does not lock the restored local screenshot",
                conversation.Pending == null && Field<ImageSelection>("attachment") == returnedImage &&
                composer.Text == "Older question" && controller.CanSend && browser.Sends == safeSends + 1 &&
                Field<C.TextBlock>("status")!.Text.Contains("Simulated browser cleanup refusal"));
            browser.ReturnUnsentImage = browser.FailDraftCleanup = false;
            composer.Text = "Keep after removal";
            await controller.CheckLostWindowAsync(processes.Process);
            Check("game detachment releases unsent image without clearing text", Field<ImageSelection>("attachment") == null && Field<C.Image>("attachmentImage")!.Source == null && composer.Text == "Keep after removal");
        } finally { controller.SessionResourcesReleased -= window.ReleaseSessionDraft; window.Close(); }
    }
}
