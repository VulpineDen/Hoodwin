namespace GameFox.Desktop;

public partial class LauncherView
{
    bool automaticStartup;
    ProviderDraft? startupChoice;
    TaskCompletionSource? startupUpdate;
    internal bool RestoringConnection => restored && automaticStartup;

    void EndAutomaticStartup()
    {
        automaticStartup = false;
        startupUpdate?.TrySetResult();
    }

    // The launcher owns the displayed, validated choice, including edits made before FOX IT!.
    internal async Task<string?> StartAsync()
    {
        automaticStartup = true;
        try
        {
            await controller.StartAsync(browseOnly: true);
            if (!automaticStartup || !restored || controller.EndingApplication) return null;
            if (!controller.ChatPickerOpen && controller.ConnectionNeedsAttention) return controller.Message;
            if (startupChoice?.ChatId == null) return "No saved conversation is selected. Choose a conversation in GameFox.";
            bool openedSignIn = false;
            while (automaticStartup && !controller.EndingApplication)
            {
                if (controller.SigningIn || controller.PickerBusy || hermesReading != null)
                {
                    // Sign-in, delayed sidebar hydration and optional Hermes metadata finish independently.
                    startupUpdate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await startupUpdate.Task;
                    continue;
                }
                if (openedSignIn && controller.PickerSignInCancelled) return null;
                if (controller.PickerFailed) return controller.PickerMessage;
                if (controller.PickerSignInRequired && !openedSignIn)
                {
                    openedSignIn = true;
                    await controller.SignInToPickerAsync();
                    continue;
                }
                if (!Authorized) return controller.PickerMessage;
                if (startupChoice.Scope != controller.PickerScope)
                    return IsGateway ? "The saved agent or profile is unavailable. Choose a conversation again." :
                        "The signed-in account has changed. Choose a conversation for this account.";
                var row = controller.PickerChats.FirstOrDefault(chat => chat.Id == startupChoice.ChatId);
                if (row == null && CheckingProvisional)
                    return $"Codex chat creation is unconfirmed. Press FOX IT! to check thread {selectedId}.";
                if (Current is OpenClawProvider && row != null && row.BackingSessionId != startupChoice.BackingSessionId)
                    return OpenClawChannel.Replaced().Message;
                if (row == null || selectedId != row.Id || Creating)
                    return "The saved conversation is unavailable. Choose another conversation.";
                if (!Primary.IsEnabled) return StatusMessage(Current!.DisplayName, ready: true);

                await PrimaryAsync();
                if (!automaticStartup || controller.EndingApplication || controller.LauncherConnected) return null;
                if (!string.IsNullOrWhiteSpace(notice)) return notice;
                return string.IsNullOrWhiteSpace(controller.Message)
                    ? "GameFox could not verify the saved conversation. Select it again and press FOX IT!." : controller.Message;
            }
            return null;
        }
        catch (Exception ex) { return automaticStartup && !controller.EndingApplication ? ex.Message : null; }
        finally
        {
            EndAutomaticStartup();
            startupChoice = null;
            startupUpdate = null;
        }
    }
}
