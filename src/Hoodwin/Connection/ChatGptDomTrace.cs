using System.Diagnostics;
using System.Text.Json;

// Persist a fixed projection of reply and upload controls, never raw browser markup.
internal sealed class ChatGptDomTrace
{
    internal const string HandshakeFileName = "chatgpt-handshake-dom.jsonl";
    internal const string ReplyFileName = "chatgpt-reply-dom.jsonl";
    const int SchemaVersion = 4, MaxSnapshots = 24, MaxNodes = 32, MaxPathDepth = 7, MaxMatches = 64, MaxUploadFields = 16;
    static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    static readonly HashSet<string> Tags = new(StringComparer.Ordinal) {
        "article", "aside", "button", "div", "footer", "header", "li", "main", "nav", "section", "span", "ul" };
    static readonly HashSet<string> ControlWords = new(StringComparer.Ordinal) {
        "action", "actions", "assistant", "button", "chat", "completion", "control", "controls", "copy", "dislike", "edit",
        "feedback", "footer", "generating", "image", "like", "menu", "message", "more", "other", "read", "regenerate",
        "reply", "response", "retry", "share", "speech", "stop", "thumbs", "toolbar", "turn" };
    static readonly HashSet<string> Selectors = new(StringComparer.Ordinal) {
        "[data-testid=\"copy-turn-action-button\"]", "[data-testid=\"copy-image-button\"]", "[data-testid=\"copy-image-action-button\"]",
        ".turn-action-controls", "[data-testid=\"turn-action-controls\"]", "[role=\"toolbar\"]",
        "[data-testid=\"stop-button\"]", "#composer-stop-button" };
    string? _directory;
    int _generation;

    internal void SetEnabled(bool enabled, string directory)
    {
        string? path = enabled ? directory : null;
        if (path == _directory) return;
        _directory = path;
        _generation++;
    }

    internal Attempt? Begin(string kind)
    {
        if (_directory == null || kind is not ("connection" or "user")) return null;
        string path = Path.Combine(_directory, kind == "connection" ? HandshakeFileName : ReplyFileName);
        var attempt = new Attempt(this, _generation, path);
        return attempt.Start(kind) ? attempt : null;
    }

    private sealed record SelectorResult(string Selector, int Matches, int Visible, int? InAnswer);
    private sealed record Node(string Scope, string[] Path, string? TestId, bool HasAriaLabel, bool ActionContainer,
        bool Toolbar, bool TurnBoundary, bool InAnswer, bool Visible);
    private sealed record Snapshot(string State, bool CaptureUnavailable, bool CompletionControlsFound, bool GenerationActive,
        SelectorResult[] CompletionSelectors, SelectorResult[] GenerationSelectors, Node[] Nodes);
    private sealed record UploadField(bool Capture, bool Disabled, bool AriaDisabled, bool Inert, string FormOwner,
        bool MessageMarker, bool Article);
    private sealed record UploadInput(string Mime, string Result, int Local, int Total, int Eligible, int PhotoOnly, int Compatible,
        int Generic, UploadField[] Fields);

    internal sealed class Attempt(ChatGptDomTrace owner, int generation, string path)
    {
        readonly Stopwatch _elapsed = Stopwatch.StartNew();
        TimeSpan _nextSample;
        string? _previous;
        string? _previousInput;
        Snapshot? _latest;
        UploadInput? _latestInput;
        int _writtenInputs;
        int _written;
        internal bool Enabled => owner._directory != null && generation == owner._generation;
        internal bool ShouldSample => Enabled && _elapsed.Elapsed >= _nextSample;

        internal bool Start(string kind) => Write(new { schemaVersion = SchemaVersion, eventType = "started", utc = DateTimeOffset.UtcNow,
            kind, appVersion = typeof(ChatGptDomTrace).Assembly.GetName().Version }, replace: true);

        internal void Observe(string state, JsonElement dom)
        {
            if (!Enabled || dom.ValueKind != JsonValueKind.Object) return;
            _nextSample = _elapsed.Elapsed + SampleInterval;
            var sample = new Snapshot(ConnectionFailureLog.AdapterStateCode(state), dom.Flag("captureUnavailable"), dom.Flag("completionControlsFound"),
                dom.Flag("generationActive"), ReadSelectors(dom, "completionSelectors"), ReadSelectors(dom, "generationSelectors"),
                Items(dom, "nodes", MaxNodes).Select(ReadNode).ToArray());
            _latest = sample;
            var fingerprint = JsonSerializer.Serialize(sample, Json);
            if (_written >= MaxSnapshots || fingerprint == _previous) return;
            _previous = fingerprint;
            _written++;
            Write(new { eventType = "snapshot", elapsedMs = _elapsed.ElapsedMilliseconds, snapshot = sample });
        }

        internal void ObserveUploadInput(JsonElement input)
        {
            if (!Enabled || input.ValueKind != JsonValueKind.Object) return;
            string mime = input.Field("mime") is "png" or "jpeg" ? input.Field("mime")! : "other";
            string result = input.Field("result") is "missing" or "ambiguous" or "selected" ? input.Field("result")! : "unknown";
            var sample = new UploadInput(mime, result, Count(input, "local"), Count(input, "total"), Count(input, "eligible"),
                Count(input, "photoOnly"), Count(input, "compatible"), Count(input, "generic"),
                Items(input, "fields", MaxUploadFields).Select(ReadUploadField).ToArray());
            string fingerprint = JsonSerializer.Serialize(sample, Json);
            if (fingerprint == _previousInput) return;
            _previousInput = fingerprint;
            _latestInput = sample;
            if (_writtenInputs++ < MaxSnapshots)
                Write(new { eventType = "uploadInput", elapsedMs = _elapsed.ElapsedMilliseconds, input = sample });
        }

        internal void Finish(string outcome) => Write(new { eventType = "finished", elapsedMs = _elapsed.ElapsedMilliseconds,
            outcome, lastSnapshot = _latest, lastUploadInput = _latestInput });

        static UploadField ReadUploadField(JsonElement item) => new(item.Flag("capture"), item.Flag("disabled"),
            item.Flag("ariaDisabled"), item.Flag("inert"),
            item.Field("formOwner") is "none" or "active" or "other" ? item.Field("formOwner")! : "unknown",
            item.Flag("messageMarker"), item.Flag("article"));

        static SelectorResult[] ReadSelectors(JsonElement value, string name) => Items(value, name, Selectors.Count)
            .Select(item => new SelectorResult(item.Field("selector") ?? "", Count(item, "matches"), Count(item, "visible"),
                item.Number("inAnswer") is null ? null : Count(item, "inAnswer")))
            .Where(item => Selectors.Contains(item.Selector)).ToArray();

        static Node ReadNode(JsonElement item)
        {
            string[] nodes = Items(item, "path", MaxPathDepth).Select(e => e.ValueKind == JsonValueKind.String &&
                e.GetString() is { } tag && Tags.Contains(tag) ? tag : "other").ToArray();
            var test = item.Field("testId");
            return new(item.Field("scope") is "completion" or "turn" or "adjacent" ? item.Field("scope")! : "other", nodes,
                test == null ? null : test.Length <= MaxMatches && test.Split('-').All(ControlWords.Contains) ? test : "other",
                item.Flag("hasAriaLabel"), item.Flag("actionContainer"), item.Flag("toolbar"),
                item.Flag("turnBoundary"), item.Flag("inAnswer"), item.Flag("visible"));
        }

        static int Count(JsonElement item, string name) => (int)Math.Clamp(item.Number(name) ?? 0, 0, MaxMatches);
        static IEnumerable<JsonElement> Items(JsonElement item, string name, int maximum) =>
            item.Member(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().Take(maximum) : [];

        bool Write<T>(T entry, bool replace = false)
        {
            if (!Enabled) return false;
            try
            {
                var line = JsonSerializer.Serialize(entry, Json) + Environment.NewLine;
                if (replace)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, line);
                }
                else File.AppendAllText(path, line);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
