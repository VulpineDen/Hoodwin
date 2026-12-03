using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using GameFox.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;
using C = System.Windows.Controls;
using Cursor = System.Windows.Forms.Cursor;

internal static partial class LauncherChecks
{
    internal static PreferencesView PreferencesContent(PreferencesForm form) =>
        (PreferencesView)form.Controls.OfType<ElementHost>().Single().Child;

    static (PreferencesForm Form, PreferencesView View) OpenPreferences(StartupRun run)
    {
        var item = run.View.Gear.ContextMenu.Items.OfType<C.MenuItem>().Single(i => Equals(i.Header, "Preferences"));
        item.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        var form = run.Window.OwnedForms.OfType<PreferencesForm>().Single();
        var view = PreferencesContent(form);
        view.UpdateLayout();
        return (form, view);
    }

    internal static async Task CheckPreferencesAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "profile")).FullName;
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = Saved, ConversationTitle = "Saved fixture chat" });
        var login = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "Saved fixture chat"), new(Created, "Second fixture chat")] };
        var web = new LifecycleSelfTest.FakeBrowser();
        StartupRun Launch() => new(new ProviderCatalog(new ChatGptProvider(web, new LifecycleSelfTest.FakeBrowser(), () => login)), store, root);
        using (var run = Launch())
        {
            await run.Window.StartAsync();
            var prepared = run.View.Conversation.SelectedItem;
            Toggle(run.View.NewChat);
            Invoke(run.View.Gear);
            var menu = run.View.Gear.ContextMenu;
            await Until(() => menu.IsOpen);
            var item = menu.Items.OfType<C.MenuItem>().Single(i => Equals(i.Header, "Preferences"));
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
            await Until(() => run.Window.OwnedForms.OfType<PreferencesForm>().Any(f => f.Visible));
            var (form, view) = OpenPreferences(run);
            check("Gear opens one owned, modeless Preferences window", ReferenceEquals(OpenPreferences(run).Form, form) && !form.Modal);
            check("General opens first with the compact fox and the four ordered tabs", view.GeneralTab.IsSelected && view.Fox.Source != null &&
                view.Tabs.Items.Cast<C.TabItem>().Select(t => t.Header).SequenceEqual(new[] { "General", "Overlay", "Memory", "Debug" }));
            check("The default timeout and render/tray switches come from settings", view.TimeoutInput.Text == "15" &&
                view.Experimental.IsChecked == false && view.MinimizeReady.IsChecked == true && view.OverlayEnabled.IsChecked == true);

            await CheckTimeoutInputAsync(run, store, check);
            (form, view) = OpenPreferences(run);
            check("Closing only Preferences retains the staged new-chat choice", run.Window.Visible && run.View.NewChat.IsChecked == true &&
                !run.Controller.LauncherConnected && web.Requests.Count == 0);
            Toggle(run.View.NewChat);
            check("Returning from new-chat staging restores the previous prepared conversation", Equals(run.View.Conversation.SelectedItem, prepared));
            await CheckPreferenceTabsAsync(run, form, view, store, directory, check);
            form.Close();

            // Capture the actual deadline delivered to the transport and hold the exchange while editing.
            (form, view) = OpenPreferences(run);
            view.GeneralTab.IsSelected = true;
            view.TimeoutInput.Text = "30";
            Invoke(view.CloseButton);
            await Until(() => form.IsDisposed);
            web.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Invoke(run.View.Primary);
            await Until(() => web.ConnectionDeadlines.Count == 1 && run.Controller.BackgroundHandshake);
            var running = web.ConnectionDeadlines.Single();
            var until = running.DeadlineUnixMilliseconds;
            (form, view) = OpenPreferences(run);
            check("Connecting leaves the timeout editable", view.TimeoutInput.IsEnabled && view.TimeoutInput.Text == "30" && Equals(run.View.Primary.Content, "Cancel"));
            view.TimeoutInput.Focus();
            view.TimeoutInput.Text = "1";
            form.Close();
            await Task.Delay(TimeSpan.FromMilliseconds(1150));
            check("Changing to one second cannot shorten a running 30-second handshake", store.Load().HandshakeTimeoutSeconds == 1 &&
                run.Controller.BackgroundHandshake && !running.Token.IsCancellationRequested && running.Duration == TimeSpan.FromSeconds(30) &&
                running.DeadlineUnixMilliseconds == until && web.ConnectionDeadlines.Count == 1);
            web.HandshakeGate.SetResult(true);
            await Until(() => Equals(run.View.Primary.Content, "Disconnect"));
            await run.Controller.AttachAsync(run.Processes.Process);
            var attachment = run.Controller.Games!.Current;
            (form, view) = OpenPreferences(run);
            view.TimeoutInput.Focus();
            view.TimeoutInput.Text = "12";
            form.Close();
            check("Saving while connected preserves the same synthetic game, chat and session", attachment != null &&
                ReferenceEquals(attachment, run.Controller.Games.Current) && run.Controller.GameReady && run.Controller.LauncherConnected &&
                Equals(run.View.Primary.Content, "Disconnect") && run.Controller.Settings.ConversationId == Saved &&
                store.Load().HandshakeTimeoutSeconds == 12 && web.ConnectionDeadlines.Count == 1);
            await run.DisconnectAsync();
            // Hiding the launcher at readiness can synchronously commit a Preferences editor.
            void EditAtReadiness() => run.Controller.SetHandshakeTimeoutSeconds(24);
            run.Controller.ReadyForAttachment += EditAtReadiness;
            Invoke(run.View.Primary);
            await Until(() => Equals(run.View.Primary.Content, "Disconnect"));
            run.Controller.ReadyForAttachment -= EditAtReadiness;
            check("The next handshake receives the saved 12-second deadline", web.ConnectionDeadlines.Count == 2 &&
                web.ConnectionDeadlines.Last().Duration == TimeSpan.FromSeconds(12));
            check("A save inside the readiness notification is reserved for a later handshake", store.Load().HandshakeTimeoutSeconds == 24);
            await run.Controller.PrepareExitAsync();
        }
        using var restarted = Launch();
        await restarted.Window.StartAsync();
        var restored = OpenPreferences(restarted).View;
        check("A fresh launcher and Preferences restore application, overlay, memory and debug values",
            restored.TimeoutInput.Text == "24" && restored.Experimental.IsChecked == true && restored.MinimizeReady.IsChecked == false &&
            restored.ChatKey.Text == "Ctrl+Shift+G" && restored.Depth.Text == "1" && restored.Timing.IsChecked == true);
        await restarted.Controller.PrepareExitAsync();
    }

    static async Task CheckTimeoutInputAsync(StartupRun run, SettingsStore store, Action<string, bool> check)
    {
        var (form, view) = OpenPreferences(run);
        void Edit(string text)
        {
            view.GeneralTab.IsSelected = true;
            view.UpdateLayout();
            if (!view.TimeoutInput.Focus()) throw new InvalidOperationException("Timeout editor could not acquire keyboard focus.");
            view.TimeoutInput.SelectAll();
            view.TimeoutInput.SelectedText = text;
        }
        int SavedSeconds() => store.Load().HandshakeTimeoutSeconds;
        void KeysToPreferences(string keys)
        {
            if (Native.GetForegroundWindow() != form.Handle) throw new InvalidOperationException("Preferences must own keyboard input.");
            SendKeys.SendWait(keys);
        }
        view.GeneralTab.Focus();
        KeysToPreferences("{RIGHT}");
        check("Right arrow selects Overlay from the focused General tab", view.OverlayTab.IsSelected && view.OverlayTab.IsKeyboardFocused);
        KeysToPreferences("{LEFT}");
        check("Left arrow returns keyboard focus to General", view.GeneralTab.IsSelected && view.GeneralTab.IsKeyboardFocused);
        Edit("1");
        run.Controller.SetPreparingComposerImage(true);
        run.Controller.SetPreparingComposerImage(false);
        check("Disconnected typing survives controller refresh without changing the saved value", view.TimeoutInput.Text == "1" &&
            SavedSeconds() == 15 && view.TimeoutInput.IsKeyboardFocused);
        KeysToPreferences("{TAB}");
        check("Forward Tab traversal saves the lower bound", !view.TimeoutInput.IsKeyboardFocused && SavedSeconds() == 1);
        Edit("300");
        KeysToPreferences("+{TAB}");
        check("Reverse Tab traversal saves the upper bound", !view.TimeoutInput.IsKeyboardFocused && SavedSeconds() == 300);
        Edit("37");
        await ClickPreferenceAsync(form, view.MinimizeReady);
        check("A pointer click saves the timeout and applies the clicked preference", SavedSeconds() == 37 &&
            view.MinimizeReady.IsChecked == false && !store.Load().MinimizeToTrayWhenReady);
        Edit("25");
        view.MemoryTab.IsSelected = true;
        check("Switching tabs saves the editor text", SavedSeconds() == 25);
        foreach (var invalid in new[] { "", "-", "abc", "0", "301" })
        {
            Edit(invalid);
            view.MinimizeReady.Focus();
            check($"Invalid or incomplete text '{invalid}' retains the saved timeout and explanatory feedback",
                SavedSeconds() == 25 && view.TimeoutInput.Text == invalid && view.TimeoutMessage.Text.Contains("25"));
        }
        Edit("incomplete");
        form.Close();
        (form, view) = OpenPreferences(run);
        check("Reopening after an invalid edit restores the last valid value", view.TimeoutInput.Text == "25");
        Edit("17");
        Directory.CreateDirectory(Path.Combine(store.DataDirectory, "settings.json.tmp"));
        try
        {
            view.MinimizeReady.Focus();
            check("A write error keeps the timeout draft, previous file and actionable feedback", SavedSeconds() == 25 &&
                view.TimeoutInput.Text == "17" && view.TimeoutMessage.Text.Contains("Could not save"));
        }
        finally { Directory.Delete(Path.Combine(store.DataDirectory, "settings.json.tmp")); }
        view.TimeoutInput.Focus();
        Invoke(view.CloseButton);
        await Until(() => form.IsDisposed);
        check("Footer Close directly after editing saves the draft on retry", SavedSeconds() == 17);
        (form, view) = OpenPreferences(run);
        Edit("18");
        SendMessageW(form.Handle, 0x112, 0xF060, CaptionClosePoint(form));
        check("Caption Close commits before disposing the focused editor", form.IsDisposed && SavedSeconds() == 18);
        (form, view) = OpenPreferences(run);
        Edit("");
        KeysToPreferences("19");
        KeysToPreferences("%{F4}");
        await Until(() => form.IsDisposed);
        check("Alt+F4 directly after editing saves and returns focus to the launcher", SavedSeconds() == 19 &&
            run.Window.Visible && Native.GetForegroundWindow() == run.Window.Handle);
    }

    [DllImport("user32.dll")] static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);

    static async Task ClickPreferenceAsync(Form form, FrameworkElement control)
    {
        var original = Cursor.Position;
        try
        {
            control.BringIntoView();
            control.UpdateLayout();
            var center = control.PointToScreen(new System.Windows.Point(control.ActualWidth / 2, control.ActualHeight / 2));
            var point = new System.Drawing.Point((int)center.X, (int)center.Y);
            Cursor.Position = point;
            await Task.Delay(60);
            if (Native.GetForegroundWindow() != form.Handle || GetAncestor(WindowFromPoint(point), 2) != form.Handle)
                throw new InvalidOperationException("The preferences fixture does not own the pointer target.");
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
            await Task.Delay(60);
        }
        finally { Cursor.Position = original; }
    }

    static async Task CheckPreferenceTabsAsync(StartupRun run, PreferencesForm form, PreferencesView view,
        SettingsStore store, string directory, Action<string, bool> check)
    {
        Toggle(view.Experimental);
        Toggle(view.OverlayEnabled);
        check("The overlay switch saves immediately and rendering stays available offline", !store.Load().OverlayEnabled && view.Experimental.IsEnabled);
        run.Controller.SetOverlay(true);
        check("An external overlay switch synchronizes the open Preferences window", view.OverlayEnabled.IsChecked == true);
        run.Controller.SetPreparingComposerImage(true);
        check("Experimental rendering persists and follows the shared busy rule", store.Load().ExperimentalTextRender && !view.Experimental.IsEnabled);
        run.Controller.SetPreparingComposerImage(false);
        check("Experimental renderer unlocks when composer preparation finishes", view.Experimental.IsEnabled);
        Capture(view, directory, "preferences-general");
        view.OverlayTab.IsSelected = true;
        view.ChatKey.Text = view.AttachKey.Text;
        view.Dim.Text = "65";
        Toggle(view.HidePrefix);
        view.MemoryTab.IsSelected = true;
        view.OverlayTab.IsSelected = true;
        Invoke(view.ApplyOverlay);
        await Until(() => view.OverlayResult.Text.Length > 0);
        check("Duplicate shortcuts show an error and retain all unapplied input across switches and tab changes",
            view.OverlayResult.Text.Contains("distinct") && view.ChatKey.Text == view.AttachKey.Text && view.Dim.Text == "65" &&
            store.Load().RegionDimmingPercent == 50 && !store.Load().HideGamePrefix);
        view.ChatKey.Text = "Ctrl+Shift+G";
        view.EscapeGame.IsChecked = true;
        view.Duration.Text = "27";
        Invoke(view.ApplyOverlay);
        await Until(() => store.Load().RegionDimmingPercent == 65);
        check("Overlay Apply saves all related changes and reports success", store.Load().ChatHotkey.ToString() == "Ctrl+Shift+G" &&
            store.Load() is { SendEscapeToGame: true, ResponseNotificationSeconds: 27 } && view.OverlayResult.Text.StartsWith("Saved."));
        Capture(view, directory, "preferences-overlay");

        view.MemoryTab.IsSelected = true;
        var user = run.Controller.Conversation!;
        foreach (var id in new[] { "older", "newer" })
            user.Buffer.Add(new(id, Saved, id + " synthetic turn") { Complete = true, Response = "fixture answer" });
        await user.SaveHistoryAsync();
        view.TextBudget.Text = "19";
        view.ImageBudget.Text = "100";
        view.Depth.Text = "1";
        view.Preload.Text = "1";
        Invoke(view.ApplyMemory);
        await Until(() => view.MemoryResult.Text.Length > 0);
        check("Invalid memory limits preserve budgets and leave synthetic turns intact",
            view.TextBudget.Text == "19" && view.ImageBudget.Text == "100" && user.History.Count == 2 && store.Load().HistoryDepth == 50);
        view.TextBudget.Text = "60";
        Invoke(view.ApplyMemory);
        await Until(() => view.MemoryResult.Text.StartsWith("Saved."));
        check("Memory Apply saves budgets, depth and preload and trims only the synthetic feed",
            store.Load() is { HistoryTextMemoryMiB: 60, HistoryImageMemoryMiB: 100, HistoryDepth: 1, HistoryPreload: 1 } &&
            (await user.Archive.RestoreAsync(5)).Single().Id == "newer");
        Toggle(view.SaveHistory);
        await Until(() => !store.Load().SaveHistoryEnabled && view.SaveHistory.IsEnabled);
        check("Disabling history saving retains the existing archive", await user.SavedHistorySizeAsync() > 0);
        Toggle(view.SaveHistory);
        await Until(() => store.Load().SaveHistoryEnabled && view.SaveHistory.IsEnabled);
        Invoke(view.RefreshSize);
        await Until(() => view.ArchiveSize.Text.Contains("bytes)") && !view.ArchiveSize.Text.Contains("(0 bytes)"));
        Invoke(view.ClearHistory);
        await Until(() => view.CancelClear.IsVisible);
        Invoke(view.CancelClear);
        await Until(() => !view.CancelClear.IsVisible);
        check("Cancelling Clear preserves the synthetic saved turn", (await user.Archive.RestoreAsync(5)).Count == 1);
        Invoke(view.ClearHistory);
        await Until(() => view.ConfirmClear.IsVisible);
        Invoke(view.ConfirmClear);
        await Until(() => view.ArchiveResult.Text.Contains("cleared") && view.ArchiveSize.Text.Contains("(0 bytes)"));
        check("Confirmed Clear refreshes the archive size and removes the retained entries", await user.SavedHistorySizeAsync() == 0 && user.History.Count == 0);
        Directory.CreateDirectory(Path.GetDirectoryName(user.Archive.Root)!);
        File.WriteAllText(user.Archive.Root, "Synthetic blocked archive folder");
        try
        {
            Invoke(view.OpenFolder);
            await Until(() => view.ArchiveResult.Text.Contains("Could not open"));
            user.Buffer.Add(new("retry", Saved, "synthetic retry") { Complete = true, Response = "fixture answer" });
            view.ImageBudget.Text = "120";
            Invoke(view.ApplyMemory);
            await Until(() => view.RetryHistory.IsVisible && view.ApplyMemory.IsEnabled);
            check("Archive failure exposes its notice, folder error and retry control", view.RetryHistory.IsVisible &&
                view.ArchiveNotice.Text.Contains("attention") && view.OpenFolder.IsEnabled && view.ImageBudget.Text == "120" &&
                user.Buffer.Images.Limit == 100 * HistoryLimits.BytesPerMiB);
        }
        finally { File.Delete(user.Archive.Root); }
        Invoke(view.RetryHistory);
        await Until(() => !view.RetryHistory.IsVisible && view.ArchiveResult.Text == "History saved." &&
            view.ArchiveSize.Text.Contains("bytes)") && !view.ArchiveSize.Text.Contains("(0 bytes)"));
        check("Retry writes the retained synthetic turn and completes the pending memory budget change",
            (await user.Archive.RestoreAsync(5)).Single().Id == "retry" && user.Buffer.Images.Limit == 120 * HistoryLimits.BytesPerMiB);
        Capture(view, directory, "preferences-memory");
        view.DebugTab.IsSelected = true;
        var blockedWrite = Path.Combine(store.DataDirectory, "settings.json.tmp");
        Directory.CreateDirectory(blockedWrite);
        try
        {
            Toggle(view.Timing);
            check("A failed diagnostics write restores the switch and reports the error in Debug", view.Timing.IsChecked == false &&
                !run.Controller.Timing.Enabled && !store.Load().DebugStartupTimingEnabled && view.DebugMessage.Text.Contains("Could not save"));
        }
        finally { Directory.Delete(blockedWrite); }
        Toggle(view.Timing);
        check("Debug status and saved timing flag update together", view.TimingStatus.Text.Contains("enabled") && run.Controller.Timing.Enabled &&
            store.Load().DebugStartupTimingEnabled && view.DebugMessage.Text == "");
        Capture(view, directory, "preferences-debug");

        var host = form.Controls.OfType<ElementHost>().Single();
        host.Child = null;
        var scaledRoot = new C.Grid();
        scaledRoot.Children.Add(view);
        host.Child = scaledRoot;
        view.LayoutTransform = new System.Windows.Media.ScaleTransform(1.5, 1.5);
        view.MemoryTab.IsSelected = true;
        scaledRoot.UpdateLayout();
        view.MemoryScroll.ScrollToBottom();
        scaledRoot.UpdateLayout();
        var viewport = new Rect(scaledRoot.RenderSize);
        viewport.Inflate(1, 1);
        bool Fits(FrameworkElement element) => viewport.Contains(element.TransformToAncestor(scaledRoot).TransformBounds(new Rect(element.RenderSize)));
        check("At 150% layout scale the tabs and Close stay visible and the final memory action scrolls into view",
            Fits(view.GeneralTab) && Fits(view.DebugTab) && Fits(view.CloseButton) && Fits(view.ClearHistory) && view.MemoryScroll.ScrollableHeight > 0);
        Capture(scaledRoot, directory, "preferences-memory-scaled");
        view.LayoutTransform = null;
    }
}
