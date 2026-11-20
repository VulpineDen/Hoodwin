// Presentation only: observes ordinary turns, never owns receipt or sending.
internal sealed class ResponseNotification
{
    internal const int MinSeconds = 3;
    internal const int MaxSeconds = 120;
    internal const int DefaultSeconds = 12;

    string? chat, target, latestId;
    ChatTurn? current;
    TimeSpan? deadline;
    bool dismissed;

    public ChatTurn? Update(IReadOnlyList<ChatTurn> history, string? selectedChat, string? targetKey,
        bool chatOpen, bool canDisplay, int seconds, TimeSpan now, string? selectionScope = null)
    {
        var latest = history.LastOrDefault(t => t.Chat == selectedChat);
        var scope = selectionScope ?? selectedChat;
        if (chat != scope || target != targetKey) {
            chat = scope; target = targetKey; latestId = latest?.Id;
            current = null; deadline = null; dismissed = false;
        }
        if (latest?.Id != latestId) {
            latestId = latest?.Id;
            current = latest is { Complete: false } && targetKey != null ? latest : null;
            deadline = null; dismissed = false;
        }
        if (current == null) return null;
        // A monotonic deadline belongs to one turn and is never restarted by visibility.
        if (current.Complete) {
            deadline ??= now + TimeSpan.FromSeconds(seconds);
            if (chatOpen || now >= deadline.Value) dismissed = true;
        }
        return canDisplay && !chatOpen && !dismissed ? current : null;
    }
}
