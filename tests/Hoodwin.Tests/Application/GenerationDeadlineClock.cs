// Only the ordinary conversation's generation timer uses this fixture clock.
internal sealed class GenerationDeadlineClock : TimeProvider
{
    public UserConversation Open(IUserBrowser browser, HoodwinProfile profile) => new(browser, profile, clock: this);

    sealed class Deadline(TimerCallback callback, object? state, TimeSpan due) : ITimer
    {
        TimeSpan remaining = due;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected a one-shot timer.");
            remaining = dueTime;
            return true;
        }
        public void Advance(TimeSpan elapsed)
        {
            if (remaining == Timeout.InfiniteTimeSpan) return;
            if (elapsed < remaining) { remaining -= elapsed; return; }
            Dispose();
            callback(state);
        }
        public void Dispose() => remaining = Timeout.InfiniteTimeSpan;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    Deadline? current;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        current = new(callback, state, dueTime);
    public void ExpireGeneration() => current!.Advance(TimeSpan.FromMinutes(8));

    public async Task<bool> SendAcrossDeadlineAsync(UserConversation feed, Func<Task> send)
    {
        bool nearDeadline = false, downloading = false;
        void Advance()
        {
            if (feed.Pending == null || feed.History.LastOrDefault() is not { Submitted: true } turn) return;
            if (turn.Id != feed.Pending.Id) return;
            if (!nearDeadline) {
                nearDeadline = true;
                current!.Advance(TimeSpan.FromMinutes(8) - TimeSpan.FromSeconds(1));
            }
            if (!downloading && turn.GenerationComplete && turn.ResponseImages.Any(image => image.State == "loading")) {
                downloading = true;
                current!.Advance(TimeSpan.FromSeconds(2));
            }
        }
        feed.Changed += Advance;
        try { await send(); return nearDeadline && downloading; }
        finally { feed.Changed -= Advance; }
    }
}
