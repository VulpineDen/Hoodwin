using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class NovaForm : HoodwinForm
{
    const int InitialCommentHeight = 90;
    const int InitialStatusHeight = 52;
    const int AddressHeight = 25;
    const int InitialSelectionHeight = 35;
    const int CommandPollIntervalMs = 500;
    const int ForegroundSampleIntervalMs = 100;
    const int TimeoutCheckIntervalMs = 1000;
    const int CountdownTickIntervalMs = 1000;
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly TextBox reply = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    readonly TextBox comment = new() { Multiline = true, Height = InitialCommentHeight, Dock = DockStyle.Top, Text = "Опиши изображение и прочитай текст на нём." };
    readonly Label status = new() { AutoSize = false, Height = InitialStatusHeight, Dock = DockStyle.Top, Text = UiLanguage.Get("StartingBrowser") };
    readonly Label address = new() { AutoSize = false, Height = AddressHeight, Dock = DockStyle.Top };
    readonly Label selected = new() { AutoSize = false, Height = InitialSelectionHeight, Dock = DockStyle.Top, Text = UiLanguage.Get("NoImage") };
    readonly FlowLayoutPanel controls = new() { Dock = DockStyle.Fill, AutoSize = false, WrapContents = true, AutoScroll = true };
    readonly System.Windows.Forms.Timer commands = new() { Interval = CommandPollIntervalMs };
    readonly System.Windows.Forms.Timer focusTimer = new() { Interval = ForegroundSampleIntervalMs };
    readonly System.Windows.Forms.Timer timeoutTimer = new() { Interval = TimeoutCheckIntervalMs };
    readonly System.Windows.Forms.Timer delayed = new() { Interval = CountdownTickIntervalMs };
    string target = "", imagePath = "";
    ImageSelection? clipboardImage, delayedImage;
    string delayedText = "", delayedTarget = "", attachmentSource = "none";
    bool busy, commandBusy, focusSeen;
    string testId = "";
    string operation = "send", anchorMessageId = "";
    DateTime started;
    int ticks;
    long updateCount;
    readonly bool startMinimized;
    protected override bool ShowWithoutActivation => startMinimized;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    bool OwnForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        return pid == Environment.ProcessId;
    }
    readonly HoodwinProfile profile;
    string PrivateDir => profile.ManualTransport;
    string EvidenceDir => Path.Combine(PrivateDir, "transport-evidence");
    string CommandDir => Path.Combine(PrivateDir, "commands");
    static string Json(object? value) => JsonSerializer.Serialize(value);
    void Log(string name, object? data = null)
    {
        ManualTransportLog.Append(EvidenceDir, new { utc = DateTime.UtcNow, name, testId, data });
    }
    Button Button(string text, EventHandler action)
    {
        const int ButtonMargin = 4;
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(ButtonMargin) };
        b.Click += action; controls.Controls.Add(b); return b;
    }
    public NovaForm(HoodwinProfile profile, bool minimized)
    {
        this.profile = profile;
        var initialWindowSize = new Size(1350, 900);
        var minimumWindowSize = new Size(1000, 650);
        const int CompanionWidth = 540;
        const int CompanionPadding = 10;
        const int StatusRowHeight = 60;
        const int ControlsRowHeight = 240;
        const int SelectionRowHeight = 40;
        const int CommentRowHeight = 100;
        const int SendDelaySeconds = 10;
        const int HostTimeoutSeconds = 240;
        startMinimized = minimized;
        Text = "Hoodwin — " + UiLanguage.Get("TransportTitle");
        Width = initialWindowSize.Width; Height = initialWindowSize.Height; MinimumSize = minimumWindowSize;
        // A fixed companion column has no splitter-distance invariant when minimized.
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CompanionWidth));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var browserPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var companionPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(CompanionPadding) };
        browserPanel.Controls.Add(web); browserPanel.Controls.Add(address);
        shell.Controls.Add(browserPanel, 0, 0); shell.Controls.Add(companionPanel, 1, 0);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StatusRowHeight));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlsRowHeight));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, SelectionRowHeight));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, CommentRowHeight));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        status.Dock = selected.Dock = comment.Dock = DockStyle.Fill;
        layout.Controls.Add(status, 0, 0); layout.Controls.Add(controls, 0, 1);
        layout.Controls.Add(selected, 0, 2); layout.Controls.Add(comment, 0, 3); layout.Controls.Add(reply, 0, 4);
        companionPanel.Controls.Add(layout);
        Controls.Add(shell);
        if (minimized) WindowState = FormWindowState.Minimized;
        Button(UiLanguage.Get("OpenTarget"), (_, _) => { if (!busy) web.CoreWebView2?.Navigate("https://chatgpt.com/c/" + target); });
        Button(UiLanguage.Get("UseOpenChat"), (_, _) => {
            if (busy || web.Source == null || web.Source.Host != "chatgpt.com") return;
            var parts = web.Source.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0] == "c" && Guid.TryParse(parts[1], out _)) {
                target = parts[1]; status.Text = UiLanguage.Format("ChosenChat", target); Log("target_selected", new { target });
            }
        });
        Button(UiLanguage.Get("ChooseImage"), (_, _) => {
            if (busy) return;
            using var picker = new OpenFileDialog { Filter = UiLanguage.Get("Image") + "|*.png;*.jpg;*.jpeg;*.webp", Multiselect = false };
            if (picker.ShowDialog(this) == DialogResult.OK) { delayed.Stop(); clipboardImage = null; imagePath = picker.FileName; selected.Text = Path.GetFileName(imagePath); }
        });
        Button(UiLanguage.Get("Clipboard"), (_, _) => { if (busy) return; try { SelectClipboard(); } catch(Exception ex) { Fail(ex); } });
        Button(UiLanguage.Get("RemoveImage"), (_, _) => { if (!busy) ClearImage(); });
        Button(UiLanguage.Get("Send"), async (_, _) => {
            if (busy) return;
            try { delayed.Stop(); await SendSafe(CurrentImage(), comment.Text); } catch(Exception ex) { Fail(ex); }
        });
        Button(UiLanguage.Format("DelaySend", SendDelaySeconds), (_, _) => {
            if (busy) return;
            try {
                if (string.IsNullOrWhiteSpace(comment.Text)) throw new InvalidOperationException(UiLanguage.Get("EnterMessage"));
                delayedImage = CurrentImage(); delayedText = comment.Text; delayedTarget = target;
                ticks = SendDelaySeconds; delayed.Start(); status.Text = UiLanguage.Format("DelayHint", SendDelaySeconds);
            } catch(Exception ex) { Fail(ex); }
        });
        Button(UiLanguage.Get("CancelTimer"), (_, _) => { delayed.Stop(); status.Text = UiLanguage.Get("TimerOff"); });
        Button(UiLanguage.Get("CheckPage"), async (_, _) => {
            try { status.Text = await Probe(); } catch (Exception ex) { Fail(ex); }
        });
        delayed.Tick += async (_, _) => { if (--ticks <= 0) { delayed.Stop(); if(target != delayedTarget) {status.Text=UiLanguage.Get("TargetChanged");return;} var image=delayedImage; delayedImage=null; await SendSafe(image, delayedText); } };
        focusTimer.Tick += (_, _) => { if (busy) focusSeen |= OwnForeground(); };
        timeoutTimer.Tick += (_, _) => { if (busy && (DateTime.UtcNow - started).TotalSeconds > HostTimeoutSeconds) Finish(testId, "timeout", UiLanguage.Get("TimedOutNoResend")); };
        commands.Tick += async (_, _) => await ReadCommand();
    }
    internal void StartTransport()
    {
        Shown += async (_, _) => await Initialize();
        FormClosing += (_, _) => { Log("closed", new { busy }); };
    }
    async Task Initialize()
    {
        try {
            Directory.CreateDirectory(CommandDir);
            var env = await CoreWebView2Environment.CreateAsync(null, profile.Browser);
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            web.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            web.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            web.CoreWebView2.NavigationStarting += (_, e) => {
                if (busy) { e.Cancel = true; Finish(testId, "navigation_blocked", UiLanguage.Get("NavigationStopped")); }
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https") e.Cancel = true;
            };
            web.CoreWebView2.SourceChanged += (_, _) => {
                if (Uri.TryCreate(web.CoreWebView2.Source, UriKind.Absolute, out var uri)) address.Text = uri.GetLeftPart(UriPartial.Path);
            };
            web.CoreWebView2.NavigationCompleted += (_, e) => {
                status.Text = e.IsSuccess ? UiLanguage.Get("ManualChatGpt") : UiLanguage.Format("PageLoadError", e.WebErrorStatus);
                Log("navigation", new { success = e.IsSuccess, error = e.WebErrorStatus.ToString(), host = web.Source?.Host });
            };
            web.CoreWebView2.NewWindowRequested += (_, e) => {
                e.Handled = true;
                // Sign-in stays in the isolated browser profile; no external cookie copying.
                if (!busy && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme == "https") web.CoreWebView2.Navigate(e.Uri);
            };
            web.CoreWebView2.WebMessageReceived += OnMessage;
            web.CoreWebView2.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; };
            commands.Start();
            Log("initialized", new { runtime = env.BrowserVersionString, pid = Environment.ProcessId, target });
            web.CoreWebView2.Navigate("https://chatgpt.com/");
        } catch (Exception ex) { Fail(ex); }
    }
    void Fail(Exception ex) { status.Text = ex.GetType().Name + ": " + UiMessage.From(ex); Log("error", new { type = ex.GetType().Name }); }
    bool AtTarget() => web.Source?.Scheme == "https" && web.Source.Host == "chatgpt.com" && web.Source.AbsolutePath.TrimEnd('/') == "/c/" + target;
    async Task<string> Probe()
    {
        if (web.CoreWebView2 == null) return UiLanguage.Get("BrowserNotReady");
        if (web.Source?.Host != "chatgpt.com") return Json(new { host = web.Source?.Host, authPage = true });
        return await web.CoreWebView2.ExecuteScriptAsync(BrowserScripts.InspectPage);
    }
    ImageSelection? CurrentImage() => clipboardImage ?? (string.IsNullOrEmpty(imagePath) ? null : ManualTransportImage.FromFile(imagePath));
    void ClearImage()
    {
        delayed.Stop(); delayedImage = null; clipboardImage = null; imagePath = "";
        selected.Text = UiLanguage.Get("TextOnly");
    }
    void SelectClipboard()
    {
        var image = ManualTransportImage.FromClipboard();
        delayed.Stop(); delayedImage = null; imagePath = ""; clipboardImage = image;
        const int BytesPerKiB = 1024;
        selected.Text = UiLanguage.Format("ClipboardSize", image.Bytes.Length / BytesPerKiB);
        status.Text = UiLanguage.Get("AddCaption");
    }
    async Task SendSafe(ImageSelection? image, string text)
    {
        try { await Send(image, text); } catch (Exception ex) { if (!busy) Fail(ex); }
    }
    bool Owns(string id) => busy && testId == id;
    async Task<string> StartOperation(string kind, string messageId, string source, Func<string, Task> dispatch)
    {
        if (busy) throw new InvalidOperationException(UiLanguage.Get("OperationRunning"));
        string id = Guid.NewGuid().ToString("N");
        operation = kind; anchorMessageId = messageId; testId = id; attachmentSource = source; updateCount = 0;
        started = DateTime.UtcNow; busy = true; focusSeen = OwnForeground(); focusTimer.Start(); timeoutTimer.Start();
        try {
            await web.CoreWebView2.ExecuteScriptAsync(BrowserScripts.Chat);
            if (!Owns(id)) throw new InvalidOperationException(UiLanguage.Get("WaitTarget"));
            await dispatch(id);
            return id;
        } catch (Exception ex) { Finish(id, "error", ex.Message); throw; }
    }
    Task<string> Recover(string messageId)
    {
        if (!AtTarget()) throw new InvalidOperationException(UiLanguage.Get("WaitTarget"));
        return StartOperation("recover", messageId, "none", async id => {
            Log("recovery_started", new { target, messageId });
            string result = await web.CoreWebView2.ExecuteScriptAsync("window.__novaWebViewPoc.recover(" + Json(new { id, target, messageId }) + ")");
            using var parsed = JsonDocument.Parse(result);
            if (!parsed.RootElement.GetProperty("accepted").GetBoolean()) { Finish(id, "recovery_unavailable", UiLanguage.Get("NoReplyPage")); throw new InvalidOperationException(result); }
        });
    }
    Task<string> Send(ImageSelection? image, string text)
    {
        if (!AtTarget()) throw new InvalidOperationException(UiLanguage.Get("TargetMustOpen"));
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException(UiLanguage.Get("EnterMessage"));
        return StartOperation("send", "", image?.Source ?? "none", async id => {
            reply.Clear();
            Log("test_started", new { target, bytes = image?.Bytes.Length ?? 0, mime = image?.Mime, source = attachmentSource, temporaryImageFileCreated = false, ownForeground = focusSeen, minimized = WindowState == FormWindowState.Minimized });
            var payload = new { id, target, text, name = image?.Name, mime = image?.Mime, data = image == null ? null : Convert.ToBase64String(image.Bytes) };
            string result = await web.CoreWebView2.ExecuteScriptAsync("window.__novaWebViewPoc.start(" + Json(payload) + ")");
            using var parsed = JsonDocument.Parse(result);
            if (!parsed.RootElement.TryGetProperty("accepted", out var accept) || !accept.GetBoolean()) throw new InvalidOperationException(UiLanguage.Format("PageRejected", result));
            if (Owns(id)) status.Text = image == null ? UiLanguage.Get("Sending") : UiLanguage.Get("WaitUpload");
        });
    }
    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!busy || !AtTarget() || !Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.Host != "chatgpt.com" || source.AbsolutePath.TrimEnd('/') != "/c/" + target) return;
        try {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            if (!m.TryGetProperty("nova", out var n) || n.GetString() is not { } id || !Owns(id)) return;
            string kind = m.GetProperty("kind").GetString() ?? "";
            if (kind == "anchor") {
                anchorMessageId = m.GetProperty("messageId").GetString() ?? "";
                Log("message_anchor", new { messageId = anchorMessageId, exactTextMatch = m.GetProperty("exactTextMatch").GetBoolean(), normalizedTextMatch = m.GetProperty("normalizedTextMatch").GetBoolean() });
            } else if (kind == "reply") {
                reply.Text = m.GetProperty("text").GetString() ?? "";
                updateCount++;
                if (updateCount == 1) Log("first_reply", new { elapsedMs = (DateTime.UtcNow - started).TotalMilliseconds });
                status.Text = UiLanguage.Format("ReplyUpdates", updateCount);
            } else if (kind == "complete") Finish(id, "complete", UiLanguage.Get("ReplyReceived"));
            else if (kind == "error") Finish(id, "page_error", m.GetProperty("reason").GetString() ?? UiLanguage.Get("PageError"));
            else if (kind == "phase") { string phase = m.GetProperty("phase").GetString() ?? ""; if (phase is "PhaseRecovered" or "PhaseSend" or "PhaseInChat" or "PhaseImage" or "PhaseText") status.Text = UiLanguage.Get(phase); Log("phase", new { phase, elapsedMs = (DateTime.UtcNow - started).TotalMilliseconds }); }
        } catch (JsonException) { }
    }
    void Finish(string id, string result, string message)
    {
        if (!Owns(id)) return;
        busy = false; focusTimer.Stop(); timeoutTimer.Stop();
        _ = web.CoreWebView2.ExecuteScriptAsync("window.__novaWebViewPoc?.cancel?.(" + Json(testId) + ")");
        status.Text = message + " " + UiLanguage.Get(focusSeen ? "FocusSeen" : "NoFocus");
        var summary = new { testId, operation, attachmentSource, anchorMessageId, result, target, elapsedMs = (DateTime.UtcNow - started).TotalMilliseconds, updates = updateCount, replyChars = reply.Text.Length, novaForegroundObserved = focusSeen, minimizedAtEnd = WindowState == FormWindowState.Minimized };
        Log("test_finished", summary);
        File.WriteAllText(Path.Combine(EvidenceDir, "last-result.json"), Json(summary));
        // Only the answer produced after this explicit send, never prior history or credentials.
        File.WriteAllText(Path.Combine(PrivateDir, "last-reply.txt"), reply.Text);
    }
    async Task ReadCommand()
    {
        if (commandBusy) return;
        string path = Path.Combine(CommandDir, "request.json");
        if (!File.Exists(path)) return;
        commandBusy = true;
        try {
            string raw = File.ReadAllText(path); File.Delete(path);
            using var document = JsonDocument.Parse(raw); var q = document.RootElement;
            string op = q.GetProperty("op").GetString() ?? "";
            object result;
            if (op == "probe") result = new { ok = true, probe = await Probe(), busy, target, ownForeground = OwnForeground(), minimized = WindowState == FormWindowState.Minimized };
            else if (op == "recover") { var id = await Recover(q.GetProperty("messageId").GetString()!); result = new { ok = true, testId = id }; }
            else if (op == "panel") result = new { ok = true, busy, operation, anchorMessageId, replyChars = reply.Text.Length, updates = updateCount, panelVisible = reply.Visible, minimized = WindowState == FormWindowState.Minimized, clientSize = new { ClientSize.Width, ClientSize.Height }, replyBounds = new { reply.Left, reply.Top, reply.Width, reply.Height } };
            else if (op == "send") {
                // No arbitrary script endpoint: only this PoC's explicit image-and-comment action.
                string? file = q.TryGetProperty("file", out var f) ? f.GetString() : null;
                var id = await Send(string.IsNullOrWhiteSpace(file) ? null : ManualTransportImage.FromFile(file), q.GetProperty("comment").GetString()!);
                result = new { ok = true, testId = id };
            } else if (op == "send_clipboard") {
                if(busy) throw new InvalidOperationException(UiLanguage.Get("OperationRunning"));
                SelectClipboard();
                var id = await Send(CurrentImage(), q.GetProperty("comment").GetString()!);
                result = new { ok = true, testId = id, source = "clipboard", temporaryImageFileCreated = false };
            } else if (op == "clear_image") {
                if(busy) throw new InvalidOperationException(UiLanguage.Get("OperationRunning"));
                ClearImage(); result = new { ok = true, imageSelected = false };
            } else result = new { ok = false, error = "Unknown operation" };
            File.WriteAllText(Path.Combine(CommandDir, "response.json"), Json(result));
        } catch (Exception ex) {
            File.WriteAllText(Path.Combine(CommandDir, "response.json"), Json(new { ok = false, error = ex.GetType().Name, message = ex.Message }));
        } finally { commandBusy = false; }
    }
}
