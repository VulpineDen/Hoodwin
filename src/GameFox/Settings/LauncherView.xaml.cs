using System.Windows;
using System.Windows.Media.Imaging;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;

namespace GameFox.Desktop;

internal sealed record ProviderRow(ITransportProvider Transport, BitmapImage Icon)
{
    public string Name => Transport.DisplayName;
}

public partial class LauncherView : System.Windows.Controls.UserControl
{
    static readonly ChatChoice ManualEntry = new("", "Enter conversation URL or ID…");
    readonly SetupController controller;
    bool rendering, restored, editingId, returningToPicker;
    long primaryRevision;
    string? selectedId, notice, lastFailure;
    IReadOnlyList<ChatChoice>? listed;
    string? listedSavedId, listedSavedTitle;
    bool listedManual;

    internal LauncherView(SetupController controller, Action preferences, Action about, Action exit, Func<string?> chooseFolder, Func<Task> browseCli)
    {
        this.controller = controller;
        InitializeComponent();
        InitializeCodexCard(chooseFolder, browseCli);
        InitializeGatewayCard();
        Fox.Source = Artwork("fox-header-main");
        Provider.ItemsSource = controller.Providers.Select(p => new ProviderRow(p, Artwork("provider-" + p.DefaultScope.ProviderId))).ToArray();
        Provider.SelectedIndex = 0;
        Provider.SelectionChanged += async (_, _) =>
        {
            if (rendering || !controller.CanEditDestination || Current == null) return;
            ++primaryRevision;
            EndAutomaticStartup();
            ResetChoice();
            try { controller.RememberLauncherProvider(Current.DefaultScope.ProviderId); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notice = ex.Message; }
            await RunAsync(ResumeBrowsingAsync);
        };
        Conversation.SelectionChanged += (_, _) =>
        {
            if (rendering || !controller.CanEditDestination) return;
            if (Conversation.SelectedItem is ChatChoice choice)
            {
                EndAutomaticStartup();
                pendingDraft = null;
                editingId = choice == ManualEntry;
                if (!editingId) selectedId = choice.Id;
                if (Current is OpenClawProvider) selectedClawSessionId = choice.BackingSessionId;
                notice = null;
                Render();
                if (editingId) Manual.Focus();
            }
        };
        Manual.TextChanged += (_, _) => { if (!rendering) { EndAutomaticStartup(); notice = null; Render(); } };
        Manual.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.F4 || e.SystemKey == System.Windows.Input.Key.Down)
            {
                Conversation.Focus();
                Conversation.IsDropDownOpen = true;
                e.Handled = true;
            }
        };
        NewChat.Checked += StageChanged;
        NewChat.Unchecked += StageChanged;
        Primary.Click += async (_, _) => { EndAutomaticStartup(); await RunAsync(PrimaryAsync); };
        void SaveStartup(object sender, RoutedEventArgs args)
        {
            if (rendering) return;
            try { controller.SetConnectOnStartup(Startup.IsChecked == true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notice = ex.Message; Render(); }
        }
        Startup.Checked += SaveStartup;
        Startup.Unchecked += SaveStartup;
        Inspect.Click += (_, _) => controller.OpenRecoveryBrowser();
        Stop.Click += async (_, _) =>
        {
            if (System.Windows.MessageBox.Show("The exchange may already exist at the provider. Stop waiting and keep its local recovery record? Any queued message will stay unsent.",
                "Stop waiting", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                await RunAsync(() => RecoverAsync(controller.StopWaitingAsync()));
        };
        Discard.Click += async (_, _) => await RunAsync(() => RecoverAsync(controller.DiscardIdleImageAsync()));
        PreferencesItem.Click += (_, _) => preferences();
        AboutItem.Click += (_, _) => about();
        ExitItem.Click += (_, _) => exit();
        SignOutItem.Click += async (_, _) => await RunAsync(SignOutAsync);
        Gear.Click += (_, _) => { GearMenu.PlacementTarget = Gear; GearMenu.IsOpen = true; };
        controller.Changed += Render;
        controller.ConnectionVerified += EndAutomaticStartup;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Render();
    }

    internal void Release()
    {
        EndAutomaticStartup();
        CancelHermesReading();
        controller.Changed -= Render;
        controller.ConnectionVerified -= EndAutomaticStartup;
        if (controller.Conversation != null) controller.Conversation.Changed -= Render;
    }

    void StageChanged(object sender, RoutedEventArgs args)
    {
        if (rendering) return;
        EndAutomaticStartup();
        pendingDraft = null;
        if (!Creating) stagedFolder = null;
        notice = null;
        Render();
    }

    internal static BitmapImage Artwork(string name)
    {
        using var stream = typeof(LauncherView).Assembly.GetManifestResourceStream("GameFox.Assets." + name + ".png")
            ?? throw new InvalidDataException("Missing launcher artwork: " + name);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit();
        image.Freeze();
        return image;
    }

    ITransportProvider? Current => (Provider.SelectedItem as ProviderRow)?.Transport;
    ProviderScope? SignOutScope => IsGateway ? gatewayScope : Current?.DefaultScope;

    async Task SignOutAsync()
    {
        if (Current is not { } selected || SignOutScope is not { } scope || !controller.CanSignOut(selected, scope)) return;
        EndAutomaticStartup();
        var revision = ++primaryRevision;
        returningToPicker = false;
        notice = null;
        CancelHermesReading();
        try { await controller.SignOutAsync(selected, scope); }
        catch
        {
            if (revision != primaryRevision) return;
            if (!controller.PickerSignInRequired) await ResumeBrowsingAsync();
            if (revision != primaryRevision) return;
            throw;
        }
        if (revision != primaryRevision || SignOutScope?.AccountOrEndpoint != scope.AccountOrEndpoint) return;
        ClearGatewaySelection();
        if (IsGateway) gatewayScope = controller.PickerScope;
        pendingDraft = null;
        editingId = false;
        Manual.Clear();
        listed = null;
    }
    string Input => editingId ? Manual.Text : selectedId ?? "";
    bool HasValidChat => controller.ParsePickerInput(Input) != null;
    bool Authorized => Current?.DefaultScope.ProviderId == controller.PickerScope.ProviderId && controller.PickerReady &&
        (!IsGateway || GatewayAddressMatches);
    bool Creating => NewChat.IsChecked == true;
    bool EndingConnection => returningToPicker && !controller.ChatPickerOpen;

    void ResetChoice()
    {
        bool wasRendering = rendering;
        rendering = true;
        returningToPicker = false;
        NewChat.IsChecked = false;
        editingId = false;
        pendingDraft = controller.Settings.LauncherChoice(Current!.DefaultScope.ProviderId);
        selectedId = null;
        ClearCodexDraft();
        ResetGatewayAddress(pendingDraft?.Scope);
        Manual.Clear();
        listed = null;
        notice = null;
        rendering = wasRendering;
    }

    async Task RunAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (Exception ex) { notice = ex.Message; }
        finally { Render(); }
    }

    async Task ResumeBrowsingAsync()
    {
        if (!controller.CanEditDestination || !controller.CanOpenChatPicker || Current == null) return;
        var scope = IsGateway ? gatewayScope : controller.Settings.PickerStartScope(Current.DefaultScope);
        if (scope != null) await controller.BrowseAsync(scope, Current is ChatGptProvider ? pendingDraft?.ChatId : null);
    }

    async Task RecoverAsync(Task action)
    {
        await action;
        notice = controller.Message;
        await ResumeBrowsingAsync();
    }

    async Task PrimaryAsync()
    {
        if (controller.ConnectingFromLauncher)
        {
            returningToPicker = true;
            controller.CancelConnectionAttempt();
            return;
        }
        bool disconnect = controller.LauncherConnected;
        if (!disconnect && !controller.CanEditDestination) return;
        var revision = ++primaryRevision;
        notice = null;
        if (!disconnect && !Authorized)
        {
            if (IsGateway)
            {
                if (GatewayAddressMatches && controller.PickerSignInRequired) await controller.SignInToPickerAsync();
                return;
            }
            if (controller.PickerFailed || !controller.ChatPickerOpen) await ResumeBrowsingAsync();
            if (revision != primaryRevision || controller.SigningOut) return;
            if (controller.PickerSignInRequired || controller.PickerFailed && Current is ChatGptProvider)
                await controller.SignInToPickerAsync();
            return;
        }
        var retryScope = controller.PickerScope;
        var retryId = selectedId;
        var retryChoice = !disconnect && Current is CodexProvider && !Creating ? threadChoice : null;
        try
        {
            if (disconnect)
            {
                returningToPicker = true;
                await controller.DisconnectAsync();
                notice = controller.State == ConnectionState.Disconnected ? null : controller.Message;
            }
            else
            {
                var (created, completionNotice) = await controller.ConnectFromLauncherAsync(Creating, Input,
                    Current is CodexProvider ? DisplayedCodexChoice : null, stagedFolder, SelectedGatewayEffort);
                // Disconnect can complete while the verified attempt is retiring a queued turn.
                if (revision != primaryRevision) return;
                if (created != null || controller.LauncherConnected ||
                    (Current is CodexProvider || IsGateway) && Creating && completionNotice != null)
                {
                    NewChat.IsChecked = false;
                    editingId = false;
                    selectedId = created ?? (IsGateway && retryScope != controller.Settings.Scope ? null : RememberedId);
                    if (Current is OpenClawProvider) selectedClawSessionId = controller.Settings.OpenClawSessionId;
                    listed = null;
                }
                notice = completionNotice;
            }
            if (!controller.LauncherConnected)
            {
                await ResumeBrowsingAsync();
                if (notice != null && !returningToPicker && retryChoice != null && retryId == selectedId &&
                    Authorized && retryScope == controller.PickerScope)
                {
                    threadChoice = retryChoice;
                    threadChoiceEdited = true;
                }
            }
        }
        finally { if (revision == primaryRevision) returningToPicker = false; }
    }

    void Render()
    {
        if (rendering) return;
        rendering = true;
        try
        {
            string? failure = controller.ConnectionNeedsAttention ? controller.Message : null;
            if (failure != lastFailure && failure != null && !controller.CancellingConnection) notice = failure;
            lastFailure = failure;
            if (!restored && controller.LauncherAvailable)
            {
                restored = true;
                Provider.SelectedItem = Provider.Items.Cast<ProviderRow>().First(p => p.Transport == controller.LauncherStartProvider);
                ResetChoice();
                automaticStartup &= controller.Settings.ConnectOnStartup;
                if (automaticStartup) startupChoice = pendingDraft;
            }
            string name = Current?.DisplayName ?? "ChatGPT";
            bool attempting = controller.ConnectingFromLauncher, connected = controller.LauncherConnected;
            bool edit = controller.CanEditDestination && !EndingConnection;
            bool ready = Authorized && edit;
            var draft = ready ? RestoreProviderChoice() : null;
            bool readOnly = Current is OpenClawProvider && controller.PickerClaw is { Authenticated: true, CanSend: false };
            // Cancel and Disconnect retire the transport and keep the provider session during picker refresh.
            bool retainedSignIn = returningToPicker && !controller.PickerSignInRequired && !controller.PickerFailed;
            bool signedIn = !controller.SigningIn && (Authorized || attempting || connected || retainedSignIn ||
                IsGateway && GatewayAddressMatches && controller.PickerFailed && !controller.PickerSignInRequired &&
                (controller.HermesPicker is { Authenticated: true } || controller.PickerClaw is { Authenticated: true }));
            if (IsGateway && Authorized)
            {
                if (controller.PickerClaw is { CanCreate: false }) NewChat.IsChecked = false;
                if (gatewayScope?.AgentId != null && gatewayScope != controller.PickerScope)
                {
                    if (Current is OpenClawProvider && selectedId != null) notice = "The selected agent is unavailable. Choose a conversation again.";
                    selectedId = selectedClawSessionId = null;
                    NewChat.IsChecked = false;
                }
                gatewayScope = controller.PickerScope;
                if (Current is OpenClawProvider && selectedId != null && !controller.PickerChats.Any(row =>
                    row.Id == selectedId && row.BackingSessionId == selectedClawSessionId))
                {
                    selectedId = selectedClawSessionId = null;
                    notice = OpenClawChannel.Replaced().Message;
                }
            }
            Provider.IsEnabled = edit;
            Startup.IsEnabled = restored;
            Startup.IsChecked = controller.Settings.ConnectOnStartup;
            bool manualAllowed = Current is ChatGptProvider;
            UpdateRows(manualAllowed, signedIn);
            Conversation.IsEnabled = ready && !Creating;
            Conversation.ToolTip = (Conversation.SelectedItem as ChatChoice)?.DisplayTitle;
            Manual.Visibility = editingId && !Creating ? Visibility.Visible : Visibility.Collapsed;
            Manual.IsEnabled = Conversation.IsEnabled;
            NewChat.IsEnabled = ready && (Current is not OpenClawProvider || controller.PickerClaw is { CanCreate: true });
            SignOutItem.IsEnabled = !returningToPicker && controller.CanSignOut(Current, SignOutScope);
            Placeholder.Text = Conversation.SelectedItem != null ? "" : Creating ? "New chat" :
                signedIn ? "Choose a conversation" : "Sign in to choose a conversation";
            CardTitle.Text = signedIn ? name + " account" : "Connect your " + name + " account";
            CardBody.Text = signedIn ? (connected ? "This account is connected to the selected conversation." : "Choose an existing conversation or prepare a new chat for GameFox.") :
                "Sign in to access your existing conversations and create a new chat for GameFox.";
            CardState.Text = IsGateway && gatewayScope == null ? "Access not checked" :
                connected ? "Assistant · " + controller.AgentName : signedIn ? (attempting ? "Connecting" : "Signed in") :
                controller.SigningIn ? "Signing in…" : controller.PickerSignInRequired ? "Authentication required" :
                controller.PickerFailed ? "Access check failed" : "Checking access…";
            RenderCodexCard(ready, signedIn, edit, draft);
            RenderGatewayCard(ready, signedIn, edit, draft);
            if (ready && pendingDraft == null) RememberProviderChoice();
            bool canCancel = attempting && !controller.CancellingConnection;
            bool canDisconnect = connected && !returningToPicker && !controller.SigningOut;
            Primary.Content = canCancel ? "Cancel" : canDisconnect ? "Disconnect" : signedIn ? "FOX IT!" : "Sign in";
            Primary.IsEnabled = canCancel || canDisconnect || edit && (signedIn ? ready && controller.CanConfirmLauncherChoice && !readOnly && CodexChoiceAvailable &&
                    (Creating ? NewChat.IsEnabled : hermesReading == null && HasValidChat) :
                    IsGateway ? GatewayAddressMatches && controller.PickerSignInRequired :
                    controller.PickerSignInRequired || controller.PickerFailed || !controller.ChatPickerOpen && controller.CanOpenChatPicker);
            Status.Text = StatusMessage(name, ready);
            bool readySignal = IsGateway ? notice == null : Current is CodexProvider ? notice == null && !CheckingProvisional && CodexChoiceAvailable :
                lastFailure == null || notice == null;
            Signal.Fill = connected || ready && readySignal && !readOnly ? WpfBrushes.LightGreen : (WpfBrush)FindResource("Orange");
            Stop.Visibility = !attempting && !EndingConnection && controller.CanStopWaiting ? Visibility.Visible : Visibility.Collapsed;
            Discard.Visibility = !attempting && !EndingConnection && controller.CanDiscardIdleImage ? Visibility.Visible : Visibility.Collapsed;
            Inspect.Visibility = !attempting && !EndingConnection && Current is ChatGptProvider && controller.Settings.Scope == ChatGptProvider.SignedInAccount &&
                controller.CanOpenRecoveryBrowser ? Visibility.Visible : Visibility.Collapsed;
            Recovery.Visibility = !controller.SigningOut && (Stop.Visibility == Visibility.Visible || Discard.Visibility == Visibility.Visible || Inspect.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { rendering = false; startupUpdate?.TrySetResult(); }
    }

    string StatusMessage(string name, bool ready)
    {
        if (controller.SigningOut) return controller.Message;
        if (controller.CancellingConnection) return "Cancelling connection…";
        if (controller.ConnectingFromLauncher || (EndingConnection && controller.State != ConnectionState.Disconnected))
            return controller.SettingsStatus;
        if (controller.LauncherConnected) return "Connected to " + name;
        if (Current is OpenClawProvider && gatewayScope == null) return notice ?? "Choose Test to check this Gateway address.";
        if (Current is HermesProvider && gatewayScope == null) return notice ?? "Choose Test to check this Webapp address.";
        if (controller.PickerFailed) return controller.PickerMessage;
        if (controller.SigningIn) return "Complete sign-in in the opened window.";
        if (controller.PickerSignInRequired) return Current is CodexProvider ? "Sign in required. Use your local Codex account." :
            Current is OpenClawProvider ? controller.PickerMessage :
            Current is HermesProvider ? "Hermes Webapp is reachable. Sign in required." : "Sign in required";
        if (!string.IsNullOrEmpty(notice)) return notice;
        if (ready && Current is OpenClawProvider && controller.PickerClaw is { CanSend: false }) return OpenClawChannel.ReadOnlyMessage;
        if (ready && Current is OpenClawProvider && !Creating && controller.PickerChats.Count == 0)
            return NewChat.IsEnabled ? "No sessions for this agent. Choose + New chat to create one." : "This agent has no available sessions.";
        if (ready && CheckingProvisional)
            return $"Codex chat creation is unconfirmed. Press FOX IT! to check thread {selectedId}.";
        if (ready && !CodexChoiceAvailable)
            return CodexModels.Items.Count == 0 ? "Local Codex reported no available models." : "Choose an available Codex model and reasoning level.";
        if (ready && controller.CanConfirmLauncherChoice && !Creating && !HasValidChat)
            return "Ready to connect. Select a chat to continue.";
        return ready ? "Ready to connect" : "Checking authorization…";
    }

    void UpdateRows(bool manualAllowed, bool signedIn)
    {
        var rows = controller.PickerChats;
        var settings = controller.Settings;
        bool sameProvider = Current?.DefaultScope.ProviderId == settings.Scope.ProviderId;
        if (IsGateway)
        {
            if (controller.ConnectingFromLauncher && !controller.ChatPickerOpen) return;
            sameProvider = gatewayScope == settings.Scope && (controller.LauncherConnected || rows.Any(row => row.Id == settings.ConversationId));
        }
        if (Current is CodexProvider && Authorized && controller.PickerScope != settings.Scope) sameProvider = false;
        if (Current is CodexProvider && controller.ConnectingFromLauncher && !controller.ChatPickerOpen) return;
        var savedId = sameProvider ? RememberedId : null;
        var savedTitle = sameProvider && settings.ProvisionalCodexThread is { } provisional ? "Unconfirmed Codex chat · " + provisional :
            sameProvider ? settings.ConversationTitle : null;
        if (listed != rows || savedId != listedSavedId || savedTitle != listedSavedTitle || manualAllowed != listedManual)
        {
            listed = rows; listedSavedId = savedId; listedSavedTitle = savedTitle; listedManual = manualAllowed;
            var choices = rows.ToList();
            if (savedId != null && choices.All(c => c.Id != savedId)) choices.Add(new(savedId, savedTitle ?? savedId, settings.WorkingDirectory));
            if (manualAllowed) choices.Add(ManualEntry);
            Conversation.ItemsSource = choices;
        }
        if (savedId != null && controller.LauncherConnected) selectedId = savedId;
        Conversation.SelectedItem = !signedIn || (Current is CodexProvider || IsGateway) && Creating && !controller.LauncherConnected ? null : editingId ? ManualEntry :
            Conversation.Items.Cast<ChatChoice>().FirstOrDefault(c => c.Id == selectedId);
    }
}
