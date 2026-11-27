// The idle shell shows only the saved active chat. Browsing chats has an explicit,
// temporary browser lifetime in ChatPickerForm, separate from a game attachment.
internal class MainSettingsForm : Form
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
    int displayedTimeout;
    readonly CheckBox experimentalText = new() { Text = "Experimental Text Render", AutoSize = true };
    public event Action? TrayRequested;
    public MainSettingsForm(SetupController controller)
    {
        this.controller = controller;
        var activeChatHeadingMargin = new Padding(3, 18, 3, 8);
        var timeoutRowMargin = new Padding(3, 12, 3, 0);
        var timeoutLabelMargin = new Padding(3, 5, 8, 3);
        Text = "GameFox — Welcome and settings"; Size = SettingsLayout.WindowSize; MinimumSize = SettingsLayout.MinimumWindowSize; StartPosition = FormStartPosition.CenterScreen;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = SettingsLayout.PagePadding, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        panel.Controls.Add(new Label { Text = "GameFox", Font = new(Font.FontFamily, SettingsLayout.WindowTitleFontSizePoints, FontStyle.Bold), AutoSize = true });
        panel.Controls.Add(new Label { Text = "Active conversation", AutoSize = true, Margin = activeChatHeadingMargin });
        panel.Controls.Add(providerName); panel.Controls.Add(active); panel.Controls.Add(choose); panel.Controls.Add(status);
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
        applyTimeout.Click += async (_, _) => {
            try { await controller.SetHandshakeTimeoutSeconds((int)handshakeTimeout.Value); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Render(); status.Text = "Could not save handshake timeout. " + ex.Message; }
        };
        overlay.CheckedChanged += (_, _) => { if (!rendering) controller.SetOverlay(overlay.Checked); };
        experimentalText.CheckedChanged += (_, _) => {
            if (rendering) return;
            try { controller.SetExperimentalTextRender(experimentalText.Checked); Render(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Render(); status.Text = "Could not save text-render preference. " + ex.Message; }
        };
        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Disposed += (_, _) => { controller.Changed -= Render; if (controller.Conversation != null) controller.Conversation.Changed -= Render; };
        Render();
    }
    void Render()
    {
        if (IsDisposed) return;
        rendering = true;
        providerName.Text = controller.ProviderName + (controller.Settings.Scope.AgentId is { } agent ? " · " + agent : "");
        active.Text = controller.Settings.NewChatPending ? "New chat — created on connection" : controller.Settings.ConversationId == null ? "No chat selected" : controller.Settings.ConversationTitle ?? controller.Settings.ConversationId;
        status.Text = controller.SettingsStatus;
        connect.Enabled = controller.CanConnect;
        choose.Enabled = controller.CanOpenChatPicker;
        disconnect.Enabled = controller.CanDisconnect;
        signIn.Visible = controller.CanSignIn; signIn.Enabled = controller.CanSignIn;
        cancel.Visible = cancel.Enabled = controller.CanCancelMessageOperation;
        discard.Visible = controller.CanDiscardIdleImage; discard.Enabled = controller.CanDiscardIdleImage;
        openRecovery.Text = "Open " + controller.ProviderName;
        openRecovery.Visible = controller.CanOpenRecoveryBrowser; openRecovery.Enabled = controller.CanOpenRecoveryBrowser;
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
}

internal class ChatPickerForm : Form
{
    static readonly Padding PickerPadding = new(20);
    static readonly Size PickerSize = new(720, 540);
    static readonly Size MinimumPickerSize = new(620, 460);
    static readonly int[] RowHeights = [42, 42, 44, 40, SettingsLayout.FillRemainingHeight, 34, 42, 42];

    readonly SetupController controller;
    readonly Label status = new() { Dock = DockStyle.Fill, AccessibleName = "Connection status" };
    readonly ListBox chats = new() { Dock = DockStyle.Fill, DisplayMember = nameof(ChatChoice.Title), IntegralHeight = false };
    readonly TextBox conversation = new() { Dock = DockStyle.Fill, PlaceholderText = "Conversation URL or ID", AccessibleName = "Conversation URL or ID" };
    readonly Button signIn = new() { Text = "Sign in", AutoSize = true };
    readonly Button refresh = new() { Text = "Refresh", AutoSize = true };
    readonly Button save = new() { Text = "Save selected chat", AutoSize = true };
    readonly Button create = new() { Text = "Use new chat", AutoSize = true };
    readonly ComboBox providers = new() { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ITransportProvider.DisplayName), AccessibleName = "Provider" };
    readonly ComboBox agents = new() { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProviderAgent.Title), AccessibleName = "Agent or profile" };
    readonly FlowLayoutPanel agentRow = new() { Dock = DockStyle.Fill };
    IReadOnlyList<ProviderAgent>? listedAgents;
    IReadOnlyList<ChatChoice>? listed;
    bool rendering, closing;
    public ChatPickerForm(SetupController controller)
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
        layout.Controls.Add(providerRow, 0, 0);
        agentRow.Controls.Add(new Label { Text = "Agent or profile", AutoSize = true }); agentRow.Controls.Add(agents);
        layout.Controls.Add(agentRow, 0, 1);
        providers.Items.AddRange(controller.Providers.ToArray());
        providers.SelectedItem = controller.Providers.FirstOrDefault(p => p.DefaultScope.ProviderId == controller.Settings.Scope.ProviderId);
        providers.SelectedIndexChanged += async (_, _) => {
            if (!rendering && providers.SelectedItem is ITransportProvider selected)
            {
                conversation.Clear();
                await controller.BrowseAsync(selected.DefaultScope);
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
        var auth = new FlowLayoutPanel { Dock = DockStyle.Fill }; auth.Controls.Add(signIn); auth.Controls.Add(refresh); layout.Controls.Add(auth, 0, 3);
        layout.Controls.Add(chats, 0, 4); layout.Controls.Add(conversation, 0, 5);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill }; actions.Controls.Add(save); actions.Controls.Add(create); layout.Controls.Add(actions, 0, 6);
        var done = new Button { Text = "Cancel", AutoSize = true }; done.Click += (_, _) => Close(); layout.Controls.Add(done, 0, 7); Controls.Add(layout);
        conversation.Text = controller.Settings.ConversationId ?? "";
        chats.SelectedIndexChanged += (_, _) => { if (!rendering && chats.SelectedItem is ChatChoice chat) conversation.Text = chat.Id; };
        conversation.TextChanged += (_, _) => { if (!rendering) Render(); };
        signIn.Click += (_, _) => controller.SignInToPicker();
        refresh.Click += async (_, _) => await controller.OpenChatPickerAsync();
        save.Click += async (_, _) => { var selecting = controller.SelectAsync(conversation.Text); if (!controller.ChatPickerOpen) Close(); await selecting; };
        create.Click += async (_, _) => { var selecting = controller.NewChatAsync(); if (!controller.ChatPickerOpen) Close(); await selecting; };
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
        Disposed += (_, _) => controller.Changed -= Render;
        Render();
    }
    void Render()
    {
        if (IsDisposed) return;
        rendering = true; status.Text = controller.PickerMessage;
        var id = controller.ParsePickerInput(conversation.Text);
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
        layout.RowStyles[1].Height = agents.Items.Count != 0 ? RowHeights[1] : 0;
        providers.Enabled = agents.Enabled = refresh.Enabled = !controller.PickerBusy;
        signIn.Enabled = controller.PickerSignInRequired;
        save.Enabled = controller.CanSelectChat && id != null; create.Enabled = controller.CanSelectChat;
        chats.Enabled = conversation.Enabled = controller.PickerReady;
        rendering = false;
    }
}
