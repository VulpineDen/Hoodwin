internal sealed class HistoryOptionsPanel : UserControl
{
    const int MemoryStepMiB = 10;
    const int MemoryInputWidth = 130;
    const int UnmeasuredArchiveRevision = -1;
    static readonly Size NoticeMaximumSize = new(490, 0);

    readonly SetupController controller;
    readonly NumericUpDown textMemory = new() { Minimum = HistoryLimits.MinTextMiB, Maximum = HistoryLimits.MaxTextMiB, Value = HistoryLimits.DefaultTextMiB, Increment = MemoryStepMiB, Width = MemoryInputWidth };
    readonly NumericUpDown imageMemory = new() { Minimum = HistoryLimits.MinImageMiB, Maximum = HistoryLimits.MaxImageMiB, Value = HistoryLimits.DefaultImageMiB, Increment = MemoryStepMiB, Width = MemoryInputWidth };
    readonly NumericUpDown depth = TurnCount("History depth", HistoryLimits.DefaultDepth);
    readonly NumericUpDown preload = TurnCount("Initial chat load", HistoryLimits.DefaultPreload);
    static NumericUpDown TurnCount(string name, int value) => new() { AccessibleName = name, Minimum = HistoryLimits.MinHistoryTurns, Maximum = HistoryLimits.MaxHistoryTurns, Value = value, Width = MemoryInputWidth };
    readonly Label feedback = new() { AutoSize = true, MaximumSize = NoticeMaximumSize };
    readonly CheckBox saveHistory = new() { Text = "Save and restore chat history on this computer", AutoSize = true };
    readonly Label archiveSize = new() { Text = "Saved history: calculating…", AutoSize = true, MaximumSize = NoticeMaximumSize };
    readonly Label archiveNotice = new() { AutoSize = true, MaximumSize = NoticeMaximumSize };
    readonly Button clearHistory = new() { Text = "Clear history", AutoSize = true };
    readonly Button retrySave = new() { Text = "Retry saving history", AutoSize = true };
    int archiveRevision = UnmeasuredArchiveRevision;
    bool measuring;
    bool loaded;
    public HistoryOptionsPanel(SetupController controller)
    {
        const float SavedHistoryHeadingFontSizePoints = 14;
        var introductionMargin = new Padding(3, 16, 3, 16);
        var imageCacheLabelMargin = new Padding(3, 16, 3, 3);
        var budgetHelpMargin = new Padding(3, 16, 3, 12);
        var temporaryHistoryNoticeMargin = new Padding(3, 0, 3, 16);
        var archiveHeadingMargin = new Padding(3, 20, 3, 8);
        var archiveDescriptionMargin = new Padding(3, 8, 3, 12);
        this.controller = controller; Dock = DockStyle.Fill;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = SettingsLayout.PagePadding };
        panel.Controls.Add(new Label { Text = "Chat memory", AutoSize = true, Font = new Font(Font.FontFamily, SettingsLayout.PageHeadingFontSizePoints, FontStyle.Bold) });
        panel.Controls.Add(new Label { Text = "Text appears first. Images load separately as you scroll.", AutoSize = true, Margin = introductionMargin });
        panel.Controls.Add(new Label { Text = $"Text history (MiB) · {HistoryLimits.MinTextMiB}–{HistoryLimits.MaxTextMiB} · default {HistoryLimits.DefaultTextMiB}", AutoSize = true }); panel.Controls.Add(textMemory);
        panel.Controls.Add(new Label { Text = $"Image cache (MiB) · {HistoryLimits.MinImageMiB}–{HistoryLimits.MaxImageMiB} · default {HistoryLimits.DefaultImageMiB}", AutoSize = true, Margin = imageCacheLabelMargin }); panel.Controls.Add(imageMemory);
        panel.Controls.Add(new Label { Text = "Lower limits use less memory and may load older content from disk more often. These budgets do not limit the browser or total application memory.", AutoSize = true, MaximumSize = NoticeMaximumSize, Margin = budgetHelpMargin });
        panel.Controls.Add(new Label { Text = "Local history may use temporary disk files even with saved history off. Temporary files are released on exit.", AutoSize = true, MaximumSize = NoticeMaximumSize, Margin = temporaryHistoryNoticeMargin });
        panel.Controls.Add(new Label { Text = "History depth (completed turns)", AutoSize = true }); panel.Controls.Add(depth);
        panel.Controls.Add(new Label { Text = "Initial chat load (turns)", AutoSize = true }); panel.Controls.Add(preload);
        panel.Controls.Add(new Label { Text = "Reducing depth deletes older turns and their images immediately. Initial load controls how many turns open with chat. Scroll up for older turns.", AutoSize = true, MaximumSize = NoticeMaximumSize });
        var apply = new Button { Text = "Apply", AutoSize = true };
        apply.Click += async (_, _) => {
            apply.Enabled = false;
            try { await controller.SetHistoryMemoryAsync((int)textMemory.Value, (int)imageMemory.Value, (int)depth.Value, (int)preload.Value); feedback.Text = "Saved. Limits apply to the current session and future launches."; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { feedback.Text = "Could not save memory limits. " + ex.Message; }
            finally { apply.Enabled = true; }
        };
        panel.Controls.Add(apply); panel.Controls.Add(feedback);
        panel.Controls.Add(new Label { Text = "Saved history", AutoSize = true, Font = new Font(Font.FontFamily, SavedHistoryHeadingFontSizePoints, FontStyle.Bold), Margin = archiveHeadingMargin });
        panel.Controls.Add(saveHistory);
        panel.Controls.Add(new Label { Text = "Completed GameFox exchanges from all games and chats share one local feed. Saving keeps new exchanges and their images across restarts. When saving is off, new exchanges last only until Exit. Saved files are readable locally without encryption.", AutoSize = true, MaximumSize = NoticeMaximumSize, Margin = archiveDescriptionMargin });
        panel.Controls.Add(archiveSize);
        var actions = new FlowLayoutPanel { AutoSize = true, MaximumSize = NoticeMaximumSize };
        var open = new Button { Text = "Open history folder", AutoSize = true };
        var refresh = new Button { Text = "Refresh size", AutoSize = true };
        actions.Controls.Add(clearHistory); actions.Controls.Add(open); actions.Controls.Add(refresh);
        panel.Controls.Add(actions); panel.Controls.Add(retrySave); panel.Controls.Add(archiveNotice);
        Controls.Add(panel);
        saveHistory.CheckedChanged += async (_, _) => {
            if (!loaded || saveHistory.Checked == controller.Settings.SaveHistoryEnabled) return;
            try { await controller.SetSaveHistoryAsync(saveHistory.Checked); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { feedback.Text = ex.Message; saveHistory.Checked = controller.Settings.SaveHistoryEnabled; }
        };
        clearHistory.Click += async (_, _) => {
            if (MessageBox.Show(this, "Delete all saved GameFox histories and images? Completed messages will also be removed from the current chat, memory and temporary caches. Deleted history will not be restored. Drafts and ChatGPT history are unchanged.",
                "Clear saved history", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await ArchiveAction(async () => { if (controller.Conversation != null) await controller.Conversation.ClearSavedHistoryAsync(); });
        };
        retrySave.Click += async (_, _) => await ArchiveAction(async () => { if (controller.Conversation != null) await controller.Conversation.ConfigureHistoryAsync(controller.Settings.HistoryDepth, controller.Settings.HistoryPreload); });
        open.Click += (_, _) => {
            try { controller.Conversation?.Archive.OpenFolder(); }
            catch (Exception ex) { archiveNotice.Text = "Could not open the history folder. " + ex.Message; }
        };
        refresh.Click += async (_, _) => await MeasureAsync();
        VisibleChanged += async (_, _) => { if (Visible) await MeasureAsync(); };
        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += RenderArchive;
        Disposed += (_, _) => { controller.Changed -= Render; if (controller.Conversation != null) controller.Conversation.Changed -= RenderArchive; }; Render();
    }
    async Task ArchiveAction(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { archiveNotice.Text = ex.Message; }
        await MeasureAsync();
    }
    async Task MeasureAsync()
    {
        if (measuring || IsDisposed || controller.Conversation == null) return;
        measuring = true;
        try {
            var size = await controller.Conversation.SavedHistorySizeAsync();
            if (!IsDisposed) archiveSize.Text = $"Saved history: {size / (double)HistoryLimits.BytesPerMiB:N2} MiB ({size:N0} bytes)";
        } catch (Exception ex) { if (!IsDisposed) archiveSize.Text = "Saved history size unavailable: " + ex.Message; }
        finally { measuring = false; }
    }
    void RenderArchive()
    {
        if (IsDisposed) return;
        var conversation = controller.Conversation;
        saveHistory.Enabled = conversation != null && !conversation.HistoryBusy;
        clearHistory.Enabled = conversation != null && !conversation.HistoryBusy;
        retrySave.Enabled = conversation != null && !conversation.HistoryBusy;
        archiveNotice.Text = conversation?.ArchiveNotice ?? "";
        retrySave.Visible = conversation?.ArchiveNotice != null;
        if (Visible && conversation != null && archiveRevision != conversation.ArchiveRevision && !conversation.HistoryBusy) {
            archiveRevision = conversation.ArchiveRevision; _ = MeasureAsync();
        }
    }
    void Render()
    {
        if (IsDisposed || controller.State == ConnectionState.Starting) return;
        if (!loaded) {
            textMemory.Value = controller.Settings.HistoryTextMemoryMiB; imageMemory.Value = controller.Settings.HistoryImageMemoryMiB;
            depth.Value = controller.Settings.HistoryDepth; preload.Value = controller.Settings.HistoryPreload;
            saveHistory.Checked = controller.Settings.SaveHistoryEnabled; loaded = true;
        }
        RenderArchive();
    }
}
