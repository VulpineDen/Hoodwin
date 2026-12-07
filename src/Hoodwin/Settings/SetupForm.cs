using System.Collections.ObjectModel;

// Legacy setup UI retained for the external compatibility fixtures and probes.
internal class SetupForm : HoodwinForm
{
    const int TitleTruncationThreshold = 60;
    const int ShortTitlePrefixLength = 57;
    static readonly int[] RowHeights = [44, 42, 72, 42, 32, SettingsLayout.FillRemainingHeight, 36, 40, 48];

    readonly SetupController controller;
    readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly ListBox chats = new() { Dock = DockStyle.Fill, DisplayMember = nameof(ChatChoice.Title), IntegralHeight = false };
    readonly TextBox conversation = new() { Dock = DockStyle.Fill, PlaceholderText = "https://chatgpt.com/c/… or conversation ID", AccessibleName = "Conversation URL or ID" };
    readonly CheckBox overlay = new() { Text = "Enable overlay and hotkeys", AutoSize = true };
    readonly Button signIn, refresh, select, create, cancel, tray;
    bool updating;
    ReadOnlyCollection<ChatChoice>? listedChats;
    readonly Dictionary<string, string> knownTitles = [];
    string? appliedSelectionKey;
    public event Action? TrayRequested;

    public SetupForm(SetupController controller)
    {
        this.controller = controller;
        Text = "Hoodwin — Welcome and settings";
        Size = SettingsLayout.WindowSize; MinimumSize = SettingsLayout.MinimumWindowSize;
        StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = SettingsLayout.PagePadding, ColumnCount = 1, RowCount = RowHeights.Length };
        foreach (var height in RowHeights)
            layout.RowStyles.Add(height == SettingsLayout.FillRemainingHeight
                ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "Welcome to Hoodwin", Font = new Font(Font.FontFamily, SettingsLayout.WindowTitleFontSizePoints, FontStyle.Bold), Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(new Label { Text = "Connect your ChatGPT account and choose one conversation. Your sign-in stays in Hoodwin's browser profile.", Dock = DockStyle.Fill }, 0, 1);
        layout.Controls.Add(status, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill };
        signIn = Add(actions, "Sign in", (_, _) => controller.SignIn());
        refresh = Add(actions, "Connect", async (_, _) => await controller.ReconnectAsync());
        cancel = Add(actions, "Cancel check", (_, _) => controller.Cancel());
        layout.Controls.Add(actions, 0, 3);
        layout.Controls.Add(new Label { Text = "Recent chats loaded by ChatGPT (paste a URL below if yours is not listed):", Dock = DockStyle.Fill }, 0, 4);
        layout.Controls.Add(chats, 0, 5);
        layout.Controls.Add(conversation, 0, 6);
        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill };
        select = Add(choices, "Use this chat", async (_, _) => await controller.SelectAsync(conversation.Text));
        create = Add(choices, "Start new chat", async (_, _) => await controller.NewChatAsync());
        layout.Controls.Add(choices, 0, 7);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
        footer.Controls.Add(overlay);
        tray = Add(footer, "Continue in tray", (_, _) => TrayRequested?.Invoke());
        layout.Controls.Add(footer, 0, 8);
        if (controller.HasServiceExchanges) {
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var connectionTab = new TabPage("Connection"); connectionTab.Controls.Add(layout);
            var gameTab = new TabPage("Overlay"); gameTab.Controls.Add(new GameSessionPanel(controller));
            var debugTab = new TabPage("Debug"); debugTab.Controls.Add(new DebugOptionsPanel(controller));
            var memoryTab = new TabPage("Memory"); memoryTab.Controls.Add(new HistoryOptionsPanel(controller));
            tabs.TabPages.Add(connectionTab); tabs.TabPages.Add(gameTab); tabs.TabPages.Add(memoryTab); tabs.TabPages.Add(debugTab); Controls.Add(tabs);
        } else Controls.Add(layout);
        chats.SelectedIndexChanged += (_, _) => { if (!updating && chats.SelectedItem is ChatChoice chat) conversation.Text = chat.Id; };
        conversation.TextChanged += (_, _) => { if (!updating) Render(); };
        overlay.CheckedChanged += (_, _) => { if (!updating) controller.SetOverlay(overlay.Checked); };
        controller.Changed += Render;
        FormClosed += (_, _) => controller.Changed -= Render;
        Render();
    }

    static Button Add(Control panel, string text, EventHandler action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += action; panel.Controls.Add(button); return button;
    }

    public void Render()
    {
        if (IsDisposed) return;
        updating = true;
        foreach (var chat in controller.Chats) knownTitles[chat.Id] = chat.Title;
        var selectionKey = controller.Settings.NewChatPending ? "new" : controller.Settings.ConversationId;
        if (controller.State != ConnectionState.Starting && selectionKey != appliedSelectionKey) {
            appliedSelectionKey = selectionKey;
            conversation.Text = controller.Settings.ConversationId ?? "";
        }
        status.Text = controller.Message;
        if (controller.CanContinue && controller.Settings.ConversationId is { } activeId) {
            var title = knownTitles.GetValueOrDefault(activeId, activeId);
            if (title.Length > TitleTruncationThreshold) title = title[..ShortTitlePrefixLength] + "…";
            status.Text = "Selected chat: " + title + (controller.State == ConnectionState.Ready
                ? "\r\nReady. Completed model exchange verified.\r\nService messages remain hidden in Hoodwin."
                : "\r\nSaved. You can continue in tray.\r\nModel exchange has not been verified yet.");
        }
        // The input is durable selection intent even while navigation empties the sidebar.
        var selectedId = HoodwinSettings.ParseConversation(conversation.Text);
        if (!ReferenceEquals(listedChats, controller.Chats)) {
            chats.BeginUpdate();
            listedChats = controller.Chats; chats.Items.Clear(); chats.Items.AddRange(listedChats.ToArray());
            chats.EndUpdate();
        }
        chats.SelectedItem = controller.Chats.FirstOrDefault(chat => chat.Id == selectedId);
        overlay.Checked = controller.Settings.OverlayEnabled;
        overlay.Enabled = true;
        signIn.Enabled = controller.CanSignIn;
        refresh.Enabled = controller.CanReconnect;
        cancel.Enabled = controller.Busy;
        var alreadySelected = controller.CanContinue && selectedId != null && selectedId == controller.Settings.ConversationId;
        select.Text = alreadySelected ? "Selected" : "Use this chat";
        select.Enabled = controller.CanSelectChat && !alreadySelected;
        create.Enabled = controller.CanSelectChat;
        chats.Enabled = conversation.Enabled = !controller.Busy;
        tray.Enabled = controller.CanContinue && !controller.Busy;
        updating = false;
    }
}
