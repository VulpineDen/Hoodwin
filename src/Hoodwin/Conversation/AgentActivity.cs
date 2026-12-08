internal enum AgentActivity { Waiting, Thinking, Writing, SearchingWeb, GeneratingImage, Analyzing, EditingFiles, RunningCommand }

// An item identifier lets a late tool completion retire only its own activity.
internal readonly record struct ActivitySignal(AgentActivity Kind, string? ItemId = null)
{
    public static ActivitySignal End(string id) => new(AgentActivity.Waiting, id);

    public string? Describe(string name) => Kind switch
    {
        AgentActivity.Thinking => UiLanguage.Format("Thinking", name),
        AgentActivity.Writing => UiLanguage.Format("Writing", name),
        AgentActivity.SearchingWeb => UiLanguage.Format("SearchingWeb", name),
        AgentActivity.GeneratingImage => UiLanguage.Format("GeneratingImage", name),
        AgentActivity.Analyzing => UiLanguage.Format("Analyzing", name),
        AgentActivity.EditingFiles => UiLanguage.Format("EditingFiles", name),
        AgentActivity.RunningCommand => UiLanguage.Format("RunningCommand", name),
        _ => null
    };
}
