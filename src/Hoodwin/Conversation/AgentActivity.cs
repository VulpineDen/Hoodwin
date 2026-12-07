internal enum AgentActivity { Waiting, Thinking, Writing, SearchingWeb, GeneratingImage, Analyzing, EditingFiles, RunningCommand }

// An item identifier lets a late tool completion retire only its own activity.
internal readonly record struct ActivitySignal(AgentActivity Kind, string? ItemId = null)
{
    public static ActivitySignal End(string id) => new(AgentActivity.Waiting, id);

    public string? Describe(string name) => Kind switch
    {
        AgentActivity.Thinking => $"{name} is thinking…",
        AgentActivity.Writing => $"{name} is writing…",
        AgentActivity.SearchingWeb => $"{name} is searching the web…",
        AgentActivity.GeneratingImage => $"{name} is generating an image…",
        AgentActivity.Analyzing => $"{name} is analyzing…",
        AgentActivity.EditingFiles => $"{name} is editing files…",
        AgentActivity.RunningCommand => $"{name} is running a command…",
        _ => null
    };
}
