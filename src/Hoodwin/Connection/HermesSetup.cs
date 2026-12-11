internal sealed partial class SetupController
{
    public bool HermesSelected => provider is HermesProvider;
    public bool PickerUsesHermes => _pickerProvider is HermesProvider;
    public HermesChannel? HermesPicker => _pickerChannel as HermesChannel;
    public bool NewHermesEffortAvailable => _pickerChannel is HermesChannel { CanChooseEffort: true } && PickerReady;
    public HermesChannel? ActiveHermes => provider is HermesProvider hermes && hermes.Channel.SessionId != null &&
        hermes.Channel.Scope == Settings.Scope && hermes.Channel.SessionId == Settings.ConversationId ? hermes.Channel : null;

    void SaveHermesTitle(string title)
    {
        if (Settings.ConversationTitlePending || Settings.ConversationTitle != title)
            ApplySettings(Settings with { ConversationTitle = title, ConversationTitlePending = false });
    }
}
