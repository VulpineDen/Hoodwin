using System.Windows;
using Grid = System.Windows.Controls.Grid;

namespace Hoodwin.Desktop;

public partial class LauncherView
{
    CodexChannel? draftCatalog;
    string? draftThread, stagedFolder;
    CodexModelChoice? threadChoice, newChoice;
    bool threadChoiceEdited, newChoiceEdited;
    string? RememberedId => controller.Settings.ProvisionalCodexThread ?? controller.Settings.ConversationId;
    bool EditingNewCodexChoice => Creating || selectedId == null;
    bool CheckingProvisional => !Creating && selectedId != null && selectedId == controller.PickerProvisionalId;
    CodexModelChoice? DisplayedCodexChoice => EditingNewCodexChoice ? newChoice : threadChoice;
    bool CodexChoiceAvailable => Current is not CodexProvider || CheckingProvisional ||
        CodexModels.SelectedItem is CodexModel model &&
        (DisplayedCodexChoice?.Effort == null || model.Efforts.Contains(DisplayedCodexChoice.Effort));

    void ClearCodexDraft()
    {
        draftCatalog = null;
        draftThread = stagedFolder = null;
        threadChoice = newChoice = null;
    }

    void ResizeCodexFields(object sender, SizeChangedEventArgs args)
    {
        const double ThreeFieldMinimumWidthDip = 395;
        bool compact = args.NewSize.Width < ThreeFieldMinimumWidthDip;
        ReasoningColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumnSpan(AgentField, compact ? 2 : 1);
        Grid.SetRow(ModelField, compact ? 1 : 0);
        Grid.SetRow(EffortField, compact ? 1 : 0);
        Grid.SetColumn(ModelField, compact ? 0 : 1);
        Grid.SetColumn(EffortField, compact ? 1 : 2);
    }

    void InitializeCodexCard(Func<string?> chooseFolder, Func<Task> browseCli)
    {
        BrowseCli.Click += async (_, _) => { EndAutomaticStartup(); await RunAsync(browseCli); };
        AnotherFolder.Click += (_, _) =>
        {
            if (!Authorized || !controller.CanEditDestination || chooseFolder() is not { } folder) return;
            stagedFolder = folder;
            NewChat.IsChecked = true;
            notice = null;
            Render();
        };
        CodexModels.SelectionChanged += (_, _) =>
        {
            if (!rendering && CodexModels.IsEnabled && CodexModels.SelectedItem is CodexModel model)
                EditCodexChoice(model.ChoiceFor(DisplayedCodexChoice?.Effort));
        };
        CodexEfforts.SelectionChanged += (_, _) =>
        {
            if (!rendering && CodexEfforts.IsEnabled && CodexModels.SelectedItem is CodexModel model &&
                CodexEfforts.SelectedItem is string effort && model.Efforts.Contains(effort))
                EditCodexChoice(new(model.Name, effort));
        };
    }

    void EditCodexChoice(CodexModelChoice choice)
    {
        EndAutomaticStartup();
        if (EditingNewCodexChoice) { newChoice = choice; newChoiceEdited = true; }
        else { threadChoice = choice; threadChoiceEdited = true; }
        notice = null;
        Render();
    }

    void RenderCodexCard(bool ready, bool signedIn, bool edit, ProviderDraft? draft)
    {
        bool codex = Current is CodexProvider;
        AccountCard.Visibility = codex || IsGateway ? Visibility.Collapsed : Visibility.Visible;
        CodexCard.Visibility = AnotherFolder.Visibility = codex ? Visibility.Visible : Visibility.Collapsed;
        if (Current is not CodexProvider local) return;

        bool failedDiscovery = controller.PickerUsesCodex && controller.PickerFailed && !controller.PickerSignInRequired;
        BrowseCli.Visibility = local.Cli.NeedsPath || failedDiscovery ? Visibility.Visible : Visibility.Collapsed;
        BrowseCli.IsEnabled = edit && !controller.PickerBusy && controller.PickerUsesCodex;
        CodexVersion.Text = local.Cli.DetectedVersion is { } version ? "Codex CLI " + version : local.Cli.Status;
        CodexAgent.IsEnabled = AnotherFolder.IsEnabled = ready;
        var channel = Authorized ? controller.PickerModelChannel : null;
        if (channel != null)
        {
            CodexAgent.ItemsSource = controller.PickerAgents;
            CodexAgent.SelectedItem = controller.PickerAgents.FirstOrDefault(agent => agent.Id == controller.PickerScope.AgentId);
            bool reload = channel != draftCatalog;
            if (reload)
            {
                draftCatalog = channel;
                var remembered = Available(draft?.NewModel);
                newChoiceEdited = remembered != null;
                newChoice = remembered ?? controller.PickerChoice(null);
            }
            if (reload || selectedId != draftThread)
            {
                draftThread = selectedId;
                var remembered = selectedId != null ? Available(draft?.ThreadModel) : null;
                threadChoiceEdited = remembered != null;
                threadChoice = remembered ?? controller.PickerChoice(selectedId);
            }
            var choice = DisplayedCodexChoice;
            var selected = channel.FindModel(choice?.Model);
            var models = channel.Models.Where(m => !m.Hidden || m == selected).Cast<object>().ToList();
            if (selected == null && choice != null) models.Add(choice.Model);
            if (!CodexModels.Items.Cast<object>().SequenceEqual(models)) CodexModels.ItemsSource = models;
            CodexModels.SelectedItem = (object?)selected ?? choice?.Model;
            var efforts = selected?.Efforts ?? [];
            var currentEffort = choice?.Effort;
            if (currentEffort != null && !efforts.Contains(currentEffort)) efforts = [.. efforts, currentEffort];
            if (!CodexEfforts.Items.Cast<string>().SequenceEqual(efforts)) CodexEfforts.ItemsSource = efforts;
            CodexEfforts.SelectedItem = currentEffort;

            CodexModelChoice? Available(CodexModelChoice? remembered) =>
                remembered == null ? null : channel.FindModel(remembered.Model)?.ChoiceFor(remembered.Effort);
        }
        else if (!signedIn)
        {
            CodexAgent.ItemsSource = CodexModels.ItemsSource = CodexEfforts.ItemsSource = null;
            draftCatalog = null;
        }
        CodexModels.ToolTip = CodexModels.SelectedItem?.ToString();
        CodexModels.IsEnabled = ready && !CheckingProvisional && channel?.Models.Count > 0;
        CodexEfforts.IsEnabled = CodexModels.IsEnabled && CodexModels.SelectedItem is CodexModel { Efforts.Length: > 0 };

        var settings = controller.Settings;
        var folder = Creating ? stagedFolder ?? local.DefaultWorkingDirectory :
            (Conversation.SelectedItem as ChatChoice)?.WorkingDirectory ??
            (settings.Scope.ProviderId == CodexProvider.Id && selectedId == RememberedId &&
                (!Authorized || controller.PickerScope == settings.Scope) ? settings.WorkingDirectory : null);
        CodexWorkspace.Text = signedIn && folder != null ? UiLanguage.Format("Workspace", folder) : "";
    }
}
