using System.Text;
using System.Text.Json;

// A separate executable on real pipes. Only its own synthetic directory is visible to the fixture protocol.
internal static class CodexFixtureServer
{
    internal const string RootVariable = "GAMEFOX_TEST_CODEX_ROOT";
    internal const string Existing = "124578ab-0000-4000-8000-000000000001";
    internal const string Other = "124578ab-0000-4000-8000-000000000002";
    internal const string AccountId = "synthetic-codex-account";
    internal static string Store(string root, string id) => Path.Combine(root, id + ".thread");

    public static int Run(string[] args, string root)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        if (args is ["--version"]) { Console.WriteLine("codex-cli 0.171.0-fixture"); return 0; }
        if (args is ["app-server", "--help"]) { Console.WriteLine("fixture app-server --stdio"); return 0; }
        if (args is ["login"])
        {
            Log("login");
            WaitAt("login");
            if (File.Exists(Path.Combine(root, "fail-login"))) return 7;
            File.WriteAllText(Path.Combine(root, "mode"), "normal");
            return 0;
        }
        if (args is not ["app-server", "--stdio"]) return 3;
        string? thread = null, folder = null, active = null;
        FileStream? writer = null;
        void Lock(string id) => writer = new FileStream(Path.Combine(root, id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string Title(string id) => File.Exists(Path.Combine(root, id + ".title")) ? File.ReadAllText(Path.Combine(root, id + ".title")) : "Same title";
        CodexModelChoice Choice(string id) => File.Exists(Path.Combine(root, id + ".choice"))
            ? JsonSerializer.Deserialize<CodexModelChoice>(File.ReadAllText(Path.Combine(root, id + ".choice")))!
            : id == Other ? new("text-model", "high") : new("fixture-vision", "medium");
        void SaveChoice(string id, string model, string? effort) =>
            File.WriteAllText(Path.Combine(root, id + ".choice"), JsonSerializer.Serialize(new CodexModelChoice(model, effort)));
        object Metadata(string id, string? dir, string status = "idle") => new { id, cwd = dir, name = Title(id), preview = "PRIVATE PREVIEW SENTINEL",
            model = Choice(id).Model, reasoningEffort = Choice(id).Effort, status = new { type = status }, turns = Array.Empty<object>() };
        static void Emit(object message) => Console.WriteLine(JsonSerializer.Serialize(message));
        void Event(string method, object value) => Emit(new { method, @params = value });
        void Item(string method, string turn, object item) => Event(method, new { threadId = thread, turnId = turn, item });
        void End(string turnId, string status) => Event("turn/completed", new { threadId = thread, turn = new { id = turnId, status, items = Array.Empty<object>() } });
        void Log(string value)
        {
            // One event per file lets the picker and active connection write independently.
            File.WriteAllText(Path.Combine(root, "wire", Guid.NewGuid().ToString("N")), value);
        }
        void WaitAt(string stage)
        {
            var gate = Path.Combine(root, "hold-" + stage);
            if (!File.Exists(gate)) return;
            File.WriteAllText(gate + ".entered", "");
            while (File.Exists(gate)) Thread.Sleep(10);
        }
        try
        {
            while (Console.ReadLine() is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var packet = doc.RootElement;
                if (!packet.TryGetProperty("id", out var id)) continue;
                var method = packet.GetProperty("method").GetString();
                var p = packet.GetProperty("params");
                var mode = File.ReadAllText(Path.Combine(root, "mode"));
                void Reply(object result) => Emit(new { id, result });
                void Error(string message) => Emit(new { id, error = new { code = -32600, message } });
                Log(method!);
                switch (method)
                {
                    case "initialize":
                        if (mode == "incompatible") Error("unsupported client protocol");
                        else Reply(new { userAgent = "synthetic" });
                        break;
                    case "account/read":
                        WaitAt("account");
                        Reply(new { userId = mode == "other-account" ? "another" : AccountId, account = mode == "signed-out" ? null : new { type = "chatgpt", email = "fixture@example.invalid" } });
                        break;
                    case "thread/list":
                        if (!p.GetProperty("currentAccountOnly").GetBoolean() || !p.GetProperty("useStateDbOnly").GetBoolean()) return 4;
                        bool first = p.GetProperty("cursor").ValueKind == JsonValueKind.Null;
                        var paths = Directory.GetFiles(root, "*.thread").Order().ToArray();
                        var page = first ? paths.Take(1) : paths.Skip(1);
                        Reply(new { data = page.Select(path => Metadata(Path.GetFileNameWithoutExtension(path), File.ReadAllText(path))).ToArray(),
                            nextCursor = first ? "more" : null });
                        break;
                    case "thread/start":
                        if (p.GetProperty("ephemeral").GetBoolean()) return 4;
                        thread = Guid.NewGuid().ToString("D"); folder = p.Field("cwd"); Lock(thread);
                        if (p.Field("model") is { } startingModel)
                            SaveChoice(thread, startingModel, p.GetProperty("config").Field("model_reasoning_effort"));
                        Log("create " + thread + " " + Choice(thread).Model + " " + Choice(thread).Effort);
                        WaitAt("start");
                        if (mode == "lost-start") return 0;
                        Reply(new { thread = Metadata(thread, folder), model = Choice(thread).Model, reasoningEffort = Choice(thread).Effort });
                        break;
                    case "thread/resume":
                        if (!p.GetProperty("excludeTurns").GetBoolean()) return 4;
                        var selected = p.GetProperty("threadId").GetString()!;
                        if (!File.Exists(Store(root, selected))) { Error("no rollout found"); break; }
                        try { Lock(selected); } catch (IOException) { Error("thread already has an active writer"); break; }
                        thread = selected; folder = File.ReadAllText(Store(root, selected));
                        Reply(new { thread = Metadata(thread, folder), model = Choice(thread).Model, reasoningEffort = Choice(thread).Effort });
                        break;
                    case "thread/settings/update":
                        if (thread == null || p.Field("threadId") != thread) return 4;
                        SaveChoice(thread, p.Field("model")!, p.Field("effort")); Reply(new { }); break;
                    case "config/read":
                        Reply(new { config = new { model = "fixture-vision", model_reasoning_effort = "medium" } }); break;
                    case "thread/read":
                        if (p.GetProperty("includeTurns").GetBoolean() || p.Field("threadId") != thread) return 4;
                        Reply(new { thread = Metadata(thread!, folder, mode == "busy" || active != null ? "active" : "idle") });
                        break;
                    case "thread/name/set":
                        WaitAt("name");
                        if (p.Field("threadId") != thread || !File.Exists(Store(root, thread!))) return 4;
                        if (mode == "lost-name-reply") return 0;
                        if (mode == "lost-name") { Error("name unavailable"); break; }
                        File.WriteAllText(Path.Combine(root, thread + ".title"), p.Field("name")); Reply(new { }); break;
                    case "model/list":
                        bool more = p.Field("cursor") != null;
                        string[] levels = more ? ["low", "high"] : mode == "medium-only" ? ["medium"] : ["medium", "high"];
                        Reply(new { data = new[] { new { id = more ? "text-id" : "fixture-vision", model = more ? "text-model" : "fixture-vision",
                            inputModalities = more ? ["text"] : new[] { "text", "image" }, defaultReasoningEffort = levels[0],
                            supportedReasoningEfforts = levels.Select(reasoningEffort => new { reasoningEffort }) } }, nextCursor = more ? null : "next" });
                        break;
                    case "turn/start":
                        if (thread != null && p.Field("model") is { } turnModel)
                            SaveChoice(thread, turnModel, p.Field("effort"));
                        if (thread == null || p.Field("threadId") != thread) return 4;
                        if (mode == "lost-first") return 0;
                        var input = p.GetProperty("input");
                        var text = input[0].GetProperty("text").GetString()!;
                        var client = p.GetProperty("clientUserMessageId").GetString()!;
                        var turn = Guid.NewGuid().ToString();
                        File.WriteAllText(Store(root, thread), folder);
                        Log("input " + client + " " + text);
                        Log("choice " + thread + " " + p.Field("model") + " " + p.Field("effort"));
                        if (input.GetArrayLength() > 1)
                        {
                            if (input[1].Field("type") != "localImage") return 4;
                            using var image = File.Open(input[1].GetProperty("path").GetString()!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            using var bytes = new MemoryStream();
                            image.CopyTo(bytes);
                            Log("image " + Convert.ToHexString(bytes.ToArray()));
                        }
                        Event("turn/started", new { threadId = thread, turn = new { id = turn } });
                        if (mode == "unclaimed")
                        {
                            Reply(new { turn = new { id = turn } });
                            Log("unclaimed response");
                            break;
                        }
                        if (mode == "race") Item("item/completed", turn, new { type = "userMessage", id = "foreign", clientId = "another" });
                        Item("item/completed", turn, new { type = "userMessage", id = "user-" + client, clientId = client });
                        Reply(new { turn = new { id = turn } }); // Early notifications deliberately precede the response.
                        if (text == ServiceCoordinator.Introduction) { WaitAt("introduction"); End(turn, "completed"); break; }
                        WaitAt("handshake");
                        if (text.EndsWith("] Question"))
                        {
                            Item("item/started", "foreign", new { type = "imageGeneration", id = "foreign" });
                            Item("item/started", turn, new { type = "reasoning", id = "thought" });
                            Item("item/started", turn, new { type = "webSearch", id = "search", action = new { type = "search" } });
                            Item("item/completed", turn, new { type = "reasoning", id = "thought" });
                            Item("item/started", turn, new { type = "fileChange", id = "edit" });
                            Item("item/started", turn, new { type = "commandExecution", id = "command" });
                        }
                        if (mode == "lost-reply") return 0;
                        if (mode == "hold") { active = turn; break; }
                        if (mode.StartsWith("media-"))
                        {
                            var path = Path.Combine(root, "captioned.png");
                            if (mode == "media-gallery")
                            {
                                var gallery = Enumerable.Range(0, 12).Select(n => new { type = "imageGeneration",
                                    id = $"picture-{n}", status = "completed", savedPath = path }).ToArray();
                                foreach (var entry in gallery) Item("item/completed", turn, entry);
                                Event("turn/completed", new { threadId = thread, turn = new { id = turn, status = "completed", items = gallery } });
                                break;
                            }
                            Item("item/completed", "foreign", new { type = "imageGeneration", id = "foreign-image", status = "completed", savedPath = path });
                            Item("item/started", turn, new { type = "imageGeneration", id = "picture", status = "in_progress" });
                            var image = new { type = "imageGeneration", id = "picture", status = "completed",
                                result = mode == "media-inline" ? Convert.ToBase64String(File.ReadAllBytes(path)) : "",
                                savedPath = mode == "media-file" ? path : null, fileId = "fixture-file" };
                            Item("item/completed", turn, image);
                            if (mode != "media-file") {
                                Event("turn/completed", new { threadId = thread, turn = new { id = turn, status = "completed", items = new[] { image } } });
                                break;
                            }
                        }
                        Item("item/started", turn, new { type = "agentMessage", id = "comment", phase = "commentary" });
                        Item("item/completed", turn, new { type = "agentMessage", id = "comment", phase = "commentary", text = "PRIVATE COMMENTARY" });
                        Item("item/completed", turn, new { type = "agentMessage", id = "partial", phase = "partial_answer", text = "INTERIM" });
                        if (mode == "mixed") Item("item/completed", turn, new { type = "userMessage", id = "other", clientId = "competing" });
                        var agentName = p.Field("model") == "text-model" ? "Fixture Text" : "Fixture Codex";
                        var answer = text.StartsWith("[GameFox service", StringComparison.Ordinal) && mode != "bad-ack"
                            ? "GAMEFOX_OK " + client + "\nGAMEFOX_NAME " + JsonSerializer.Serialize(agentName) : "Owned answer.";
                        if (mode == "markdown-picture") answer = "![diagram](file:///untrusted.png) and `![example](ignored)`";
                        var phase = mode == "unphased" ? null : "final_answer";
                        Item("item/started", turn, new { type = "agentMessage", id = "answer", phase });
                        Event("item/agentMessage/delta", new { threadId = thread, turnId = "foreign-turn", itemId = "answer", delta = "FOREIGN" });
                        Event("item/agentMessage/delta", new { threadId = thread, turnId = turn, itemId = "answer", delta = "Owned" });
                        Item("item/completed", turn, new { type = "agentMessage", id = "answer", phase, text = answer });
                        End(turn, mode == "failed-final" ? "failed" : "completed");
                        break;
                    case "turn/interrupt":
                        if (active == null || p.Field("turnId") != active || p.Field("threadId") != thread) return 4;
                        Reply(new { }); End(active, "interrupted"); active = null; break;
                    default: Error("unexpected method"); return 4;
                }
            }
            return 0;
        }
        finally { writer?.Dispose(); }
    }
}
