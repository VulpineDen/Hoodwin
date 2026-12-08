using System.Diagnostics;
using System.Text.Json;

internal sealed record GameProcess(int Pid, long StartedUtc, string Executable, bool Foreground = false, bool HasWindow = true)
{
    public string Key => Pid + ":" + StartedUtc;
}
internal sealed record GameSession(string Id, string ProcessKey, string? Name, int Revision = 0)
{
    public string ContextKey => Id + ":" + Revision;
}
internal interface IGameProcesses { GameProcess? Find(int pid); }

// Reads only an explicitly selected process. No enumeration or launch watcher.
internal sealed class WindowsGameProcesses : IGameProcesses
{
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
        // Old selected processes and name mappings are intentionally not restored.
        loaded = true;
    }
    public GameSession? Poll()
    {
        Load();
        return attached != null && processes.Find(attached.Pid)?.Key != attached.Key ? Detach() : null;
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
        var living = data.Sessions.Where(s => s.ProcessKey != actual.Key &&
            int.TryParse(s.ProcessKey.Split(':')[0], out var pid) && processes.Find(pid)?.Key == s.ProcessKey);
        Save(new() { Sessions = [.. living, session] });
        attached = actual; Current = session;
    }
    public GameSession? Detach(bool notifyLegacy = true)
    {
        var previous = Current;
        attached = null;
        Current = null;
        if (notifyLegacy && previous != null) Detached?.Invoke();
        return previous;
    }
}
