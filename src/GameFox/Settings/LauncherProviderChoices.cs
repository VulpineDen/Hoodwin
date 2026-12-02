namespace GameFox.Desktop;

public partial class LauncherView
{
    ProviderDraft? pendingDraft;

    void RememberProviderChoice()
    {
        var scope = controller.PickerScope;
        var id = editingId ? controller.ParsePickerInput(Manual.Text) : selectedId;
        if (editingId && id == null && !Creating) return;
        bool codex = Current is CodexProvider;
        var draft = new ProviderDraft(scope, id, Current is OpenClawProvider ? selectedClawSessionId : null,
            editingId && id != null ? Manual.Text : null, Creating, codex ? stagedFolder : null,
            codex && threadChoiceEdited ? threadChoice : null, codex && newChoiceEdited ? newChoice : null,
            IsGateway ? rowEffort : null, IsGateway ? newEffort : null);
        try { controller.RememberLauncherChoice(draft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notice = "Could not save the launcher choice. " + ex.Message; }
    }

    ProviderDraft? RestoreProviderChoice()
    {
        var draft = pendingDraft;
        if (draft == null) return null;
        // The authorized WebView can publish an empty or partial sidebar before the remembered row arrives.
        if (Current is ChatGptProvider && !draft.NewChat && draft.ChatId != null && draft.Scope == controller.PickerScope &&
            !controller.PickerChats.Any(row => row.Id == draft.ChatId)) return null;
        pendingDraft = null;
        selectedId = selectedClawSessionId = null;
        if (draft.Scope != controller.PickerScope) return null;

        var row = controller.PickerChats.FirstOrDefault(chat => chat.Id == draft.ChatId);
        bool matchesRow = row != null && row.BackingSessionId == draft.BackingSessionId;
        bool recoveringThread = draft.ChatId != null && draft.ChatId == controller.PickerProvisionalId;
        if (matchesRow || recoveringThread)
        {
            selectedId = draft.ChatId;
            selectedClawSessionId = draft.BackingSessionId;
            if (Current is ChatGptProvider && draft.ManualInput != null && controller.ParsePickerInput(draft.ManualInput) == selectedId)
            {
                Manual.Text = draft.ManualInput;
                editingId = true;
            }
        }
        if (draft.NewChat && controller.PickerClaw is not { CanCreate: false } &&
            (draft.Folder == null || Directory.Exists(draft.Folder)))
        {
            NewChat.IsChecked = true;
            stagedFolder = draft.Folder;
        }
        return draft;
    }
}
