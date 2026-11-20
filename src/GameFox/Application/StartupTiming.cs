using System.Diagnostics;
using System.Text.Json;

// Opt-in, bounded phase timings only: never message text, IDs, URLs or credentials.
internal sealed class StartupTiming
{
    internal const int ElapsedMillisecondsDecimalPlaces = 1;
    private readonly Stopwatch _clock = new();
    private string? _path;
    private int _entries;
    public bool Enabled => _path != null;

    public void SetEnabled(bool enabled, string directory)
    {
        var nextPath = enabled ? Path.Combine(directory, "startup-timing.jsonl") : null;
        if (_path == nextPath)
        {
            return;
        }
        _path = nextPath;
        if (!enabled)
        {
            _clock.Stop();
            return;
        }
        _entries = 0;
        _clock.Restart();
        Mark("diagnostics_enabled");
    }

    public void Mark(string phase, string? state = null, double? durationMs = null, double? scriptMs = null)
    {
        const int MaxEntriesPerSession = 1_000;
        const int RotateAfterBytes = 256 * 1024;
        if (_path == null || _entries++ >= MaxEntriesPerSession) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (File.Exists(_path) && new FileInfo(_path).Length > RotateAfterBytes)
                File.Move(_path, _path + ".previous", true);
            File.AppendAllText(_path, JsonSerializer.Serialize(new
            {
                pid = Environment.ProcessId,
                elapsedMs = Math.Round(_clock.Elapsed.TotalMilliseconds, ElapsedMillisecondsDecimalPlaces),
                phase,
                state,
                durationMs,
                scriptMs
            }) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Timing collection must not change connection behavior.
        }
    }
}
