internal sealed class TurnActivityTrace : IDisposable
{
    readonly UserConversation feed;
    readonly List<AgentActivity> activities = [];
    bool premature;

    public TurnActivityTrace(UserConversation feed)
    {
        this.feed = feed;
        feed.Changed += Observe;
    }

    void Observe()
    {
        if (feed.History.LastOrDefault() is not { } turn || turn.Activity.Kind == AgentActivity.Waiting) return;
        premature |= !turn.Submitted || turn.Complete || turn.GenerationComplete;
        if (activities.LastOrDefault() != turn.Activity.Kind) activities.Add(turn.Activity.Kind);
    }

    public bool Settled(params AgentActivity[] expected) => !premature && activities.SequenceEqual(expected) &&
        feed.History.Last() is { Complete: true, Activity.Kind: AgentActivity.Waiting };

    public void Dispose() => feed.Changed -= Observe;
}
