using System.Diagnostics;
using System.Text.Json;

internal sealed record GameProcess(int Pid, long StartedUtc, string Executable, bool Foreground = false, bool HasWindow = true)
{
    internal static string Identity(int pid, long startedUtc) => pid + ":" + startedUtc;
    public string Key => Identity(Pid, StartedUtc);
}
internal sealed record GameSession(string Id, string ProcessKey, string? Name, int Revision = 0)
{
    public string ContextKey => Id + ":" + Revision;
}
internal interface IGameProcesses
{
    GameProcess? Find(int pid);
    // Null means Windows could not establish whether the recorded process is still alive.
    bool? Matches(int pid, string key) => Find(pid)?.Key == key;
}

// Reads only an explicitly selected process. No enumeration or launch watcher.
internal sealed class WindowsGameProcesses : IGameProcesses
{
    public bool? Matches(int pid, string key)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && GameProcess.Identity(pid, process.StartTime.ToUniversalTime().Ticks) == key;
        }
        catch (ArgumentException) { return false; } // No process has this PID.
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { return null; }
    }

    public GameProcess? Find(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || pid == Environment.ProcessId) return null;
            var name = process.ProcessName;
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(process.MainModule?.FileName);
            if (string.IsNullOrWhiteSpace(name)) return null;
            return new(pid, process.StartTime.ToUniversalTime().Ticks, name);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }
}
internal sealed record GameSessionData
{
    public IReadOnlyList<GameSession> Sessions { get; init; } = [];
}
internal sealed class GameSessions(IGameProcesses processes, string path)
{
    const int DisplayedSessionIdLength = 8;
    GameSessionData data = new();
    bool loaded;
    GameProcess? attached;
    public GameSession? Current { get; private set; }
    // Legacy controllers observe direct detach calls from the external fixtures.
    public event Action? Detached;
    public string Status => Current == null ? UiLanguage.Get("NoGameHint")
        : "Attached: " + Current.Name + " | Session: " + Current.Id[..DisplayedSessionIdLength];
    void Save(GameSessionData next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, true); data = next;
    }
    void Load()
    {
        if (loaded) return;
        if (File.Exists(path))
        {
            data = JsonSerializer.Deserialize<GameSessionData>(File.ReadAllText(path)) ?? throw UiMessage.Resource("GameFileEmpty").AsException(text => new InvalidDataException(text));
            if (data.Sessions == null) throw UiMessage.Resource("BadGameFile").AsException(text => new InvalidDataException(text));
        }
        PruneEndedSessions();
        loaded = true;
    }

    bool CanReattach(GameSession session) =>
        int.TryParse(session.ProcessKey.Split(':')[0], out int pid) && processes.Matches(pid, session.ProcessKey) != false;

    void PruneEndedSessions(string? endedKey = null)
    {
        var retained = endedKey == null ? data.Sessions.Where(CanReattach) :
            data.Sessions.Where(session => session.ProcessKey != endedKey);
        var sessions = retained.ToArray();
        if (sessions.Length == data.Sessions.Count) return;
        // An unavailable file must not prevent detachment. Next launch or attach retries pruning.
        try { Save(new() { Sessions = sessions }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    public GameSession? Poll()
    {
        Load();
        if (attached == null) return null;
        var matches = processes.Matches(attached.Pid, attached.Key);
        return matches == true ? null : FinishDetach(notifyLegacy: true, ended: matches == false);
    }

    public void Attach(GameProcess process)
    {
        Load();
        var actual = processes.Find(process.Pid);
        if (actual?.Key != process.Key) throw UiMessage.Resource("ProcessExited").AsException(text => new InvalidOperationException(text));
        var name = actual.Executable;
        if (string.IsNullOrWhiteSpace(name)) throw UiMessage.Resource("ProcessNoName").AsException(text => new InvalidOperationException(text));
        var old = data.Sessions.FirstOrDefault(s => s.ProcessKey == actual.Key);
        var session = old == null ? new GameSession(Guid.NewGuid().ToString("N"), actual.Key, name)
            : old with { Name = name, Revision = old.Revision + (old.Name == name ? 0 : 1) };
        var living = data.Sessions.Where(s => s.ProcessKey != actual.Key && CanReattach(s));
        Save(new() { Sessions = [.. living, session] });
        attached = actual; Current = session;
    }
    public GameSession? Detach(bool notifyLegacy = true) =>
        FinishDetach(notifyLegacy, attached != null && processes.Matches(attached.Pid, attached.Key) == false);

    GameSession? FinishDetach(bool notifyLegacy, bool ended)
    {
        var previous = Current;
        attached = null;
        Current = null;
        if (ended && previous != null) PruneEndedSessions(previous.ProcessKey);
        if (notifyLegacy && previous != null) Detached?.Invoke();
        return previous;
    }
}
