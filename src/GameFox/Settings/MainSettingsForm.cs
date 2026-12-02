// The idle shell shows only the saved active chat. Browsing chats has an explicit,
// temporary browser lifetime in ChatPickerForm, separate from a game attachment.
internal class MainSettingsForm : GameFoxForm
{
    const float ActiveChatFontSizePoints = 12;
    static readonly Size ConnectionLabelMaximumSize = new(650, 0);
    static readonly Padding SectionMargin = new(3, 18, 3, 12);
    const int TimeoutFieldWidth = 80;

    readonly SetupController controller;
    readonly Label active = new() { AutoSize = true, MaximumSize = ConnectionLabelMaximumSize, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, ActiveChatFontSizePoints, FontStyle.Bold) };
    readonly Label providerName = new() { AutoSize = true };
    readonly Label status = new() { AutoSize = true, MaximumSize = ConnectionLabelMaximumSize, Margin = SectionMargin, AccessibleName = "Connection status" };
    readonly Button connect = new() { Text = "Connect", AutoSize = true };
    readonly Button applyTimeout = new() { Text = "Apply", AccessibleName = "Apply handshake timeout", AutoSize = true };
    readonly Button choose = new() { Text = "Choose or create chat", AutoSize = true };
    readonly Label cliStatus = new() { AutoSize = true };
    readonly Button browseCli = new() { Text = "Browse for codex.exe…", AutoSize = true };
    readonly CodexModelFields modelFields = new();
    readonly OpenClawReasoningField clawReasoning = new();
    readonly ComboBox hermesEffort = HermesEfforts.Combo("Hermes reasoning level");
    readonly Label hermesEffortLabel = new() { AutoSize = true };
    readonly Label agentName = new() { AutoSize = true, AccessibleName = "Agent name" };
    readonly Button disconnect = new() { Text = "Disconnect", AutoSize = true };
    readonly Button signIn = new() { Text = "Sign in", AutoSize = true };
    readonly Button cancel = new() { Text = "Cancel operation", AutoSize = true };
    readonly Button discard = new() { Text = "Discard unsent attachment", AutoSize = true };
    readonly Button openRecovery = new() { Text = "Open ChatGPT", AutoSize = true };
    readonly Button stopWaiting = new() { Text = "Stop waiting", AutoSize = true };
    readonly Button tray = new() { Text = "Continue in tray", AutoSize = true };
    readonly NumericUpDown handshakeTimeout = new() { Minimum = HandshakeLimits.MinSeconds, Maximum = HandshakeLimits.MaxSeconds, Value = HandshakeLimits.DefaultSeconds, Width = TimeoutFieldWidth, AccessibleName = "Handshake timeout in seconds" };
    readonly CheckBox overlay = new() { Text = "Enable overlay and hotkeys", AutoSize = true, Margin = SectionMargin };
    bool rendering;
    readonly CheckBox minimizeWhenReady = new() { Text = "Automatically minimize to tray", AutoSize = true };
    int displayedTimeout;
    readonly CheckBox experimentalText = new() { Text = "Experimental Text Render", AutoSize = true };
    public event Action? TrayRequested;
    public MainSettingsForm(SetupController controller, bool preferencesOnly = false)
    {
        this.controller = controller;
        var activeChatHeadingMargin = new Padding(3, 18, 3, 8);
        var timeoutRowMargin = new Padding(3, 12, 3, 0);
        var timeoutLabelMargin = new Padding(3, 5, 8, 3);
        Text = "GameFox — Welcome and settings"; Size = SettingsLayout.WindowSize; MinimumSize = SettingsLayout.MinimumWindowSize; StartPosition = FormStartPosition.CenterScreen;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = SettingsLayout.PagePadding, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        panel.Controls.Add(new Label { Text = "GameFox", Font = new(Font.FontFamily, SettingsLayout.WindowTitleFontSizePoints, FontStyle.Bold), AutoSize = true });
        panel.Controls.Add(new Label { Text = "Active conversation", AutoSize = true, Margin = activeChatHeadingMargin });
        panel.Controls.Add(providerName); panel.Controls.Add(active); panel.Controls.Add(choose); panel.Controls.Add(cliStatus); panel.Controls.Add(browseCli);
        panel.Controls.Add(modelFields); panel.Controls.Add(clawReasoning); panel.Controls.Add(hermesEffortLabel); panel.Controls.Add(hermesEffort); panel.Controls.Add(agentName); panel.Controls.Add(status);
        var actions = new FlowLayoutPanel { AutoSize = true }; actions.Controls.Add(connect); actions.Controls.Add(disconnect); actions.Controls.Add(signIn); actions.Controls.Add(cancel); actions.Controls.Add(discard); panel.Controls.Add(actions);
        var recoveryActions = new FlowLayoutPanel { AutoSize = true }; recoveryActions.Controls.Add(openRecovery); recoveryActions.Controls.Add(stopWaiting); panel.Controls.Add(recoveryActions);
        var timeoutRow = new FlowLayoutPanel { AutoSize = true, Margin = timeoutRowMargin };
        timeoutRow.Controls.Add(new Label { Text = "Handshake timeout (seconds)", AutoSize = true, Margin = timeoutLabelMargin });
        timeoutRow.Controls.Add(handshakeTimeout); timeoutRow.Controls.Add(applyTimeout); panel.Controls.Add(timeoutRow);
        panel.Controls.Add(overlay); panel.Controls.Add(experimentalText); panel.Controls.Add(tray);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var connection = new TabPage("Connection"); connection.Controls.Add(panel);
        var game = new TabPage("Overlay"); game.Controls.Add(new GameSessionPanel(controller));
        var memory = new TabPage("Memory"); memory.Controls.Add(new HistoryOptionsPanel(controller));
        var debug = new TabPage("Debug"); debug.Controls.Add(new DebugOptionsPanel(controller));
        tabs.TabPages.AddRange([connection, game, memory, debug]); Controls.Add(tabs);
        choose.Click += (_, _) => { if (controller.CanOpenChatPicker) { using var picker = new ChatPickerForm(controller); picker.ShowDialog(this); } };
        connect.Click += async (_, _) => await controller.ConnectAsync();
        browseCli.Click += async (_, _) => await BrowseCodexAsync(this, controller, false);
        modelFields.ChoiceChanged += async choice => await controller.SetChatModelAsync(choice);
        clawReasoning.Edited += async level => await controller.SetClawEffortAsync(level);
        hermesEffort.SelectionChangeCommitted += async (_, _) => {
            if (hermesEffort.SelectedItem is string level) await controller.SetHermesEffortAsync(HermesEfforts.Value(level) ?? "reset");
        };
        disconnect.Click += async (_, _) => await controller.DisconnectAsync();
        signIn.Click += (_, _) => controller.SignIn();
        cancel.Click += (_, _) => controller.CancelMessageOperation();
        discard.Click += async (_, _) => await controller.DiscardIdleImageAsync();
        openRecovery.Click += (_, _) => controller.OpenRecoveryBrowser();
        stopWaiting.Click += async (_, _) => {
            if (controller.CanStopWaiting && MessageBox.Show(this,
                $"Stop waiting for the unresolved exchange? It may already exist in {controller.ProviderName}. GameFox will not resend it or mark it successful. Any queued message will remain unsent. A private recovery record will preserve the available receipt and payload, except content you cleared from history.",
                "Stop waiting", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                await controller.StopWaitingAsync();
        };
        tray.Click += (_, _) => TrayRequested?.Invoke();
        handshakeTimeout.ValueChanged += (_, _) => applyTimeout.Enabled = controller.CanReconnect && handshakeTimeout.Value != controller.Settings.HandshakeTimeoutSeconds;
        async Task SaveTimeoutAsync()
        {
            try { await controller.SetHandshakeTimeoutSeconds((int)handshakeTimeout.Value); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Render();
                if (preferencesOnly) MessageBox.Show(this, ex.Message, "Could not save handshake timeout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else status.Text = "Could not save handshake timeout. " + ex.Message;
            }
        }
        applyTimeout.Click += async (_, _) => await SaveTimeoutAsync();
        overlay.CheckedChanged += (_, _) => { if (!rendering) controller.SetOverlay(overlay.Checked); };
        experimentalText.CheckedChanged += (_, _) => {
            if (rendering) return;
            try { controller.SetExperimentalTextRender(experimentalText.Checked); Render(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Render(); status.Text = "Could not save text-render preference. " + ex.Message; }
        };
        if (preferencesOnly)
        {
            // Only independent preferences are reachable while the launcher owns the destination.
            Text = "GameFox — Preferences";
            connection.Text = "General";
            applyTimeout.Visible = false;
            handshakeTimeout.Leave += async (_, _) => await SaveTimeoutAsync();
            FormClosing += async (_, _) => await SaveTimeoutAsync();
            var general = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = SettingsLayout.PagePadding,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            minimizeWhenReady.CheckedChanged += (_, _) =>
            {
                if (rendering) return;
                try { controller.SetMinimizeToTrayWhenReady(minimizeWhenReady.Checked); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Render();
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            general.Controls.AddRange([new Label { Text = "Application", AutoSize = true }, minimizeWhenReady, overlay, experimentalText,
                new Label { Text = "Connection", AutoSize = true, Margin = SectionMargin }, timeoutRow]);
            panel.Visible = false;
            connection.Controls.Add(general);
        }
        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Disposed += (_, _) => { controller.Changed -= Render; if (controller.Conversation != null) controller.Conversation.Changed -= Render; };
        Render();
    }
    void Render()
    {
        if (IsDisposed) return;
        rendering = true;
        minimizeWhenReady.Checked = controller.Settings.MinimizeToTrayWhenReady;
        modelFields.ShowChoice(controller.ChatModelChannel, controller.ChatModelChoice, controller.CanChooseChatModel);
        var reasoning = controller.ActiveClaw is { CanEdit: true } claw ? claw.CurrentReasoning : null;
        clawReasoning.ShowReasoning(reasoning, null, controller.CanSetClawEffort, reasoning?.Effective is { } effectiveLevel
            ? "Reasoning level · effective: " + effectiveLevel : "Reasoning level");
        var hermes = controller.ActiveHermes;
        hermesEffort.Visible = hermesEffortLabel.Visible = hermes?.CanChooseEffort == true;
        hermesEffort.Enabled = controller.CanSetHermesEffort;
        hermesEffort.SelectedItem = hermes?.Effort is { Length: > 0 } effort ? effort : HermesEfforts.Default;
        hermesEffortLabel.Text = hermes?.EffectiveEffort is { Length: > 0 } effective ? "Reasoning level · effective: " + effective : "Reasoning level";
        agentName.Visible = (controller.CodexSelected || controller.HermesSelected || controller.ActiveClaw != null) && controller.Settings.ConversationId != null;
        agentName.Text = controller.BackgroundHandshake ? "Checking agent name…" :
            controller.VerifiedAgentName is { } name ? "Agent: " + name : "Agent name not verified.";
        cliStatus.Visible = controller.CodexSelected && !(controller.CliNeedsPath && controller.SettingsStatus.Contains(controller.CliStatus));
        cliStatus.Text = controller.CliStatus;
        browseCli.Visible = controller.CodexSelected && controller.CliNeedsPath;
        providerName.Text = controller.ProviderName + (controller.Settings.Scope.AgentId is { } agent ? " · " + agent : "") +
            (controller.ActiveClaw == null ? "" : " · " + controller.Settings.Scope.AccountOrEndpoint);
        active.Text = controller.Settings.ProvisionalCodexThread != null ? "New Codex chat — creation unconfirmed" :
            controller.Settings.NewChatPending && (controller.HermesSelected || controller.ActiveClaw != null) ? $"New {controller.ProviderName} chat — awaiting confirmation" :
            controller.Settings.NewChatPending ? "New chat — created on connection" : controller.Settings.ConversationId == null ? "No chat selected" : controller.Settings.ConversationTitle ?? controller.Settings.ConversationId;
        status.Text = controller.SettingsStatus;
        connect.Enabled = controller.CanConnect;
        choose.Enabled = controller.CanOpenChatPicker;
        disconnect.Enabled = controller.CanDisconnect;
        signIn.Visible = controller.CanSignIn && !controller.CodexSelected; signIn.Enabled = controller.CanSignIn;
        cancel.Visible = cancel.Enabled = controller.CanCancelMessageOperation;
        discard.Visible = controller.CanDiscardIdleImage; discard.Enabled = controller.CanDiscardIdleImage;
        openRecovery.Text = "Open " + controller.ProviderName;
        openRecovery.Visible = controller.CanOpenRecoveryBrowser && !controller.CodexSelected && !controller.HermesSelected && controller.ActiveClaw == null; openRecovery.Enabled = controller.CanOpenRecoveryBrowser;
        stopWaiting.Visible = controller.CanStopWaiting; stopWaiting.Enabled = controller.CanStopWaiting;
        if (displayedTimeout != controller.Settings.HandshakeTimeoutSeconds)
        {
            displayedTimeout = controller.Settings.HandshakeTimeoutSeconds;
            handshakeTimeout.Value = displayedTimeout;
        }
        handshakeTimeout.Enabled = controller.CanReconnect;
        applyTimeout.Enabled = handshakeTimeout.Enabled && handshakeTimeout.Value != displayedTimeout;
        overlay.Checked = controller.Settings.OverlayEnabled;
        experimentalText.Checked = controller.Settings.ExperimentalTextRender;
        experimentalText.Enabled = controller.CanChangeTextRender;
        tray.Enabled = controller.BackgroundHandshake || !controller.Busy && controller.CanContinue;
        rendering = false;
    }

    internal static async Task BrowseCodexAsync(Form owner, SetupController controller, bool inPicker)
    {
        using var dialog = new OpenFileDialog { Title = "Select the local Codex CLI", Filter = "Codex CLI (codex.exe)|codex.exe",
            CheckFileExists = true, RestoreDirectory = true };
        if (dialog.ShowDialog(owner) == DialogResult.OK) await controller.SelectExecutableAsync(dialog.FileName, inPicker);
    }
}

internal class ChatPickerForm : GameFoxForm
{
    static readonly Padding PickerPadding = new(20);
    static readonly Size PickerSize = new(720, 540);
    static readonly Size MinimumPickerSize = new(620, 460);
    static readonly int[] RowHeights = [42, 42, 44, 40, SettingsLayout.FillRemainingHeight, 34, 42, 42];

    readonly SetupController controller;
    readonly Label status = new() { Dock = DockStyle.Fill, AccessibleName = "Connection status" };
    readonly ListBox chats = new() { Dock = DockStyle.Fill, DisplayMember = nameof(ChatChoice.DisplayTitle), IntegralHeight = false };
    readonly Button browseCli = new() { Text = "Browse for codex.exe…", AutoSize = true };
    readonly TextBox conversation = new() { Dock = DockStyle.Fill, PlaceholderText = "Conversation URL or ID", AccessibleName = "Conversation URL or ID" };
    readonly Button signIn = new() { Text = "Sign in", AutoSize = true };
    readonly Button signOut = new() { Text = "Sign out", AutoSize = true };
    readonly Button refresh = new() { Text = "Refresh", AutoSize = true };
    readonly Button save = new() { Text = "Save selected chat", AutoSize = true };
    readonly Button create = new() { Text = "Use new chat", AutoSize = true };
    readonly Button createInFolder = new() { Text = "New chat in another folder…", AutoSize = true };
    const int EndpointWidth = 220;
    readonly TextBox endpoint = new() { Width = EndpointWidth, AccessibleName = "Hermes Webapp URL" };
    readonly Button loadEndpoint = new() { AutoSize = true, Text = "Load URL" };
    readonly Label chatEffortLabel = new() { AutoSize = true };
    readonly ComboBox chatEffort = HermesEfforts.Combo("Hermes reasoning level");
    HermesChannel? effortChannel;
    string? effortChat;
    HermesReasoning? rowReasoning;
    CancellationTokenSource? readingEffort;
    bool effortEdited, signingOut;
    ProviderScope? renderedEndpointScope;
    OpenClawChannel? displayedClaw;
    string? clawDraftEffort;
    readonly ComboBox providers = new() { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ITransportProvider.DisplayName), AccessibleName = "Provider" };
    readonly ComboBox agents = new() { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProviderAgent.Title), AccessibleName = "Agent or profile" };
    readonly FlowLayoutPanel agentRow = new() { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly CodexModelFields modelFields = new();
    readonly OpenClawReasoningField clawReasoning = new();
    CodexChannel? displayedChannel;
    string? displayedChat;
    CodexModelChoice? draftChoice;
    bool choiceEdited;
    IReadOnlyList<ProviderAgent>? listedAgents;
    IReadOnlyList<ChatChoice>? listed;
    bool rendering, closing;
    public ChatPickerForm(SetupController controller, Func<IWin32Window, string?>? chooseFolder = null)
    {
        this.controller = controller;
        Text = "GameFox — Choose chat"; Size = PickerSize; MinimumSize = MinimumPickerSize; StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = PickerPadding, ColumnCount = 1, RowCount = RowHeights.Length };
        foreach (var height in RowHeights)
            layout.RowStyles.Add(height == SettingsLayout.FillRemainingHeight
                ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        var providerRow = new FlowLayoutPanel { Dock = DockStyle.Fill };
        providerRow.Controls.Add(new Label { Text = "Provider", AutoSize = true }); providerRow.Controls.Add(providers);
        providerRow.Controls.Add(endpoint); providerRow.Controls.Add(loadEndpoint);
        loadEndpoint.Click += async (_, _) => await (controller.PickerClaw == null ? controller.BrowseHermesAsync(endpoint.Text) : controller.BrowseClawAsync(endpoint.Text));
        endpoint.TextChanged += (_, _) => { if (!rendering) Render(); };
        layout.Controls.Add(providerRow, 0, 0);
        agentRow.Controls.Add(new Label { Text = "Agent or profile", AutoSize = true }); agentRow.Controls.Add(agents);
        agentRow.Controls.Add(modelFields); agentRow.Controls.Add(clawReasoning); agentRow.Controls.Add(chatEffortLabel); agentRow.Controls.Add(chatEffort);
        clawReasoning.Edited += effort => { clawDraftEffort = effort; Render(); };
        chatEffort.SelectedIndexChanged += (_, _) => { if (!rendering) effortEdited = true; };
        layout.Controls.Add(agentRow, 0, 1);
        modelFields.ChoiceChanged += choice => { draftChoice = choice; choiceEdited = true; Render(); };
        providers.Items.AddRange(controller.Providers.ToArray());
        providers.SelectedItem = controller.Providers.FirstOrDefault(p => p.DefaultScope.ProviderId == controller.Settings.Scope.ProviderId);
        providers.SelectedIndexChanged += async (_, _) => {
            if (!rendering && providers.SelectedItem is ITransportProvider selected)
            {
                conversation.Clear();
                await controller.BrowseAsync(controller.Settings.PickerStartScope(selected.DefaultScope));
            }
        };
        agents.SelectedIndexChanged += async (_, _) => {
            if (!rendering && agents.SelectedItem is ProviderAgent agent)
            {
                conversation.Clear();
                await controller.BrowseAsync(controller.PickerScope with { AgentId = agent.Id });
            }
        };
        layout.Controls.Add(status, 0, 2);
        var auth = new FlowLayoutPanel { Dock = DockStyle.Fill }; auth.Controls.Add(signIn); auth.Controls.Add(signOut); auth.Controls.Add(refresh); auth.Controls.Add(browseCli); layout.Controls.Add(auth, 0, 3);
        browseCli.Click += async (_, _) => await MainSettingsForm.BrowseCodexAsync(this, controller, true);
        layout.Controls.Add(chats, 0, 4); layout.Controls.Add(conversation, 0, 5);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill }; actions.Controls.AddRange([save, create, createInFolder]); layout.Controls.Add(actions, 0, 6);
        var done = new Button { Text = "Cancel", AutoSize = true }; done.Click += (_, _) => Close(); layout.Controls.Add(done, 0, 7); Controls.Add(layout);
        conversation.Text = controller.CodexSelected ? "" : controller.Settings.ConversationId ?? "";
        chats.SelectedIndexChanged += (_, _) => { if (!rendering && chats.SelectedItem is ChatChoice chat) conversation.Text = chat.Id; };
        conversation.TextChanged += (_, _) => { if (!rendering) Render(); };
        signIn.Click += async (_, _) => await controller.SignInToPickerAsync();
        signOut.Click += async (_, _) => await SignOutAsync();
        refresh.Click += async (_, _) => await controller.OpenChatPickerAsync();
        save.Click += async (_, _) => {
            var choice = choiceEdited || chats.SelectedItem is ChatChoice { Model: not null } ? draftChoice : null;
            string? effort = controller.PickerUsesHermes && effortEdited && rowReasoning?.Available == true && chatEffort.SelectedItem is string level
                ? HermesEfforts.Value(level) ?? "reset" : null;
            if (controller.PickerClaw is { CanEdit: true } && chats.SelectedItem is ChatChoice row && clawDraftEffort != null &&
                row.OpenClawReasoning?.Allows(clawDraftEffort) == true) effort = clawDraftEffort;
            var selecting = controller.SelectAsync(conversation.Text, choice, effort);
            if (!controller.ChatPickerOpen) Close();
            await selecting;
        };
        create.Click += async (_, _) => await CreateChatAsync(null);
        createInFolder.Click += async (_, _) => {
            var folder = (chooseFolder ?? ChooseCodexFolder)(this);
            if (folder != null) await CreateChatAsync(folder);
        };
        controller.Changed += Render;
        Shown += async (_, _) => await controller.OpenChatPickerAsync();
        FormClosing += async (_, e) => {
            if (closing) { e.Cancel = true; return; }
            if (!controller.ChatPickerOpen) return;
            var cleanup = controller.CloseChatPickerAsync();
            if (cleanup.IsCompletedSuccessfully) return;
            // Only a pending picker operation needs to delay the native close.
            e.Cancel = true;
            closing = true;
            await cleanup;
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(() => { closing = false; Close(); });
        };
        Disposed += (_, _) => { readingEffort?.Cancel(); controller.Changed -= Render; };
        Render();
    }

    async Task SignOutAsync()
    {
        if (signingOut || !controller.CanSignOutHermes) return;
        signingOut = true;
        Enabled = false;
        var scope = controller.PickerScope;
        string? error = null;
        try { await controller.SignOutHermesAsync(); }
        catch (Exception ex) { error = "Could not sign out of Hermes. " + ex.Message; }
        try
        {
            if (!IsDisposed && Visible) await controller.BrowseAsync(scope);
        }
        finally
        {
            signingOut = false;
            if (!IsDisposed) { Enabled = true; Render(); if (error != null) status.Text = error; }
        }
    }

    async Task LoadRowReasoningAsync(HermesChannel channel, string id, CancellationTokenSource reading)
    {
        try
        {
            var value = await channel.InspectReasoningAsync(id, reading.Token);
            if (!reading.IsCancellationRequested && readingEffort == reading) rowReasoning = value;
        }
        catch (Exception) when (reading.IsCancellationRequested) { }
        catch (Exception) { if (readingEffort == reading) rowReasoning = new(false, null, null); }
        finally
        {
            if (readingEffort == reading)
            {
                readingEffort = null;
                if (!IsDisposed) Render();
            }
            reading.Dispose();
        }
    }

    void ShowHermesReasoning(string? id, bool loadedEndpoint)
    {
        var channel = loadedEndpoint && controller.PickerReady ? controller.HermesPicker : null;
        if (channel != effortChannel || id != effortChat)
        {
            var previous = readingEffort;
            readingEffort = null;
            previous?.Cancel();
            effortChannel = channel;
            effortChat = id;
            rowReasoning = null;
            effortEdited = false;
            chatEffort.SelectedIndex = -1;
            if (channel != null && id != null)
            {
                readingEffort = new CancellationTokenSource(TimeSpan.FromSeconds(ReasoningLookupSeconds));
                _ = LoadRowReasoningAsync(channel, id, readingEffort);
            }
        }
        chatEffortLabel.Visible = chatEffort.Visible = channel != null;
        if (channel == null) return;

        bool forSelected = rowReasoning?.Available == true;
        bool forNew = channel.CanChooseEffort;
        bool canChoose = readingEffort == null && (forSelected || forNew);
        chatEffort.Enabled = canChoose;
        chatEffortLabel.Text = readingEffort != null ? "Reading reasoning…"
            : !canChoose && channel.ProfileReasoningUnknown ? "Reasoning support unknown"
            : !canChoose ? "Reasoning unavailable"
            : id != null && !forSelected ? "Reasoning (new chat only)"
            : !forNew ? "Reasoning (selected chat only)" : "Reasoning";
        if (canChoose && !effortEdited)
            chatEffort.SelectedItem = forSelected && rowReasoning?.Level is { Length: > 0 } level ? level : HermesEfforts.Default;
    }

    const int ReasoningLookupSeconds = 8;
    internal static string? ChooseCodexFolder(IWin32Window owner)
    {
        using var dialog = new FolderBrowserDialog { Description = "Working folder for the new Codex chat", UseDescriptionForTitle = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }
    async Task CreateChatAsync(string? folder)
    {
        var effort = controller.NewHermesEffortAvailable ? HermesEfforts.Value(chatEffort.SelectedItem as string) : null;
        if (controller.PickerClaw != null) effort = clawDraftEffort;
        var selecting = controller.NewChatAsync(folder, draftChoice, effort);
        if (!controller.ChatPickerOpen) Close();
        await selecting;
    }
    void Render()
    {
        if (IsDisposed) return;
        rendering = true; status.Text = controller.PickerMessage;
        if (controller.PickerUsesCodex && controller.CliNeedsPath) status.Text = controller.CliStatus;
        else if (controller.PickerUsesCodex && controller.CliStatus.Length != 0)
            status.Text = controller.CliStatus + Environment.NewLine + status.Text;
        browseCli.Visible = controller.PickerUsesCodex && controller.CliNeedsPath;
        signIn.Visible = !controller.PickerUsesCodex;
        bool isHermes = controller.PickerUsesHermes;
        var claw = controller.PickerClaw;
        bool gateway = isHermes || claw != null;
        endpoint.AccessibleName = isHermes ? "Hermes Webapp URL" : "OpenClaw Gateway WebSocket URL";
        endpoint.Visible = loadEndpoint.Visible = gateway;
        if (gateway && renderedEndpointScope != controller.PickerScope)
        {
            endpoint.Text = controller.PickerScope.AccountOrEndpoint;
            if (controller.PickerScope != controller.Settings.Scope) conversation.Clear();
        }
        renderedEndpointScope = gateway ? controller.PickerScope : null;
        bool loadedEndpoint = !gateway || (isHermes ? HermesAccess.Endpoint(endpoint.Text) : OpenClawAccess.Endpoint(endpoint.Text))?.AbsoluteUri == controller.PickerScope.AccountOrEndpoint;
        loadEndpoint.Enabled = endpoint.Enabled = !controller.PickerBusy;
        signOut.Visible = isHermes && controller.HermesPicker is { Authenticated: true };
        signOut.Enabled = loadedEndpoint && controller.CanSignOutHermes;
        conversation.ReadOnly = gateway;
        conversation.PlaceholderText = claw != null ? "Select an OpenClaw conversation" : isHermes ? "Select a Hermes conversation" : controller.PickerUsesCodex ? "Select a Codex conversation" : "Conversation URL or ID";
        var id = controller.ParsePickerInput(conversation.Text);
        ShowHermesReasoning(isHermes ? id : null, loadedEndpoint);
        if (gateway && loadedEndpoint && controller.PickerReady && controller.PickerScope == controller.Settings.Scope &&
            (claw == null || controller.PickerChats.Any(c => c.Id == id && c.BackingSessionId == controller.Settings.OpenClawSessionId)) &&
            id != null && id == controller.Settings.ConversationId && controller.VerifiedAgentName is { } verified)
            status.Text = "Agent: " + verified;
        var channel = controller.PickerModelChannel;
        if (displayedChannel != channel || displayedClaw != claw || displayedChat != id)
        {
            displayedChannel = channel;
            displayedClaw = claw;
            displayedChat = id;
            draftChoice = controller.PickerChoice(id);
            choiceEdited = false;
            clawDraftEffort = null;
        }
        modelFields.ShowChoice(channel, draftChoice, controller.PickerReady);
        var row = controller.PickerChats.FirstOrDefault(chat => chat.Id == id);
        var rowEffort = claw is { CanEdit: true } ? row?.OpenClawReasoning : null;
        var agentEffort = claw is { CanCreate: true } ? claw.AgentReasoning : null;
        var rowSupportsEffort = rowEffort is { Levels.Length: > 0 };
        var reasoning = rowSupportsEffort ? rowEffort : agentEffort;
        var caption = reasoning is not { Levels.Length: > 0 } ? "Reasoning unavailable"
            : id != null && !rowSupportsEffort ? "Reasoning (new chat only)"
            : rowSupportsEffort && agentEffort is not { Levels.Length: > 0 } ? "Reasoning (selected chat only)" : "Reasoning";
        clawReasoning.ShowReasoning(reasoning, clawDraftEffort, loadedEndpoint && controller.PickerReady, caption);
        if (!ReferenceEquals(listed, controller.PickerChats)) { listed = controller.PickerChats; chats.BeginUpdate(); chats.Items.Clear(); chats.Items.AddRange(listed.ToArray()); chats.EndUpdate(); }
        chats.SelectedItem = controller.PickerChats.FirstOrDefault(chat => chat.Id == id);
        if (!ReferenceEquals(listedAgents, controller.PickerAgents))
        {
            listedAgents = controller.PickerAgents;
            agents.Items.Clear(); agents.Items.AddRange(listedAgents.ToArray());
        }
        agents.SelectedItem = controller.PickerAgents.FirstOrDefault(agent => agent.Id == controller.PickerScope.AgentId);
        agentRow.Visible = agents.Items.Count != 0;
        var layout = (TableLayoutPanel)agentRow.Parent!;
        layout.RowStyles[1].SizeType = agents.Items.Count != 0 ? SizeType.AutoSize : SizeType.Absolute;
        layout.RowStyles[1].Height = 0;
        providers.Enabled = agents.Enabled = refresh.Enabled = !controller.PickerBusy;
        signIn.Enabled = controller.PickerSignInRequired && loadedEndpoint;
        agents.Enabled &= loadedEndpoint;
        refresh.Enabled &= loadedEndpoint;
        save.Enabled = loadedEndpoint && controller.CanSelectChat && id != null;
        var canCreateWithChoice = draftChoice == null || channel?.FindModel(draftChoice.Model) is { } available &&
            (draftChoice.Effort == null || available.Efforts.Contains(draftChoice.Effort));
        if (claw != null) canCreateWithChoice = claw.CanCreate && (clawDraftEffort is null or OpenClawReasoning.Reset ||
            agentEffort?.Allows(clawDraftEffort) == true);
        create.Enabled = loadedEndpoint && controller.CanSelectChat && canCreateWithChoice &&
            (!controller.NewHermesEffortAvailable || readingEffort == null);
        createInFolder.Visible = controller.PickerUsesCodex;
        createInFolder.Enabled = create.Enabled;
        chats.Enabled = conversation.Enabled = loadedEndpoint && controller.PickerReady;
        rendering = false;
    }
}
