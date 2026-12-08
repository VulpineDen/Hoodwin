namespace Hoodwin.Desktop;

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
    internal async Task<UiMessage?> StartAsync()
    {
        automaticStartup = true;
        try
        {
            await controller.StartAsync(browseOnly: true);
            if (!automaticStartup || !restored || controller.EndingApplication) return null;
            if (!controller.ChatPickerOpen && controller.ConnectionNeedsAttention) return controller.CurrentMessage;
            if (startupChoice?.ChatId == null) return UiMessage.Resource("NoSavedChat");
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
                if (controller.PickerFailed) return controller.PickerNotice;
                if (controller.PickerSignInRequired && !openedSignIn)
                {
                    openedSignIn = true;
                    await controller.SignInToPickerAsync();
                    continue;
                }
                if (!Authorized) return controller.PickerNotice;
                if (startupChoice.Scope != controller.PickerScope)
                    return IsGateway ? UiMessage.Resource("SavedAgentUnavailable") :
                        UiMessage.Resource("AccountChanged");
                var row = controller.PickerChats.FirstOrDefault(chat => chat.Id == startupChoice.ChatId);
                if (row == null && CheckingProvisional)
                    return UiMessage.Resource("UnverifiedCodex", selectedId);
                if (Current is OpenClawProvider && row != null && row.BackingSessionId != startupChoice.BackingSessionId)
                    return UiMessage.From(OpenClawChannel.Replaced());
                if (row == null || selectedId != row.Id || Creating)
                    return UiMessage.Resource("SavedChatUnavailable");
                if (!Primary.IsEnabled) return StatusMessage(Current!.DisplayName, ready: true);

                await PrimaryAsync();
                if (!automaticStartup || controller.EndingApplication || controller.LauncherConnected) return null;
                if (!string.IsNullOrWhiteSpace(notice?.ToString())) return notice;
                return string.IsNullOrWhiteSpace(controller.Message)
                    ? UiMessage.Resource("SavedChatVerify") : controller.CurrentMessage;
            }
            return null;
        }
        catch (Exception ex) { return automaticStartup && !controller.EndingApplication ? UiMessage.From(ex) : (UiMessage?)null; }
        finally
        {
            EndAutomaticStartup();
            startupChoice = null;
            startupUpdate = null;
        }
    }
}
