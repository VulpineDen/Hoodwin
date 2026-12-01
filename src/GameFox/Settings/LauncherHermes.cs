using System.Windows;

namespace GameFox.Desktop;

public partial class LauncherView
{
    ProviderScope? hermesScope;
    HermesChannel? hermesCatalog;
    string? inspectedChat, newEffort, rowEffort;
    HermesReasoning? rowReasoning;
    CancellationTokenSource? hermesReading;

    bool HermesAddressMatches => controller.PickerUsesHermes && hermesScope != null &&
        hermesScope.AccountOrEndpoint == controller.PickerScope.AccountOrEndpoint;
    string? SelectedHermesEffort => Current is not HermesProvider ? null : Creating ? newEffort : rowEffort;

    void InitializeHermesCard()
    {
        HermesUrl.TextChanged += async (_, _) =>
        {
            if (rendering || Current is not HermesProvider || !controller.CanEditDestination) return;
            hermesScope = null;
            ClearHermesSelection();
            await RunAsync(controller.InvalidatePickerAddressAsync);
        };
        TestHermes.Click += async (_, _) =>
        {
            if (!controller.CanEditDestination) return;
            var endpoint = HermesAccess.Endpoint(HermesUrl.Text);
            if (endpoint == null)
            {
                notice = HermesAccess.AddressGuidance;
                Render();
                return;
            }
            if (hermesScope?.AccountOrEndpoint != endpoint.AbsoluteUri)
            {
                var saved = controller.Settings.Scope;
                hermesScope = saved.ProviderId == HermesProvider.Id && saved.AccountOrEndpoint == endpoint.AbsoluteUri
                    ? saved : new(HermesProvider.Id, endpoint.AbsoluteUri);
                selectedId = hermesScope == saved ? controller.Settings.ConversationId : null;
            }
            notice = null;
            await RunAsync(ResumeBrowsingAsync);
        };
        HermesProfiles.SelectionChanged += async (_, _) =>
        {
            if (rendering || !Authorized || !controller.CanEditDestination || HermesProfiles.SelectedItem is not ProviderAgent agent) return;
            var scope = controller.PickerScope with { AgentId = agent.Id };
            if (scope == controller.PickerScope) return;
            ClearHermesSelection();
            hermesScope = scope;
            selectedId = scope == controller.Settings.Scope ? controller.Settings.ConversationId : null;
            await RunAsync(ResumeBrowsingAsync);
        };
        HermesLevels.SelectionChanged += (_, _) =>
        {
            if (rendering || !HermesLevels.IsEnabled || HermesLevels.SelectedItem is not string label) return;
            var explicitLevel = HermesProvider.Efforts.Contains(label) ? label : null;
            if (Creating || inspectedChat == null) newEffort = explicitLevel;
            else rowEffort = explicitLevel ?? "reset";
            notice = null;
        };
    }

    void ResetHermesAddress()
    {
        CancelHermesReading();
        hermesCatalog = null;
        hermesScope = Current is HermesProvider current ? controller.Settings.PickerStartScope(current.DefaultScope) : null;
        HermesUrl.Text = hermesScope?.AccountOrEndpoint ?? "";
        if (hermesScope != null && hermesScope != controller.Settings.Scope) selectedId = null;
    }

    void ClearHermesSelection()
    {
        selectedId = notice = null;
        NewChat.IsChecked = false;
        CancelHermesReading();
        hermesCatalog = null;
    }

    void CancelHermesReading()
    {
        var reading = hermesReading;
        hermesReading = null;
        reading?.Cancel();
    }

    async Task ReadHermesRowAsync(HermesChannel channel, string id, CancellationTokenSource reading)
    {
        try
        {
            var value = await channel.InspectReasoningAsync(id, reading.Token);
            if (hermesReading == reading) rowReasoning = value;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        { /* Optional metadata. A chat with no reported level can still connect. */ }
        finally
        {
            if (hermesReading == reading) { hermesReading = null; Render(); }
            reading.Dispose();
        }
    }

    void RenderHermesCard(bool ready, bool signedIn, bool edit)
    {
        bool hermes = Current is HermesProvider;
        HermesCard.Visibility = hermes ? Visibility.Visible : Visibility.Collapsed;
        if (!hermes) return;
        HermesUrl.IsEnabled = edit;
        TestHermes.IsEnabled = edit && (!controller.PickerBusy || !HermesAddressMatches);
        HermesProfiles.IsEnabled = ready;
        HermesLevels.IsEnabled = false;
        if (!ready)
        {
            CancelHermesReading();
            if (!signedIn)
            {
                hermesCatalog = null;
                HermesProfiles.ItemsSource = HermesLevels.ItemsSource = null;
            }
            else if (controller.LauncherConnected && controller.ActiveHermes is { CanChooseEffort: true, Effort.Length: > 0 } active)
                HermesLevels.SelectedItem = active.Effort;
            return;
        }
        var channel = controller.HermesPicker!;
        HermesProfiles.ItemsSource = controller.PickerAgents;
        HermesProfiles.SelectedItem = controller.PickerAgents.FirstOrDefault(agent => agent.Id == controller.PickerScope.AgentId);
        bool changed = channel != hermesCatalog;
        if (changed) { hermesCatalog = channel; newEffort = null; }
        var id = controller.PickerChats.Any(row => row.Id == selectedId) ? selectedId : null;
        if (changed || inspectedChat != id)
        {
            CancelHermesReading();
            inspectedChat = id;
            rowEffort = null;
            rowReasoning = null;
            if (id != null)
            {
                const int ReasoningLookupSeconds = 8;
                hermesReading = new(TimeSpan.FromSeconds(ReasoningLookupSeconds));
                _ = ReadHermesRowAsync(channel, id, hermesReading);
            }
        }
        bool forNew = Creating || id == null;
        bool available = forNew ? channel.CanChooseEffort : rowReasoning?.Available == true;
        var profileDefault = string.IsNullOrWhiteSpace(channel.ProfileDefaultEffort) ? HermesEfforts.Default :
            $"{HermesEfforts.Default} ({channel.ProfileDefaultEffort})";
        string[] levels = available ? [profileDefault, .. HermesProvider.Efforts] :
            [!forNew && hermesReading != null ? "Reading…" : channel.ProfileReasoningUnknown ? "Support unknown" : "Unavailable"];
        if (!HermesLevels.Items.Cast<string>().SequenceEqual(levels)) HermesLevels.ItemsSource = levels;
        var level = forNew ? newEffort : rowEffort ?? rowReasoning?.Level;
        HermesLevels.SelectedItem = available && HermesProvider.Efforts.Contains(level) ? level : levels[0];
        HermesLevels.IsEnabled = available;
    }
}
