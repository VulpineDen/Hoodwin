using System.Diagnostics;
using System.Text.Json;

// Latest opt-in identity check only. Persist known states and flags, never the adapter response itself.
internal sealed class ChatGptHandshakeTrace
{
    internal ChatGptDomTrace Dom { get; } = new();
    internal const string FileName = "chatgpt-handshake.jsonl";
    const int SchemaVersion = 1;
    const int MaxObservations = 128;
    string? _path;
    int _generation;

    internal void SetEnabled(bool enabled, string directory)
    {
        string? path = enabled ? Path.Combine(directory, FileName) : null;
        if (path == _path) return;
        _path = path;
        _generation++;
    }

    internal Attempt? Begin()
    {
        if (_path == null) return null;
        var attempt = new Attempt(this, _generation);
        return attempt.Start() ? attempt : null;
    }

    internal sealed record Observation(string Action, ServicePhase? Phase, string State, string? Reason,
        bool OutgoingTurnFound, bool? AssistantTurnFound, bool? TextDetected, bool? AcknowledgementMatches,
        bool? AgentNameValid, bool? CompletionControlsFound, bool? GenerationActive);

    internal sealed class Attempt(ChatGptHandshakeTrace owner, int generation)
    {
        readonly Stopwatch _elapsed = Stopwatch.StartNew();
        Observation? _latest;
        int _written;
        internal bool Enabled => owner._path != null && generation == owner._generation;

        internal bool Start() => Write(new { schemaVersion = SchemaVersion, eventType = "started", utc = DateTimeOffset.UtcNow,
            appVersion = typeof(ChatGptHandshakeTrace).Assembly.GetName().Version }, replace: true);

        internal void Observe(Observation observation)
        {
            if (observation == _latest) return;
            _latest = observation;
            if (_written >= MaxObservations) return;
            _written++;
            Write(new { eventType = "observation", elapsedMs = _elapsed.ElapsedMilliseconds, observation });
        }

        internal void Finish(string outcome, ServicePhase? phase, string? failure = null, string? completion = null) => Write(new { eventType = "finished",
            elapsedMs = _elapsed.ElapsedMilliseconds, outcome, phase, failure, completion, lastObservation = _latest });

        static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

        bool Write<T>(T entry, bool replace = false)
        {
            if (!Enabled || owner._path is not { } path) return false;
            try
            {
                var line = JsonSerializer.Serialize(entry, s_json) + Environment.NewLine;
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
