using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Hoodwin.Desktop;

public partial class LauncherView
{
    ProviderScope? gatewayScope;
    HermesChannel? hermesCatalog;
    OpenClawChannel? clawCatalog;
    readonly System.Windows.Controls.ComboBoxItem unlistedClawLevel = new() { IsEnabled = false };
    string? selectedClawSessionId;
    string? inspectedChat, newEffort, rowEffort;
    HermesReasoning? rowReasoning;
    CancellationTokenSource? hermesReading;

    bool IsGateway => Current is HermesProvider or OpenClawProvider;
    bool CanChooseClawAgent => Current is OpenClawProvider && GatewayAddressMatches && controller.CanEditDestination &&
        !controller.PickerBusy && controller.PickerClaw is { Authenticated: true } && controller.PickerAgents.Count != 0;
    bool GatewayAddressMatches => gatewayScope != null && gatewayScope.ProviderId == controller.PickerScope.ProviderId &&
        gatewayScope.AccountOrEndpoint == controller.PickerScope.AccountOrEndpoint;
    string? SelectedGatewayEffort => IsGateway ? Creating ? newEffort : rowEffort : null;

    void InitializeGatewayCard()
    {
        GatewayUrl.TextChanged += async (_, _) =>
        {
            if (rendering || !IsGateway || !controller.CanEditDestination) return;
            EndAutomaticStartup();
            pendingDraft = null;
            gatewayScope = null;
            ClearGatewaySelection();
            await RunAsync(controller.InvalidatePickerAddressAsync);
        };
        TestGateway.Click += async (_, _) =>
        {
            if (!controller.CanEditDestination || Current == null) return;
            EndAutomaticStartup();
            bool claw = Current is OpenClawProvider;
            var endpoint = claw ? OpenClawAccess.Endpoint(GatewayUrl.Text) : HermesAccess.Endpoint(GatewayUrl.Text);
            if (endpoint == null)
            {
                notice = UiMessage.Resource(claw ? "ClawUrlRules" : "WebappUrlRules");
                Render();
                return;
            }
            if (gatewayScope?.AccountOrEndpoint != endpoint.AbsoluteUri)
            {
                var saved = controller.Settings.Scope;
                gatewayScope = saved.ProviderId == Current.DefaultScope.ProviderId && saved.AccountOrEndpoint == endpoint.AbsoluteUri
                    ? saved : new(Current.DefaultScope.ProviderId, endpoint.AbsoluteUri);
                RestoreGatewaySelection();
            }
            notice = null;
            await RunAsync(ResumeBrowsingAsync);
        };
        GatewayAgents.SelectionChanged += async (_, _) =>
        {
            if (rendering || !(Authorized || CanChooseClawAgent) || !controller.CanEditDestination || GatewayAgents.SelectedItem is not ProviderAgent agent) return;
            var scope = controller.PickerScope with { AgentId = agent.Id };
            if (scope == controller.PickerScope) return;
            EndAutomaticStartup();
            pendingDraft = null;
            ClearGatewaySelection();
            gatewayScope = scope;
            RestoreGatewaySelection();
            await RunAsync(ResumeBrowsingAsync);
        };
        GatewayLevels.SelectionChanged += (_, _) =>
        {
            if (rendering || !GatewayLevels.IsEnabled || GatewayLevels.SelectedItem is not string label) return;
            EndAutomaticStartup();
            var explicitLevel = Current is OpenClawProvider
                ? (ClawReasoning()?.Levels.Contains(label) == true ? label : null)
                : (HermesProvider.Efforts.Contains(label) ? label : null);
            if (Creating || inspectedChat == null) newEffort = explicitLevel;
            else rowEffort = explicitLevel ?? "reset";
            notice = null;
            Render();
        };
    }

    void ResetGatewayAddress(ProviderScope? remembered = null)
    {
        CancelHermesReading();
        hermesCatalog = null;
        clawCatalog = null;
        gatewayScope = IsGateway ? remembered ?? controller.Settings.PickerStartScope(Current!.DefaultScope) : null;
        GatewayUrl.Text = gatewayScope?.AccountOrEndpoint ?? "";
        if (gatewayScope == null) return;
        RestoreGatewaySelection();
        bool claw = Current is OpenClawProvider;
        GatewayUrlLabel.SetBinding(TextBlock.TextProperty, UiLanguage.Binding(claw ? "GatewayUrl" : "ServerUrl"));
        GatewayAgentLabel.SetBinding(TextBlock.TextProperty, UiLanguage.Binding(claw ? "Agent" : "AgentProfile"));
        GatewayUrl.SetBinding(AutomationProperties.NameProperty, UiLanguage.Binding(claw ? "WebSocketUrl" : "HermesWebUrl"));
        GatewayAgents.SetBinding(AutomationProperties.NameProperty, UiLanguage.Binding(claw ? "ClawAgent" : "HermesProfile"));
        GatewayLevels.SetBinding(AutomationProperties.NameProperty, UiLanguage.Binding(claw ? "ClawReasoning" : "HermesReasoning"));
    }

    void RestoreGatewaySelection()
    {
        var saved = controller.Settings;
        selectedId = gatewayScope == saved.Scope ? saved.ConversationId : null;
        selectedClawSessionId = selectedId == null ? null : saved.OpenClawSessionId;
    }

    void ClearGatewaySelection()
    {
        selectedId = selectedClawSessionId = null;
        notice = null;
        // Clear the whole selection before another render can remember its fields.
        rendering = true;
        NewChat.IsChecked = false;
        rendering = false;
        CancelHermesReading();
        hermesCatalog = null;
        clawCatalog = null;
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

    void RenderGatewayCard(bool ready, bool signedIn, bool edit, ProviderDraft? draft)
    {
        GatewayCard.Visibility = IsGateway ? Visibility.Visible : Visibility.Collapsed;
        if (!IsGateway) return;
        GatewayUrl.IsEnabled = edit;
        TestGateway.IsEnabled = edit && (!controller.PickerBusy || !GatewayAddressMatches);
        GatewayAgents.IsEnabled = ready;
        GatewayLevels.IsEnabled = false;
        if (ready || CanChooseClawAgent)
        {
            GatewayAgents.IsEnabled = true;
            GatewayAgents.ItemsSource = controller.PickerAgents;
            GatewayAgents.SelectedItem = controller.PickerAgents.FirstOrDefault(agent => agent.Id == controller.PickerScope.AgentId);
        }
        if (!ready)
        {
            CancelHermesReading();
            if (!signedIn)
            {
                hermesCatalog = null;
                clawCatalog = null;
                GatewayAgents.ItemsSource = GatewayLevels.ItemsSource = null;
            }
            else if (Current is OpenClawProvider && controller.LauncherConnected && controller.ActiveClaw?.CurrentReasoning is { } actual)
                ShowClawLevels(actual, null, false);
            else if (controller.LauncherConnected && controller.ActiveHermes is { CanChooseEffort: true, Effort.Length: > 0 } active)
                GatewayLevels.SelectedItem = active.Effort;
            return;
        }
        if (Current is OpenClawProvider)
        {
            RenderClawReasoning(controller.PickerClaw!, draft);
            return;
        }
        var channel = controller.HermesPicker!;
        bool changed = channel != hermesCatalog;
        if (changed) { hermesCatalog = channel; newEffort = channel.CanChooseEffort ? draft?.NewEffort : null; }
        var id = controller.PickerChats.Any(row => row.Id == selectedId) ? selectedId : null;
        if (changed || inspectedChat != id)
        {
            CancelHermesReading();
            inspectedChat = id;
            rowEffort = id != null ? draft?.ChatEffort : null;
            rowReasoning = null;
            if (id != null)
            {
                const int ReasoningLookupSeconds = 8;
                hermesReading = new(TimeSpan.FromSeconds(ReasoningLookupSeconds));
                _ = ReadHermesRowAsync(channel, id, hermesReading);
            }
        }
        bool forNew = Creating || id == null;
        if (hermesReading == null && rowReasoning?.Available != true) rowEffort = null;
        bool available = forNew ? channel.CanChooseEffort : rowReasoning?.Available == true;
        string defaultLabel = UiLanguage.Get("ProfileDefault");
        var profileDefault = string.IsNullOrWhiteSpace(channel.ProfileDefaultEffort) ? defaultLabel :
            $"{defaultLabel} ({channel.ProfileDefaultEffort})";
        string[] levels = available ? [profileDefault, .. HermesProvider.Efforts] :
            [!forNew && hermesReading != null ? UiLanguage.Get("Reading") : channel.ProfileReasoningUnknown ? UiLanguage.Get("SupportUnknown") : UiLanguage.Get("Unavailable")];
        if (!GatewayLevels.Items.Cast<object>().SequenceEqual(levels)) GatewayLevels.ItemsSource = levels;
        var level = forNew ? newEffort : rowEffort ?? rowReasoning?.Level;
        GatewayLevels.SelectedItem = available && HermesProvider.Efforts.Contains(level) ? level : levels[0];
        GatewayLevels.IsEnabled = available;
    }

    OpenClawReasoning? ClawReasoning() => Creating || selectedId == null ? controller.PickerClaw?.AgentReasoning :
        controller.PickerChats.FirstOrDefault(row => row.Id == selectedId && row.BackingSessionId == selectedClawSessionId)?.OpenClawReasoning;

    void RenderClawReasoning(OpenClawChannel channel, ProviderDraft? draft)
    {
        if (clawCatalog != channel)
        {
            clawCatalog = channel;
            newEffort = draft?.NewEffort is { } effort && channel.CanCreate && channel.AgentReasoning?.Allows(effort) == true ? effort : null;
            rowEffort = null;
        }
        if (inspectedChat != selectedId) rowEffort = null;
        inspectedChat = selectedId;
        if (draft?.ChatEffort is { } level && selectedId != null && channel.CanEdit &&
            controller.PickerChats.FirstOrDefault(row => row.Id == selectedId)?.OpenClawReasoning?.Allows(level) == true) rowEffort = level;
        bool forNew = Creating || selectedId == null;
        ShowClawLevels(ClawReasoning(), forNew ? newEffort : rowEffort, forNew ? channel.CanCreate : channel.CanEdit);
    }

    void ShowClawLevels(OpenClawReasoning? reasoning, string? draft, bool editable)
    {
        var reportedDefault = reasoning?.Level == null ? reasoning?.Effective : (GatewayAgents.SelectedItem as ProviderAgent)?.OpenClawReasoning?.Effective;
        var inherited = reportedDefault == null ? UiLanguage.Get("AgentDefault") : UiLanguage.Get("AgentDefault") + $" ({reportedDefault})";
        var levels = reasoning?.Levels ?? [];
        object[] labels = levels.Length > 0 ? [inherited, .. levels] : [reasoning?.Effective ?? UiLanguage.Get("Unavailable")];
        var current = draft ?? reasoning?.Level;
        object selected = labels[0];
        if (current != null && current != OpenClawReasoning.Reset)
        {
            selected = current;
            if (!labels.Contains(current))
            {
                unlistedClawLevel.Content = current;
                labels = [.. labels, unlistedClawLevel];
                selected = unlistedClawLevel;
            }
        }
        if (!GatewayLevels.Items.Cast<object>().SequenceEqual(labels)) GatewayLevels.ItemsSource = labels;
        GatewayLevels.SelectedItem = selected;
        GatewayLevels.IsEnabled = editable && levels.Length > 0;
    }
}
