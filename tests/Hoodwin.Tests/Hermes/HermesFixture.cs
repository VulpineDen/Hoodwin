using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

// Both origins end on this listener. The HTTPS client pins only the fixture's ephemeral certificate.
internal sealed class HermesFixture : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stopping = new();
    readonly X509Certificate2? certificate;
    readonly bool tls;
    readonly HashSet<string> tickets = [];
    readonly Dictionary<(string Profile, string Session), string> efforts = [];
    readonly Dictionary<(string Profile, string Session), string> sessions = [];
    public readonly Dictionary<(string Profile, string Session), string> Titles = [];
    public readonly Dictionary<(string Profile, string Session), string> AssistantNames = [];
    public Func<string, string, object, Task> PublishOnResumedSocket = null!;
    public readonly List<(string Method, JsonElement Args)> Requests = [];
    public readonly List<byte[]> Uploads = [];
    public const string MediaPath = "/home/fixture/.hermes/cache/scratch/fox #1 & снег.png";
    public byte[] MediaPng = [];
    public string? MediaAnswer;
    public readonly List<string> MediaReads = [];
    public readonly List<string> Dials = [];
    public readonly List<string> Faults = [];
    public int TicketCount, Launches, BrowserLogins, CookieRotations, RejectedLogins;
    public int PublicModelReads, SignedInModelReads;
    string browserCookie = "login-0";
    public string Mode = "normal";
    public bool RequireGrant;
    public bool GrantExpired;
    public Func<string, Task>? BeforeReply;
    public Task? HoldHandshakeReply;
    public string ProfileDefault = "medium";
    public const string Grant = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    public const string ExpectedIntroduction = "This chat is dedicated to Hoodwin.\nSuggested title: Hoodwin Chat.\nReply only with OK.";
    public const string Launch = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    public Uri Url { get; }
    public HermesFixture(bool tls, bool emptyAlpha = false)
    {
        this.tls = tls;
        if (tls)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=hermes-fixture.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            // Schannel's server credentials need an imported key container on Windows.
            certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
        }
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Url = new(tls ? $"https://hermes-fixture.invalid:{port}/lab/" : $"http://127.0.0.1:{port}/lab/");
        foreach (var profile in emptyAlpha ? new[] { "beta" } : new[] { "alpha", "beta" })
            foreach (var source in new[] { "cli", "gui", "bot" }) sessions[(profile, source)] = source == "cli" ? "cli" : "gui";
        _ = AcceptAsync();
    }
    public SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        SslOptions = certificate is { } pinned
            ? new() { RemoteCertificateValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == pinned.GetCertHashString() }
            : new(),
        ConnectCallback = async (context, token) =>
        {
            if (context.DnsEndPoint.Host != Url.Host || context.DnsEndPoint.Port != Url.Port) throw new IOException("Fixture origin mismatch.");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, Url.Port, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
    };
    public int Count(string method) => Requests.Count(r => r.Method == method);
    public void RemoveSession(string profile, string id) => sessions.Remove((profile, id));
    public void SetLevel(string profile, string id, string level) => efforts[(profile, id)] = level;
    public string Level(string profile, string id) => efforts.GetValueOrDefault((profile, id), "medium");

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
            using var stream = tls ? (Stream)new SslStream(client.GetStream()) : client.GetStream();
            if (stream is SslStream ssl) await ssl.AuthenticateAsServerAsync(certificate!);
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var line = await reader.ReadLineAsync();
            if (line == null) return;
            var path = line.Split(' ')[1];
            var headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            while ((line = await reader.ReadLineAsync()) is { Length: > 0 })
            {
                var pos = line.IndexOf(':');
                headers[line[..pos]] = line[(pos + 1)..].Trim();
            }
            async Task Reply(int code, object body, string extraHeaders = "")
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Fixture\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n{extraHeaders}\r\n"));
                await stream.WriteAsync(bytes);
            }
            if (path.StartsWith("/lab/login?next=", StringComparison.Ordinal) && !tls)
            {
                if (Mode == "login-error") { await Reply(503, new { }); return; }
                const string loginForm = """
                    <!doctype html><meta charset="utf-8"><title>Hermes Webapp sign in</title>
                    <style>
                    :root{font:16px system-ui;color:#292b30;background:#f6f7f8}body{margin:0;display:grid;place-items:center;min-height:100vh}
                    form{box-sizing:border-box;width:min(22rem,90vw);border:1px solid #d6d8dd;background:white;border-radius:12px;padding:24px}
                    h1{font-size:22px;margin:0 0 18px}label,input,button{display:block;width:100%;box-sizing:border-box}
                    input,button{margin:6px 0 16px;padding:9px;font:inherit;border:1px solid #aeb0b6;border-radius:6px}button{margin-bottom:0}
                    </style><form id="fixture-login" method="post" action="/lab/auth/fixture-login">
                    <h1>Sign in to Hermes</h1><label>Username<input name="fixture-user"></label>
                    <label>Password<input type="password" name="fixture-password"></label><button>Sign in</button></form>
                    """;
                var html = Encoding.UTF8.GetBytes(loginForm);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {html.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(html);
                return;
            }
            if (path == "/lab/auth/fixture-login" && !tls)
            {
                if (Mode is "wrong-password" or "access-denied")
                {
                    Interlocked.Increment(ref RejectedLogins);
                    await Reply(Mode == "wrong-password" ? 401 : 403, new { detail = "Sign-in failed" });
                    return;
                }
                BrowserLogins++;
                await Reply(303, new { }, $"Location: /lab/hoodwin-signin-complete\r\nSet-Cookie: hoodwin_fixture={browserCookie}; HttpOnly; Path=/lab/; Max-Age=3600\r\n");
                return;
            }
            if (path == "/lab/webapp/window-session" && headers.GetValueOrDefault("X-Hermes-Window-Ticket") == Launch &&
                headers.GetValueOrDefault("Origin") == Url.GetLeftPart(UriPartial.Authority) && Launches++ == 0)
            { await Reply(200, new { token = Grant }); return; }
            if (path == "/lab/api/webapp/socket-ticket?socket=gateway")
            {
                var refreshCookie = "";
                if (RequireGrant && (GrantExpired || headers.GetValueOrDefault("X-Hermes-Session-Token") != Grant))
                {
                    if (headers.GetValueOrDefault("Cookie") != "hoodwin_fixture=" + browserCookie ||
                        headers.GetValueOrDefault("Origin") != Url.GetLeftPart(UriPartial.Authority) || headers.GetValueOrDefault("Sec-Fetch-Site") != "same-origin")
                    { await Reply(401, new { }); return; }
                    browserCookie = "login-" + ++CookieRotations;
                    refreshCookie = $"Set-Cookie: hoodwin_fixture={browserCookie}; HttpOnly; Path=/lab/; Max-Age=3600\r\n";
                }
                var ticket = "fixture-" + ++TicketCount;
                tickets.Add(ticket);
                await Reply(200, new { ticket }, refreshCookie); return;
            }
            if (path.StartsWith("/lab/api/media?path=", StringComparison.Ordinal))
            {
                var requested = Uri.UnescapeDataString(path["/lab/api/media?path=".Length..]);
                MediaReads.Add(requested);
                if (RequireGrant && headers.GetValueOrDefault("X-Hermes-Session-Token") != Grant &&
                    headers.GetValueOrDefault("Cookie") != "hoodwin_fixture=" + browserCookie) { await Reply(401, new { }); return; }
                if (requested == MediaPath || requested.StartsWith("/many-", StringComparison.Ordinal))
                    await Reply(200, new { data_url = "data:image/png;base64," + Convert.ToBase64String(MediaPng) });
                else if (requested == "/profile.png") await Reply(403, new { detail = "Path outside media roots" });
                else if (requested == "/expired.png") await Reply(404, new { detail = "This attachment has expired" });
                else if (requested == "/large-error.png") await Reply(403, new { detail = new string('x', 5000) });
                else if (requested == "/stall.png") await Task.Delay(Timeout.Infinite, stopping.Token);
                else if (requested == "/bad.png") await Reply(200, new { data_url = "data:image/png;base64,broken" });
                else if (requested == "/redirect.png") await Reply(302, new { }, "Location: /lab/test-redirect-destination\r\n");
                else await Reply(404, new { });
                return;
            }
            if (path == "/lab/test-redirect-destination") Faults.Add("Unexpected media redirect");
            if (path.StartsWith("/lab/api/model/info?profile="))
            {
                bool signedIn = headers.GetValueOrDefault("Cookie") == "hoodwin_fixture=" + browserCookie ||
                    headers.GetValueOrDefault("X-Hermes-Session-Token") == Grant;
                if (signedIn) SignedInModelReads++;
                else PublicModelReads++;
                if (Mode == "protected-model-info" && !signedIn) { await Reply(401, new { }); return; }
                if (Mode == "missing-model-info") { await Reply(503, new { }); return; }
                if (Mode == "delayed-model-info") await Task.Delay(TimeSpan.FromSeconds(5), stopping.Token);
                if (Mode == "slow-model-info") await Task.Delay(Timeout.Infinite, stopping.Token);
                await Reply(200, new { model = "owner-model", capabilities = new { supports_reasoning = Mode != "no-effort" } });
                return;
            }
            if (path != "/lab/api/ws?native_dial=browser") { await Reply(404, new { }); return; }
            var offered = headers["Sec-WebSocket-Protocol"].Split(',', StringSplitOptions.TrimEntries);
            if (offered.Length != 2 || offered[0] != "hermes-gateway-v1" || !offered[1].StartsWith("hermes-gateway-ticket.") ||
                !tickets.Remove(offered[1]["hermes-gateway-ticket.".Length..])) { await Reply(403, new { }); return; }
            Dials.Add(offered[1]);
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(headers["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: hermes-gateway-v1\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(stream, true, "hermes-gateway-v1", TimeSpan.FromSeconds(30));
            await ExchangeAsync(ws);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { Faults.Add(ex.ToString()); }
    }

    async Task ExchangeAsync(WebSocket ws)
    {
        async Task Write(object obj)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(obj);
            await ws.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, stopping.Token);
        }
        int seq = 0;
        Task Event(string type, object payload, string? sid = null, string? adm = null, int? generation = null) =>
            Write(new { jsonrpc = "2.0", method = "event", @params = new { type, payload, session_id = sid, admission_id = adm,
                execution_generation = generation, authority_epoch = 19, replay_epoch = "r", seq = ++seq } });
        await Event("gateway.ready", new { session_authority = Mode != "standalone" });
        var buf = new byte[16384];
        while (ws.State == WebSocketState.Open)
        {
            using var mem = new MemoryStream();
            ValueWebSocketReceiveResult part;
            do {
                part = await ws.ReceiveAsync(buf.AsMemory(), stopping.Token);
                if (part.MessageType != WebSocketMessageType.Text) return;
                mem.Write(buf, 0, part.Count);
            } while (!part.EndOfMessage);
            var frame = JsonSerializer.Deserialize<JsonElement>(mem.ToArray());
            var id = frame.GetProperty("id").GetInt64();
            var method = frame.Field("method")!;
            var p = frame.GetProperty("params");
            Requests.Add((method, p));
            if (BeforeReply != null) await BeforeReply(method);
            Task Result(object result) => Write(new { jsonrpc = "2.0", id, result });
            Task Error(string reason) => Write(new { jsonrpc = "2.0", id, error = new { code = 4001, data = new { reason } } });
            var profile = p.Field("profile") ?? "alpha";
            var sid = p.Field("session_id") ?? "";
            object Row(string key) => new { session_id = key, source = sessions[(profile, key)],
                title = Titles.GetValueOrDefault((profile, key)) ?? (key == "bot" ? "Bot Chat" : key.StartsWith("local-") ? null : "Same title") };
            object Info() => new { profile_name = profile, profile_id = "/profiles/" + profile, source = sessions[(profile, sid)], model = "owner-model",
                title = Titles.GetValueOrDefault((profile, sid)),
                reasoning_effort = Mode == "missing-level" ? null : Level(profile, sid), reasoning_effort_wire = Mode is "no-effort" or "slow-model-info" ? "" : Mode == "clamped" ? "medium" : Level(profile, sid) };
            switch (method)
            {
                case "runtime.describe":
                    await Result(new { capabilities = Mode == "incompatible" ? [] : new[] { "durable-admission-v1", "event-replay-v1", "local-cli-create-v1", "session-list-picker-v1", "session-list-cursor-v1" },
                        session_create = new { sources = new[] { "gui" }, parameters = Mode == "no-create-effort" ? Array.Empty<string>() : new[] { "reasoning" } } }); break;
                case "profiles.list":
                    if (Mode == "no-profiles") { await Result(new { profiles = Array.Empty<object>() }); break; }
                    await Result(new { profiles = new[] { new { name = "unserved", display_name = "Room" }, new { name = "alpha", display_name = "Alpha" }, new { name = "beta", display_name = "Beta" } } }); break;
                case "session.list":
                    if (profile == "unserved" || Mode == "alpha-only" && profile == "beta") { await Error("profile_mismatch"); break; }
                    var inProfile = sessions.Keys.Where(k => k.Profile == profile).Select(k => k.Session).ToArray();
                    if (p.Field("title") == "Bot Chat") { await Result(new { sessions = inProfile.Where(s => s == "bot").Select(Row) }); break; }
                    var cli = inProfile.Where(s => s == "cli");
                    if (p.Field("scope") == "live") { await Result(new { sessions = cli.Select(Row) }); break; }
                    var first = p.Field("cursor") == null;
                    var ids = first ? cli : inProfile.Where(s => s != "bot");
                    await Result(new { sessions = ids.Select(Row), next_cursor = first && inProfile.Length != 0 ? "page-two" : null }); break;
                case "session.create":
                    sid = "local-" + Guid.NewGuid().ToString("N");
                    sessions[(profile, sid)] = "gui";
                    if (p.Field("reasoning") is { } level) efforts[(profile, sid)] = level;
                    if (Mode == "lost-create") { ws.Abort(); return; }
                    if (Mode == "partial-create") { await Result(new { session_id = sid }); break; }
                    await Result(new { session_id = sid, stored_session_id = sid }); break;
                case "session.resume":
                    if (Mode == "missing-profile") { await Error("profile_mismatch"); break; }
                    if (Mode == "missing-chat" || !sessions.ContainsKey((profile, sid))) { await Error("not_found"); break; }
                    PublishOnResumedSocket = (type, session, payload) => Event(type, payload, session);
                    await Result(new { session_id = sid, stored_session_id = sid, messages_omitted = p.Flag("omit_messages"), messages = Array.Empty<object>(), info = Info(),
                        pending = Mode == "blocked-queue" ? new[] { new { status = "unknown" } } : [] }); break;
                case "config.set":
                    if (Mode != "unchanged-level") efforts[(profile, sid)] = p.Field("value") == "reset" ? "medium" : p.Field("value")!;
                    await Result(new { key = "reasoning", scope = p.Field("scope"), value = p.Field("value") }); break;
                case "config.get":
                    if (p.Field("profile") == null || p.Field("key") != "reasoning" || p.Field("session_id") != null)
                        await Error("invalid_params");
                    else await Result(new { value = ProfileDefault });
                    break;
                case "session.info":
                    if (Mode == "missing-row-info") await Error("not_found");
                    else await Result(Info());
                    break;
                case "image.attach_bytes":
                    var bytes = Convert.FromBase64String(p.Field("content_base64")!);
                    Uploads.Add(bytes);
                    await Result(new { attached = true, path = "/fixture/cache/" + Uploads.Count, mime = p.Field("filename")!.EndsWith("jpg") ? "image/jpeg" : "image/png", bytes = bytes.Length }); break;
                case "prompt.cancel": await Result(new { status = "terminal", outcome = "cancelled" }); break;
                case "prompt.submit":
                    var submission = p.Field("submission_id")!;
                    var admission = "admit-" + submission;
                    var body = p.Field("text")!;
                    bool service = body.StartsWith("[Hoodwin service ");
                    bool intro = body == ExpectedIntroduction;
                    if (intro && Mode == "lost-introduction") { ws.Abort(); return; }
                    if (service && Mode == "title-on-handshake") Titles[(profile, sid)] = "Title ready at handshake";
                    if (!service && Mode == "lost-submit") { ws.Abort(); return; }
                    if (!service && Mode == "unacknowledged") break;
                    await Event("message.complete", new { text = MediaAnswer == null ? "foreign" : "MEDIA:/foreign.png" }, sid, "someone-else", 3);
                    if (service || Mode != "queued") await Event("message.start", new { }, sid, admission, 4);
                    if (body.EndsWith("] hello"))
                    {
                        await Event("tool.start", new { tool_id = "foreign", name = "terminal" }, sid, "other", 4);
                        await Event("reasoning.delta", new { text = "private reasoning" }, sid, admission, 4);
                        foreach (var tool in new[] { "web_search", "image_generate", "write_file", "terminal" })
                            await Event("tool.start", new { tool_id = tool, name = tool }, sid, admission, 4);
                        await Event("tool.complete", new { tool_id = "web_search", name = "web_search" }, sid, admission, 4);
                        await Event("tool.complete", new { tool_id = "terminal", name = "terminal" }, sid, admission, 4);
                    }
                    await Result(new { admission_id = admission, @ref = new { session_id = sid, profile_id = "/profiles/" + profile }, authority_epoch = 19,
                        execution_generation = (int?)null, status = "queued" });
                    if (service && HoldHandshakeReply is { } heldReply) await heldReply.WaitAsync(stopping.Token);
                    if (!service && Mode == "queued") break;
                    // The live Hermes model retried a silent introduction beyond the handshake deadline.
                    if (body == ServiceCoordinator.Introduction) break;
                    if (!intro) await Event("message.delta", new { text = MediaAnswer == null ? "Owned" : "MEDIA:/discarded-delta.png" }, sid, admission, 4);
                    if (!service && Mode == "running") break;
                    if (!service && Mode == "mixed")
                        await Event("session.info", new { pending = new[] { new { admission_id = "other", execution_generation = 4, steering = true } } }, sid, admission, 4);
                    if (!service && Mode == "unknown")
                        await Event("session.info", new { pending = new[] { new { admission_id = admission, status = "unknown" } } }, sid, admission, 4);
                    if (!service && Mode == "gap") await Event("session.replay_gap", new { }, sid);
                    if (!service && Mode == "unsequenced")
                        await Write(new { jsonrpc = "2.0", method = "event", @params = new { type = "message.delta", session_id = sid,
                            admission_id = admission, authority_epoch = 19, execution_generation = 4, payload = new { text = "unsequenced" } } });
                    var name = AssistantNames.GetValueOrDefault((profile, sid), "Fixture Hermes");
                    var answer = service ? HandshakeFixture.Reply(Mode, submission, name) :
                        intro ? "OK" : Mode == "stream-only" ? "" : MediaAnswer ?? "Owned answer";
                    await Event("message.complete", new { text = answer, status = "complete", outcome = "completed", admission_id = admission,
                        persisted_turn = new { submission_id = submission } }, sid, admission, 4); break;
                default: await Error("unsupported"); break;
            }
        }
    }
    public void Dispose() { stopping.Cancel(); listener.Stop(); certificate?.Dispose(); }
}
