using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Math.EC.Rfc8032;

// Protocol-v4 peer on an ephemeral loopback port. Its session store outlives each client socket.
internal sealed class OpenClawFixture : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stopping = new();
    public readonly Dictionary<(string, string), string> Sessions = new() { [("alpha", "global")] = "physical-a", [("beta", "global")] = "physical-b" };
    readonly Dictionary<(string, string), string?> efforts = new() { [("beta", "global")] = "low" };
    public readonly List<(string Method, JsonElement Args, int Bytes)> Calls = [];
    public readonly List<string> Faults = [];
    string? lastRunningSubmission;
    public Func<string, Task>? BeforeReply;
    public Task? HoldHandshakeReply;
    public Task? HoldStreamReset, HoldStreamFinal;
    public string StreamReply = "Owned answer";
    public string Mode = "";
    public const string MediaPath = "/workspace/media/inbound/region 1 & 2.png";
    public byte[] Image = [];
    public int ImageReads;
    public int FrameLimit = 6400, ImageLimit = 2200, Signatures, ReturningDevices;
    public Uri Url { get; }
    public int Count(string method) => Calls.Count(x => x.Method == method);
    public OpenClawFixture()
    {
        listener.Start();
        Url = new($"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/claw");
        _ = AcceptAsync();
    }
    async Task AcceptAsync()
    {
        try { while (!stopping.IsCancellationRequested) _ = ServeAsync(await listener.AcceptTcpClientAsync(stopping.Token)); }
        catch (Exception) when (stopping.IsCancellationRequested) { }
    }
    async Task ServeAsync(TcpClient client)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var headers = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            var requestLine = (await headers.ReadLineAsync())?.Split(' ');
            var target = requestLine?.ElementAtOrDefault(1);
            string? line, key = null, auth = null;
            while ((line = await headers.ReadLineAsync()) is { Length: > 0 })
            {
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)) key = line.Split(':')[1].Trim();
                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) auth = line.Split(':')[1].Trim();
            }
            if (key == null)
            {
                var address = new Uri(Url, target);
                var query = System.Web.HttpUtility.ParseQueryString(address.Query);
                if (requestLine?[0] != "GET" || query["allow"] != null) throw new InvalidOperationException("Media inspection must be read-only.");
                bool scoped = address.AbsolutePath == "/claw/__openclaw__/assistant-media" && query["sessionKey"] == "global" &&
                    query["agentId"] == "beta" && query["messageId"] == "assistant-entry" && auth == "Bearer fixture-grant";
                bool path = scoped && query["source"] == MediaPath;
                bool ticket = address.PathAndQuery == "/claw/api/chat/media/outgoing/global/test/full?mediaTicket=fixture" && auth == null;
                ImageReads++;
                var data = path || ticket ? Image : Array.Empty<byte>();
                var status = path || ticket ? "200 OK" : "404 Not Found";
                var contentType = "image/png";
                if (scoped && query["meta"] == "1" && query["source"] is "/outside.png" or "/missing.png")
                {
                    bool outside = query["source"] == "/outside.png";
                    data = JsonSerializer.SerializeToUtf8Bytes(new { available = false, code = outside ? "outside-allowed-folders" : "file-not-found",
                        reason = outside ? "Outside allowed folders" : "File not found in this session", canAllow = outside });
                    status = "200 OK";
                    contentType = "application/json";
                }
                if (scoped && query["source"] == "/private.png")
                {
                    status = "403 Forbidden";
                    contentType = "application/json";
                    data = JsonSerializer.SerializeToUtf8Bytes(new { error = new { message = "Access denied for this session" } });
                }
                if (scoped && query["source"] == "/opaque.png")
                {
                    contentType = "application/json";
                    data = Encoding.UTF8.GetBytes(new string('x', 8192));
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(data);
                return;
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(30));
            await ExchangeAsync(ws);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) { }
        catch (Exception ex) { Faults.Add(ex.Message); }
    }
    static byte[] Decode(string input) => Convert.FromBase64String(input.Replace('-', '+').Replace('_', '/').PadRight((input.Length + 3) / 4 * 4, '='));
    async Task ExchangeAsync(WebSocket ws)
    {
        var nonce = Guid.NewGuid().ToString("N");
        const long timestamp = 123456789;
        int seq = 0;
        Func<Task>? afterDescription = null;
        Task Write(object value) => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(value).AsMemory(), WebSocketMessageType.Text, true, stopping.Token).AsTask();
        Task Event(string name, object payload) => Write(new { type = "event", @event = name, seq = ++seq, payload });
        await Event("connect.challenge", new { nonce, ts = timestamp });
        while (!stopping.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            var block = new byte[8192];
            WebSocketReceiveResult part;
            do
            {
                part = await ws.ReceiveAsync(new ArraySegment<byte>(block), stopping.Token);
                if (part.MessageType != WebSocketMessageType.Text) return;
                message.Write(block, 0, part.Count);
            } while (!part.EndOfMessage);
            using var doc = JsonDocument.Parse(message.ToArray());
            var frame = doc.RootElement;
            var id = frame.Field("id")!;
            var p = frame.GetProperty("params");
            var method = frame.Field("method")!;
            Calls.Add((method, p.Clone(), (int)message.Length));
            if (BeforeReply != null) await BeforeReply(method).WaitAsync(stopping.Token);
            var agent = p.Field("agentId") ?? "";
            var key = p.Field("key") ?? p.Field("sessionKey") ?? "";
            Task Result(object payload) => Write(new { type = "res", id, ok = true, payload });
            Task Refuse(string code, string? detail = null) =>
                Write(new { type = "res", id, ok = false, error = new { code, details = detail == null ? null : new { code = detail } } });
            object[] Levels(params string[] ids) => Mode == "no-reasoning" ? [] : ids.Select(id => (object)new { id, label = id.ToUpperInvariant() }).ToArray();
            object Row(string k) => new { key = k, agentId = agent, sessionId = Sessions[(agent,k)], displayName = "Same title",
                model = "fixture", modelProvider = "test", thinkingLevels = Levels("low", "high", "session-only"),
                thinkingLevel = efforts.GetValueOrDefault((agent,k)), thinkingDefault = "low" };
            switch (method)
            {
                case "connect":
                    var device = p.Member("device");
                    var pub = Decode(device.Field("publicKey")!);
                    var deviceId = Convert.ToHexStringLower(SHA256.HashData(pub));
                    var auth = p.Member("auth");
                    var signed = Encoding.UTF8.GetBytes($"v3|{deviceId}|gateway-client|ui|operator|operator.read,operator.write|{timestamp}|{auth.Field("token") ?? auth.Field("deviceToken")}|{nonce}|win32|");
                    if (deviceId != device.Field("id") || !Ed25519.Verify(Decode(device.Field("signature")!), 0, pub, 0, signed, 0, signed.Length))
                        throw new InvalidDataException("Invalid fixture challenge signature.");
                    Signatures++;
                    if (auth.Field("deviceToken") == "fixture-grant") ReturningDevices++;
                    if (Mode == "needs-pair") { await Refuse("NOT_PAIRED"); break; }
                    if (Mode == "denied") { await Refuse("UNAUTHORIZED", "AUTH_TOKEN_MISSING"); break; }
                    string[] methods = ["agents.list","sessions.list","sessions.describe","sessions.messages.subscribe","sessions.create","models.list","artifacts.download","sessions.patch","chat.send","chat.abort"];
                    string[] scopes = Mode switch { "read-only" => ["operator.read"], "session-writer" => ["operator.read", "operator.sessions.write"], _ => ["operator.read", "operator.write"] };
                    await Result(new { type = "hello-ok", protocol = 4, features = new { methods = methods.Where(m =>
                        (Mode != "no-create" || m != "sessions.create") && (Mode != "no-edit" || m != "sessions.patch")),
                        events = new[] { "chat","session.message" }, capabilities = Mode == "no-custody" ? Array.Empty<string>() : ["chat-input-custody-v1"] },
                        auth = new { role = "operator", scopes, deviceToken = Mode == "no-device-grant" ? null : "fixture-grant" },
                        policy = new { maxPayload = FrameLimit, attachments = new { maxBytes = ImageLimit, maxImageBytes = ImageLimit } } });
                    break;
                case "agents.list":
                    await Result(new { selectionRequired = true, agents = (Mode == "no-agents" ? Array.Empty<string>() : Mode == "one-agent" ? ["alpha"] : new[] { "alpha","beta","gamma","delta" }).Select(id => new { id, name = id, thinkingLevels = Levels("low", "high"), thinkingDefault = "low" }) }); break;
                case "sessions.list":
                    if (Mode == "limited-list" && agent == "beta") { await Refuse("FORBIDDEN"); break; }
                    await Result(new { sessions = Sessions.Keys.Where(k => k.Item1 == agent).Select(k => Row(k.Item2)), hasMore = false }); break;
                case "sessions.describe":
                    if (Mode == "compete-before-abort")
                        await Event("session.message", new { sessionKey = key, agentId = agent, runId = "executing-" + lastRunningSubmission,
                            message = new { role = "user", idempotencyKey = "another-client:user" } });
                    await Result(new { session = Sessions.ContainsKey((agent,key)) ? Row(key) : null });
                    if (afterDescription is { } finish)
                    {
                        afterDescription = null;
                        await finish();
                    }
                    break;
                case "sessions.messages.subscribe": await Result(new { subscribed = true, key, agentId = agent }); break;
                case "artifacts.download":
                    var artifactId = p.Field("artifactId");
                    if (p.Field("sessionKey") != "global" || agent != "beta" || p.Field("messageRole") != "assistant" ||
                        !(artifactId == "fixture-image" || Mode == "gallery-image" && artifactId?.StartsWith("gallery-") == true))
                    { await Refuse("INVALID_REQUEST"); break; }
                    await Result(new { artifact = new { id = artifactId, type = "image", sessionKey = "global" },
                        url = "/api/chat/media/outgoing/global/test/full?mediaTicket=fixture" });
                    break;
                case "sessions.patch":
                    if (p.Field("expectedSessionId") != Sessions[(agent,key)]) { await Refuse("INVALID_REQUEST"); break; }
                    efforts[(agent,key)] = p.Field("thinkingLevel"); await Result(new { ok = true }); break;
                case "sessions.create":
                    if (Mode == "deny-create") { await Refuse("FORBIDDEN"); break; }
                    key = "agent:" + agent + ":" + Guid.NewGuid();
                    var created = Sessions[(agent,key)] = Guid.NewGuid().ToString();
                    efforts[(agent,key)] = p.Field("thinkingLevel");
                    if (Mode == "lost-create") { ws.Abort(); return; }
                    if (Mode == "partial-create") { await Result(new { key }); break; }
                    await Result(new { ok = true, key, sessionId = created }); break;
                case "chat.abort": await Result(new { ok = true, aborted = true, runIds = new[] { p.Field("runId") } }); break;
                case "chat.send":
                    var sid = Sessions[(agent,key)];
                    if (p.Field("sessionId") != sid || p.Field("queueMode") != "followup" || p.Member("deliver").ValueKind != JsonValueKind.False) { await Refuse("INVALID_REQUEST"); break; }
                    string submission = p.Field("idempotencyKey")!, body = p.Field("message")!;
                    bool intro = body.StartsWith("This chat is dedicated"), service = body.StartsWith("[Hoodwin service");
                    if (Mode is "rotate-on-send" or "rotate-first-handshake") Sessions[(agent,key)] = Mode;
                    if (Mode == "lost-send") { ws.Abort(); return; }
                    if (Mode == "unacknowledged") break;
                    string execution = Mode is "queue" or "running" ? "executing-" + submission : submission;
                    Task User(string owner, string input) => Event("session.message", new { sessionKey = key, agentId = agent, runId = owner, session = Row(key),
                        message = new { role = "user", __openclaw = new { idempotencyKey = input + ":user", runId = owner } } });
                    await Event("chat", new { runId = "foreign", sessionKey = key, agentId = agent, state = "delta", deltaText = "foreign" });
                    if (Mode == "conflicting-projection")
                    {
                        await Result(new { runId = submission, status = "started" });
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "final",
                            message = new { role = "assistant", content = "Unrelated reply", __openclaw = new { runId = "another-execution" } } });
                        break;
                    }
                    if (Mode != "queued-only") await User(execution, submission);
                    if (body.EndsWith("] hello") && Mode == "queue")
                    {
                        Task Activity(string route, string run, string stream, object data) =>
                            Event(route, new { runId = run, agentId = agent, sessionKey = key, sessionId = sid, stream, data });
                        await Activity("session.tool", "foreign", "tool", new { phase = "start", toolCallId = "foreign", name = "exec" });
                        await Activity("agent", execution, "thinking", new { delta = "private reasoning" });
                        foreach (var tool in new[] { "web_search", "image_generate", "edit", "exec" })
                            await Activity(tool == "web_search" ? "agent" : "session.tool", execution, "tool",
                                new { phase = "start", toolCallId = tool, name = tool });
                        await Activity("agent", execution, "thinking", new { phase = "persisted", delta = "old reasoning" });
                        await Activity("session.tool", execution, "tool", new { phase = "result", toolCallId = "web_search", name = "web_search" });
                    }
                    await Result(new { runId = submission, status = "started" });
                    if (service && HoldHandshakeReply is { } heldReply)
                    {
                        // The client describes the session again after submission before it can observe a reply.
                        var heldAnswer = HandshakeFixture.Reply(Mode, submission, "Fixture Claw");
                        afterDescription = async () =>
                        {
                            await heldReply.WaitAsync(stopping.Token);
                            await FinishReplyAsync(heldAnswer);
                        };
                        break;
                    }
                    if (!service && !intro && Mode is "stream-reset" or "stream-reset-empty-final" or "stream-reset-new-text")
                    {
                        string mode = Mode;
                        afterDescription = () => StreamWithResetAsync(mode);
                        break;
                    }
                    if (Mode == "queued-only") break;
                    if (!service && !intro && Mode.EndsWith("-image"))
                    {
                        var caption = new { type = "text", text = "BitCraft region\nMEDIA:\"" + MediaPath + "\"" };
                        var managed = new { type = "image", artifactId = "fixture-image" };
                        object[] blocks = Mode switch {
                            "inline-image" => [new { type = "input_image", image_url = "data:image/png;base64," + Convert.ToBase64String(Image) }],
                            "managed-image" => [caption, managed, managed],
                            "gallery-image" => Enumerable.Range(0, 12).Select(n => new { type = "image", artifactId = $"gallery-{n}" }).ToArray(),
                            "folder-errors-image" => [new { type = "text", text = "Pictures\nMEDIA:/outside.png\nMEDIA:/missing.png\nMEDIA:/private.png\nMEDIA:/opaque.png\nMEDIA:\"" + MediaPath + "\"" }],
                            "attachment-errors-image" => [
                                new { type = "attachment_error", attachment = new { code = "invalid-reference", kind = "document", label = "Media not attached" } },
                                new { type = "attachment_error", attachment = new { code = "file-not-found", kind = "image", label = "First PNG" } },
                                new { type = "attachment_error", attachment = new { code = "file-not-found", kind = "image", label = "Second PNG" } },
                                managed],
                            "denied-image" => [new { type = "text", text = "Caption\nMEDIA:/unavailable.png" }],
                            _ => [caption]
                        };
                        await Event("session.message", new { runId = "foreign", sessionKey = key, agentId = agent,
                            message = new { role = "assistant", content = new[] { managed } } });
                        await Event("session.message", new { runId = execution, sessionKey = key, agentId = agent, messageId = "assistant-entry",
                            message = new { role = "assistant", content = blocks } });
                        var finalCaption = Mode == "caption-final-image" ? new { role = "assistant", content = "Updated caption" } : null;
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "final", message = finalCaption });
                        break;
                    }
                    if (!service && !intro)
                    {
                        var delta = new { runId = execution, sessionKey = key, agentId = agent, state = "delta", deltaText = "Owned" };
                        await Event("chat", delta);
                        await Write(new { type = "event", @event = "chat", seq, payload = delta });
                    }
                    if (Mode == "running") { lastRunningSubmission = submission; break; }
                    if (Mode == "late") await Event("chat", new { runId = lastRunningSubmission, sessionKey = key, agentId = "beta", state = "final", message = new { role = "assistant", content = "Late reply" } });
                    if (Mode == "mixed") { await User(execution, "other-client"); break; }
                    string answer = service ? HandshakeFixture.Reply(Mode, submission, "Fixture Claw") : intro ? "OK" : "Owned answer";
                    await FinishReplyAsync(answer);
                    break;

                    async Task FinishReplyAsync(string text)
                    {
                        await CommitAssistantAsync(text);
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "final", message = new { role = "assistant", content = Array.Empty<string>() } });
                    }

                    Task CommitAssistantAsync(string text)
                    {
                        var assistant = new { role = "assistant", content = new[] { new { type = "text", text } }, __openclaw = new { runId = execution } };
                        return Event("session.message", new { runId = execution, sessionKey = key, agentId = agent, session = Row(key), message = assistant });
                    }

                    async Task StreamWithResetAsync(string mode)
                    {
                        string text = StreamReply;
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "delta", deltaText = text });
                        await CommitAssistantAsync(text);
                        if (HoldStreamReset is { } reset) await reset.WaitAsync(stopping.Token);
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "delta", replace = true,
                            deltaText = "", message = new { role = "assistant", content = "" } });
                        if (HoldStreamFinal is { } final) await final.WaitAsync(stopping.Token);
                        if (mode == "stream-reset-new-text")
                        {
                            await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "delta", deltaText = "New" });
                            await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "delta", deltaText = " answer" });
                        }
                        await Event("chat", new { runId = submission, sessionKey = key, agentId = agent, state = "final",
                            message = mode == "stream-reset" ? new { role = "assistant", content = text } : null });
                    }
                default: Faults.Add("Unexpected RPC " + method); await Refuse("INVALID_REQUEST"); break;
            }
        }
    }
    public void Dispose() { stopping.Cancel(); listener.Stop(); }
}
