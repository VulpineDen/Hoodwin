using System.Text.Json;

internal static class HandshakeFixture
{
    internal const string WrongId = "ack-wrong-id";
    const string ExtraLine = "ack-extra-line";
    const string InvalidName = "ack-invalid-name";

    internal static string Reply(string mode, string requestId, string name)
    {
        var id = mode == WrongId ? (requestId[0] == '0' ? "1" : "0") + requestId[1..] : requestId;
        var reply = $"HOODWIN_OK {id}\nHOODWIN_NAME " + JsonSerializer.Serialize(mode == InvalidName ? "" : name);
        return mode == ExtraLine ? reply + "\nunexpected third line" : reply;
    }

    internal static async Task CheckRejectedRetries(SetupController controller, Action<string> setMode,
        Func<int> submissions, Action<string, bool> check)
    {
        var destination = controller.Settings.SelectedChat;
        foreach (var mode in new[] { ExtraLine, InvalidName })
        {
            setMode(mode);
            var before = submissions();
            await controller.ConnectAsync();
            check($"The {mode} reply to a fresh handshake leaves the same chat unverified",
                destination?.Id != null && controller.Settings.ConversationId == destination.Id &&
                controller.Settings.Scope == destination.Scope && controller.Settings.OpenClawSessionId == destination.BackingSessionId && submissions() == before + 1 &&
                controller.VerifiedAgentName == null && !controller.CanAttach && controller.CanConnect);
        }
    }
}
