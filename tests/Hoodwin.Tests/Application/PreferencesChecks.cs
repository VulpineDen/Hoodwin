using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;
using C = System.Windows.Controls;
using Cursor = System.Windows.Forms.Cursor;

internal static partial class LauncherChecks
{
    internal static PreferencesView PreferencesContent(PreferencesForm form) =>
        (PreferencesView)form.Controls.OfType<ElementHost>().Single().Child;

    static (PreferencesForm Form, PreferencesView View) OpenPreferences(StartupRun run) =>
        OpenPreferences(run.Window, run.View);

    static (PreferencesForm Form, PreferencesView View) OpenPreferences(LauncherForm window, LauncherView launcher)
    {
        var item = launcher.Gear.ContextMenu.Items.OfType<C.MenuItem>().Single(i => Equals(i.Header, "Preferences"));
        item.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        var form = window.OwnedForms.OfType<PreferencesForm>().Single();
        var view = PreferencesContent(form);
        view.UpdateLayout();
        return (form, view);
    }

    internal static async Task CheckPreferencesAsync(string directory, Action<string, bool> check)
    {
        await CheckLocalizationAsync(directory, check);
        var root = Directory.CreateDirectory(Path.Combine(directory, "profile")).FullName;
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = Saved, ConversationTitle = "Saved fixture chat",
            AttachHotkey = new(7, (int)Keys.F14), ChatHotkey = new(7, (int)Keys.F15),
            ScreenshotHotkey = new(7, (int)Keys.F16), RegionHotkey = new(7, (int)Keys.F17) });
        var login = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "Saved fixture chat"), new(Created, "Second fixture chat")] };
        var web = new LifecycleSelfTest.FakeBrowser();
        StartupRun Launch(bool withOverlay = false) => new(new ProviderCatalog(new ChatGptProvider(web, new LifecycleSelfTest.FakeBrowser(), () => login)), store, root, withOverlay);
        using (var run = Launch(withOverlay: true))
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
            check("The default handshake warning and render/tray switches come from settings", view.TimeoutInput.Text == "30" &&
                view.Experimental.IsChecked == false && view.MinimizeReady.IsChecked == true && view.OverlayEnabled.IsChecked == true);
            var applicationOptions = Visuals<C.GroupBox>(view.GeneralScroll).Single(group => Equals(group.Header, "Application"));
            check("Windows Graphics Capture is the last Application option and defaults off",
                ReferenceEquals(Visuals<C.CheckBox>(applicationOptions).Last(), view.UseWindowsGraphicsCapture) &&
                view.UseWindowsGraphicsCapture.IsChecked == false && !store.Load().UseWindowsGraphicsCapture &&
                Equals(view.UseWindowsGraphicsCapture.Content, "Use Windows Graphics Capture"));
            Toggle(view.UseWindowsGraphicsCapture);
            check("Enabling Windows Graphics Capture saves immediately", store.Load().UseWindowsGraphicsCapture);
            Toggle(view.UseWindowsGraphicsCapture);
            check("Disabling Windows Graphics Capture restores visible screen capture", !store.Load().UseWindowsGraphicsCapture);
            view.DebugTab.IsSelected = true;
            check("ChatGPT handshake diagnostics is off by default", view.ChatGptHandshakeDiagnostics.IsChecked == false &&
                !store.Load().DebugChatGptHandshakeEnabled);
            Toggle(view.ChatGptHandshakeDiagnostics);
            check("ChatGPT handshake diagnostics saves independently of connection timing", store.Load().DebugChatGptHandshakeEnabled &&
                !store.Load().DebugStartupTimingEnabled && view.ChatGptHandshakeDiagnostics.IsChecked == true && view.DebugMessage.Text == "");
            Toggle(view.ChatGptHandshakeDiagnostics);
            check("Disabling ChatGPT handshake diagnostics saves immediately", !store.Load().DebugChatGptHandshakeEnabled &&
                view.ChatGptHandshakeDiagnostics.IsChecked == false);
            check("The ChatGPT response controls report starts disabled", view.ChatGptDomDiagnostics.IsChecked == false &&
                !store.Load().DebugChatGptDomEnabled);
            Toggle(view.ChatGptDomDiagnostics);
            check("The structural report switch saves independently of handshake and timing diagnostics", store.Load().DebugChatGptDomEnabled &&
                !store.Load().DebugChatGptHandshakeEnabled && !store.Load().DebugStartupTimingEnabled && view.DebugMessage.Text == "");
            Toggle(view.ChatGptDomDiagnostics);
            check("Turning off the structural report saves the preference immediately", !store.Load().DebugChatGptDomEnabled);
            view.GeneralTab.IsSelected = true;
            var connectionOptions = Visuals<C.GroupBox>(view.GeneralScroll).Single(group => Equals(group.Header, "Connection"));
            check("General Connection shows the enabled-by-default image compression switch",
                Visuals<C.CheckBox>(connectionOptions).Contains(view.CompressImages) && view.CompressImages.IsChecked == true &&
                Equals(view.CompressImages.Content, "Compress images before sending"));
            if (typeof(SetupController).Assembly.GetType("WindowsFolder") != null)
                await CheckDataFolderAsync(view, store.DataDirectory, check);

            await CheckTimeoutInputAsync(run, store, check);
            (form, view) = OpenPreferences(run);
            check("Closing only Preferences retains the staged new-chat choice", run.Window.Visible && run.View.NewChat.IsChecked == true &&
                !run.Controller.LauncherConnected && web.Requests.Count == 0);
            Toggle(run.View.NewChat);
            check("Returning from new-chat staging restores the previous prepared conversation", Equals(run.View.Conversation.SelectedItem, prepared));
            await CheckPreferenceTabsAsync(run, form, view, store, directory, check);
            CheckSettingHints(form, view, directory, check);
            view.MemoryTab.IsSelected = true;
            view.UpdateLayout();
            view.Preload.Focus();
            view.Preload.Text = "999999";
            form.Close();
            check("Closing directly after typing in Memory saves the clamped upper turn limit", store.Load().HistoryPreload == 9999);

            // Hold the submitted exchange while editing its warning threshold.
            (form, view) = OpenPreferences(run);
            view.GeneralTab.IsSelected = true;
            view.TimeoutInput.Text = "30";
            Invoke(view.CloseButton);
            await Until(() => form.IsDisposed);
            web.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Invoke(run.View.Primary);
            await Until(() => web.ConnectionDeadlines.Count == 1 && run.Controller.BackgroundHandshake);
            var running = web.ConnectionDeadlines.Single();
            (form, view) = OpenPreferences(run);
            check("Connecting leaves the timeout editable", view.TimeoutInput.IsEnabled && view.TimeoutInput.Text == "30" && Equals(run.View.Primary.Content, "Cancel"));
            view.TimeoutInput.Focus();
            view.TimeoutInput.Text = "1";
            form.Close();
            await Task.Delay(TimeSpan.FromMilliseconds(1150));
            check("Changing to one second cannot shorten a running 30-second handshake", store.Load().HandshakeTimeoutSeconds == 1 &&
                run.Controller.BackgroundHandshake && !running.Token.IsCancellationRequested && running.DeadlineUnixMilliseconds == null &&
                !run.Controller.SettingsStatus.Contains("Still waiting") && web.ConnectionDeadlines.Count == 1);
            web.HandshakeGate.SetResult(true);
            await Until(() => Equals(run.View.Primary.Content, "Disconnect"));
            await run.Controller.AttachAsync(run.Processes.Process);
            var attachment = run.Controller.Games!.Current;
            (form, view) = OpenPreferences(run);
            view.OverlayTab.IsSelected = true;
            await SelectPopupPositionAsync(form, view, 1);
            check("Clicking Bottom center while attached saves the choice and keeps the existing game and connection",
                view.PopupPosition.SelectionBoxItem is "Bottom center" && store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomCenter &&
                ReferenceEquals(attachment, run.Controller.Games.Current) && run.Controller.GameReady && web.ConnectionDeadlines.Count == 1);
            view.GeneralTab.IsSelected = true;
            view.CompressImages.BringIntoView();
            view.UpdateLayout();
            await ClickPreferenceAsync(form, (FrameworkElement)view.CompressImages.Template.FindName("Mark", view.CompressImages));
            check("Image compression saves while attached without reconnecting", !store.Load().CompressImagesBeforeSending &&
                ReferenceEquals(attachment, run.Controller.Games.Current) && run.Controller.GameReady && web.ConnectionDeadlines.Count == 1);
            view.TimeoutInput.Focus();
            view.TimeoutInput.Text = "12";
            form.Close();
            check("Saving while connected preserves the same synthetic game, chat and session", attachment != null &&
                ReferenceEquals(attachment, run.Controller.Games.Current) && run.Controller.GameReady && run.Controller.LauncherConnected &&
                Equals(run.View.Primary.Content, "Disconnect") && run.Controller.Settings.ConversationId == Saved &&
                store.Load().HandshakeTimeoutSeconds == 12 && web.ConnectionDeadlines.Count == 1);
            await run.DisconnectAsync();
            // Hiding the launcher at readiness can synchronously commit a Preferences editor.
            run.Controller.SetHandshakeTimeoutSeconds(1);
            web.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void EditAtReadiness() => run.Controller.SetHandshakeTimeoutSeconds(24);
            run.Controller.ReadyForAttachment += EditAtReadiness;
            Invoke(run.View.Primary);
            await Until(() => run.Controller.SettingsStatus.Contains("(1 s). Still waiting."));
            check("The next confirmed handshake uses the threshold sampled before its readiness notification",
                web.ConnectionDeadlines.Count == 2 && !web.ConnectionDeadlines.Last().Token.IsCancellationRequested &&
                run.Controller.BackgroundHandshake && Equals(run.View.Primary.Content, "Cancel"));
            web.HandshakeGate.SetResult(true);
            await Until(() => Equals(run.View.Primary.Content, "Disconnect"));
            run.Controller.ReadyForAttachment -= EditAtReadiness;
            check("A save inside the readiness notification is reserved for a later handshake", store.Load().HandshakeTimeoutSeconds == 24);
            await run.Controller.PrepareExitAsync();
        }
        using var restarted = Launch();
        await restarted.Window.StartAsync();
        var restored = OpenPreferences(restarted).View;
        check("A fresh launcher and Preferences restore application, overlay, memory and debug values",
            restored.TimeoutInput.Text == "24" && restored.Experimental.IsChecked == true && restored.MinimizeReady.IsChecked == false &&
            Equals(restored.ChatKey.Content, "Ctrl+Shift+G") && restored.Depth.Text == "1" && restored.Preload.Text == "9999" &&
            restarted.Controller.Conversation?.SessionHistory is { HistoryDepth: 1, Preload: 9999 } && restored.Timing.IsChecked == true);
        check("Reopening Preferences restores the saved position and its label",
            restored.PopupPosition.SelectedItem is C.ComboBoxItem { Content: "Bottom center" });
        check("Restart restores the disabled image compression preference", restored.CompressImages.IsChecked == false);
        check("Restart restores opaque chat message backgrounds", restored.TranslucentMessages.IsChecked == false);
        restored.DebugTab.IsSelected = true;
        var trace = new FileInfo(Path.Combine(store.DataDirectory, "startup-timing.jsonl"));
        long lengthAtRestart = trace.Length;
        restarted.Controller.Timing.Mark("restart_probe");
        trace.Refresh();
        check("Restart resumes writing the enabled timing log", trace.Length > lengthAtRestart);
        Toggle(restored.Timing);
        trace.Refresh();
        long lengthWhenDisabled = trace.Length;
        restarted.Controller.Timing.Mark("disabled_probe");
        trace.Refresh();
        check("Disabling diagnostics stops writes immediately and saves the choice",
            !store.Load().DebugStartupTimingEnabled && !restarted.Controller.Timing.Enabled && trace.Length == lengthWhenDisabled);
        await restarted.Controller.PrepareExitAsync();
    }

    static Task CheckLocalizationAsync(string directory, Action<string, bool> check)
    {
        Task work = Task.CompletedTask;
        StartLocalizationChecks(directory, check, ref work);
        return work;
    }

    static partial void StartLocalizationChecks(string directory, Action<string, bool> check, ref Task work);

    static async Task CheckDataFolderAsync(PreferencesView view, string profile, Action<string, bool> check)
    {
        var button = (C.Button)view.FindName("OpenDataFolder");
        var message = (C.TextBlock)view.FindName("DataFolderMessage");
        check("Open data folder is the last action on General", Equals(button.Content, "Open data folder") &&
            Visuals<C.Button>((FrameworkElement)view.GeneralScroll.Content).Last() == button);

        // Observe the actual button command without opening an Explorer window during regression.
        string? destination = null;
        void Observe(object sender, ExecutedRoutedEventArgs args)
        {
            destination = (string)args.Parameter;
            args.Handled = true;
        }
        CommandManager.AddPreviewExecutedHandler(button, Observe);
        try {
            Invoke(button);
            await Until(() => destination != null);
            check("The button opens the current fixture profile root", destination == profile && Equals(button.ToolTip, profile));
        } finally { CommandManager.RemovePreviewExecutedHandler(button, Observe); }

        button.CommandParameter = Path.Combine(profile, "settings.json");
        try {
            Invoke(button);
            await Until(() => message.Text.Contains("Could not open the data folder"));
            check("An unavailable data directory shows feedback on General", view.GeneralTab.IsSelected && message.IsVisible);
        } finally { button.CommandParameter = profile; }
    }

    static void CheckSettingHints(PreferencesForm form, PreferencesView view, string directory, Action<string, bool> check)
    {
        var originalSize = form.Size;
        form.Width = form.MinimumSize.Width;
        (C.TabItem Tab, C.ScrollViewer Scroll, int Count)[] pages = [
            (view.GeneralTab, view.GeneralScroll, 7), (view.OverlayTab, view.OverlayScroll, 14),
            (view.MemoryTab, view.MemoryScroll, 5), (view.DebugTab, view.DebugScroll, 3)];
        foreach (var (tab, scroll, count) in pages)
        {
            tab.IsSelected = true;
            scroll.ScrollToTop();
            view.UpdateLayout();
            var options = Visuals<FrameworkElement>(scroll).Where(element =>
                element is C.CheckBox || element is C.Label { Target: not null }).ToList();
            check($"{tab.Header} exposes all {count} settings", options.Count == count);
            foreach (var option in options)
            {
                var row = option is C.CheckBox ? option : (FrameworkElement)option.Parent;
                var rows = (C.Panel)row.Parent;
                var hint = rows.Children.Cast<UIElement>().Skip(rows.Children.IndexOf(row) + 1).FirstOrDefault() as C.TextBlock;
                hint?.BringIntoView();
                view.UpdateLayout();
                var label = option is C.CheckBox box ? box.Template.FindName("Caption", box) as FrameworkElement : option;
                if (option == view.SaveHistory)
                    check("The complete saved-history label wraps at the minimum Preferences width",
                        label is C.TextBlock caption && caption.Text == (string)view.SaveHistory.Content &&
                        caption.ActualHeight > caption.FontSize * 2);
                var viewport = Visuals<C.ScrollContentPresenter>(scroll).First();
                bool fits = false;
                if (hint != null && label != null)
                {
                    var bounds = hint.TransformToAncestor(viewport).TransformBounds(new Rect(hint.RenderSize));
                    var visible = new Rect(viewport.RenderSize);
                    visible.Inflate(1, 1);
                    fits = visible.Contains(bounds) && Math.Abs(label.TranslatePoint(new(), viewport).X - bounds.Left) <= 1;
                }
                check($"{tab.Header} / {((C.ContentControl)option).Content} has visible, aligned, wrapping help outside keyboard traversal",
                    fits && hint is { IsVisible: true, Focusable: false, TextWrapping: TextWrapping.Wrap, Text.Length: > 0 });
            }
            scroll.ScrollToBottom();
            view.UpdateLayout();
            Capture(view, directory, $"preferences-{tab.Header}-narrow-bottom");
            scroll.ScrollToTop();
            view.UpdateLayout();
            Capture(view, directory, $"preferences-{tab.Header}-narrow");
        }
        form.Size = originalSize;
    }

    static async Task CheckTimeoutInputAsync(StartupRun run, SettingsStore store, Action<string, bool> check)
    {
        var (form, view) = OpenPreferences(run);
        form.Activate();
        if (Native.GetForegroundWindow() != form.Handle)
        {
            form.TopMost = true;
            try { await ClickPreferenceAsync(form, view.Fox); }
            finally { form.TopMost = false; }
        }
        await Until(() => Native.GetForegroundWindow() == form.Handle);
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
        form.Close();
        (form, view) = OpenPreferences(run);
        await Until(() => Native.GetForegroundWindow() == form.Handle && view.GeneralScroll.IsVisible);
        await CheckTabNavigationAsync(form, view, KeysToPreferences, check);
        view.GeneralTab.Focus();
        KeysToPreferences("{RIGHT}");
        check("Right arrow selects Overlay from the focused General tab", view.OverlayTab.IsSelected && view.OverlayTab.IsKeyboardFocused);
        KeysToPreferences("{LEFT}");
        check("Left arrow returns keyboard focus to General", view.GeneralTab.IsSelected && view.GeneralTab.IsKeyboardFocused);
        Edit("1");
        run.Controller.SetPreparingComposerImage(true);
        run.Controller.SetPreparingComposerImage(false);
        check("Disconnected typing survives controller refresh without changing the saved value", view.TimeoutInput.Text == "1" &&
            SavedSeconds() == 30 && view.TimeoutInput.IsKeyboardFocused);
        KeysToPreferences("{TAB}");
        check("Forward Tab traversal saves the lower bound", !view.TimeoutInput.IsKeyboardFocused && SavedSeconds() == 1);
        Edit("300");
        KeysToPreferences("+{TAB}");
        check("Reverse Tab traversal saves the upper bound", !view.TimeoutInput.IsKeyboardFocused && SavedSeconds() == 300);
        Edit("37");
        var checkbox = view.MinimizeReady;
        var caption = (FrameworkElement)checkbox.Template.FindName("Caption", checkbox);
        var labelPoint = caption.PointToScreen(new System.Windows.Point(8, caption.ActualHeight / 2));
        await ClickPreferencePointAsync(form, new((int)labelPoint.X, (int)labelPoint.Y));
        check("Clicking a checkbox label saves the active editor without toggling the preference",
            SavedSeconds() == 37 && checkbox.IsChecked == true && store.Load().MinimizeToTrayWhenReady);
        var blankPoint = checkbox.PointToScreen(new System.Windows.Point(checkbox.ActualWidth - 8, checkbox.ActualHeight / 2));
        await ClickPreferencePointAsync(form, new((int)blankPoint.X, (int)blankPoint.Y));
        check("Clicking empty space past a checkbox label leaves the preference enabled", checkbox.IsChecked == true && store.Load().MinimizeToTrayWhenReady);
        Edit("38");
        await ClickPreferenceAsync(form, (FrameworkElement)checkbox.Template.FindName("Mark", checkbox));
        check("Clicking the checkbox square saves the timeout and toggles the preference", SavedSeconds() == 38 &&
            view.MinimizeReady.IsChecked == false && !store.Load().MinimizeToTrayWhenReady);
        checkbox.Focus();
        KeysToPreferences(" ");
        check("Space on a focused checkbox still toggles the preference", checkbox.IsChecked == true && store.Load().MinimizeToTrayWhenReady);
        KeysToPreferences(" ");
        Edit("25");
        KeysToPreferences("^{TAB}");
        check("Ctrl+Tab saves the active editor and leaves the new page unfocused",
            SavedSeconds() == 25 && view.OverlayTab.IsSelected && !view.OverlayScroll.IsKeyboardFocusWithin);
        KeysToPreferences("^+{TAB}");
        check("Ctrl+Shift+Tab returns without restoring the previous editor", view.GeneralTab.IsSelected && !view.GeneralScroll.IsKeyboardFocusWithin);
        KeysToPreferences("{TAB}");
        check("Tab starts at the first option after a keyboard page change", FirstGeneralOption(view).IsKeyboardFocused);
        Edit("24");
        view.MemoryTab.IsSelected = true;
        check("Selecting a page programmatically saves the editor text and resets editing focus", SavedSeconds() == 24 &&
            !view.MemoryScroll.IsKeyboardFocusWithin);
        foreach (var (input, expected) in new[] { ("0", 1), ("301", 300), (new string('9', 60), 300), ("0025", 25) })
        {
            Edit(input);
            view.MinimizeReady.Focus();
            check($"The timeout normalizes {input} to {expected} on focus loss", SavedSeconds() == expected &&
                view.TimeoutInput.Text == expected.ToString() && view.TimeoutMessage.Text == "");
        }
        Edit("37");
        KeysToPreferences("{END}a-., ");
        check("Typing letters, signs, separators and spaces cannot enter the numeric field", view.TimeoutInput.Text == "37");
        Edit("");
        view.MinimizeReady.Focus();
        check("An empty numeric draft preserves the last saved value", SavedSeconds() == 25 && view.TimeoutMessage.Text.Contains("25"));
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
        await Until(() => Native.GetForegroundWindow() == run.Window.Handle);
        check("Alt+F4 directly after editing saves and returns focus to the launcher", SavedSeconds() == 19 &&
            run.Window.Visible && Native.GetForegroundWindow() == run.Window.Handle);
    }

    static async Task CheckTabNavigationAsync(PreferencesForm form, PreferencesView view, Action<string> keys, Action<string, bool> check)
    {
        check("Opening Preferences leaves the General options unfocused", !view.GeneralScroll.IsKeyboardFocusWithin);
        keys("{TAB}");
        var firstGeneral = FirstGeneralOption(view);
        check("The first Tab after opening focuses the first General option", firstGeneral.IsKeyboardFocused);

        async Task EnterPage(C.TabItem tab, FrameworkElement first)
        {
            await ClickPreferenceAsync(form, tab);
            check($"Clicking {tab.Header} selects the page with no focused option",
                tab.IsSelected && !((FrameworkElement)tab.Content).IsKeyboardFocusWithin);
            keys("{TAB}");
            check($"Tab enters {tab.Header} at its first option", first.IsKeyboardFocused);
        }
        await EnterPage(view.OverlayTab, view.AutoScroll);
        await EnterPage(view.MemoryTab, view.TextBudget);
        keys("{TAB}");
        check("Tab continues to the second Memory editor", view.ImageBudget.IsKeyboardFocused);
        keys("+{TAB}");
        check("Shift+Tab returns to the first Memory editor", view.TextBudget.IsKeyboardFocused);
        keys("{TAB}");
        await EnterPage(view.DebugTab, view.Timing);
        await ClickPreferenceAsync(form, view.MemoryTab);
        check("Returning to Memory leaves its previous editor unfocused", view.MemoryTab.IsSelected && !view.MemoryScroll.IsKeyboardFocusWithin);
        keys("{TAB}");
        check("Tab starts again at the first Memory editor", view.TextBudget.IsKeyboardFocused);
        await EnterPage(view.GeneralTab, firstGeneral);
    }

    static FrameworkElement FirstGeneralOption(PreferencesView view) =>
        view.FindName("LanguagePicker") as FrameworkElement ?? view.OverlayEnabled;

    [DllImport("user32.dll")] static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);

    static async Task ClickPreferenceAsync(Form form, FrameworkElement control)
    {
        control.BringIntoView();
        control.UpdateLayout();
        var center = control.PointToScreen(new System.Windows.Point(control.ActualWidth / 2, control.ActualHeight / 2));
        await ClickPreferencePointAsync(form, new((int)center.X, (int)center.Y));
    }

    static async Task ClickPreferencePointAsync(Form form, System.Drawing.Point point, bool wheel = false, nint popup = 0)
    {
        var original = Cursor.Position;
        try
        {
            Cursor.Position = point;
            await Task.Delay(60);
            nint expectedRoot = popup == 0 ? form.Handle : popup;
            nint actualRoot = GetAncestor(WindowFromPoint(point), 2);
            nint foreground = Native.GetForegroundWindow();
            if (Cursor.Position != point || actualRoot != expectedRoot || (wheel || popup != 0) && foreground != form.Handle)
                throw new InvalidOperationException($"The preferences fixture does not own the pointer target ({point}, " +
                    $"cursor {Cursor.Position}, target {actualRoot} expected {expectedRoot}, foreground {foreground}, form {form.Handle}).");
            if (wheel) mouse_event(0x0800, 0, 0, unchecked((uint)-120), 0);
            else
            {
                mouse_event(2, 0, 0, 0, 0);
                mouse_event(4, 0, 0, 0, 0);
            }
            await Task.Delay(60);
        }
        finally { Cursor.Position = original; }
    }

    static async Task SelectPopupPositionAsync(Form form, PreferencesView view, int index)
    {
        var selector = view.PopupPosition;
        selector.BringIntoView();
        selector.UpdateLayout();
        if (Native.GetForegroundWindow() != form.Handle || !selector.Focus())
            throw new InvalidOperationException("The preferences fixture could not focus its position selector.");
        await ClickPreferenceAsync(form, selector);
        C.ComboBoxItem? row = null;
        await Until(() => selector.IsDropDownOpen &&
            (row = selector.ItemContainerGenerator.ContainerFromIndex(index) as C.ComboBoxItem) is { IsVisible: true, ActualHeight: > 0 });
        var option = row ?? throw new InvalidOperationException("The position option was not displayed.");
        var center = option.PointToScreen(new System.Windows.Point(option.ActualWidth / 2, option.ActualHeight / 2));
        if (PresentationSource.FromVisual(option) is not System.Windows.Interop.HwndSource source ||
            source.Handle == 0 || Native.ProcessId(source.Handle) != Environment.ProcessId)
            throw new InvalidOperationException("The position option has no fixture popup window.");
        await ClickPreferencePointAsync(form, new((int)center.X, (int)center.Y), popup: source.Handle);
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
        view.UpdateLayout();
        var chatOptions = ((C.Panel)view.CtrlEnterToSend.Parent).Children.OfType<C.CheckBox>().ToList();
        check("Translucent message backgrounds defaults on directly after the send shortcut",
            chatOptions[chatOptions.IndexOf(view.CtrlEnterToSend) + 1] == view.TranslucentMessages &&
            view.TranslucentMessages.IsChecked == true);
        Toggle(view.TranslucentMessages);
        check("The Overlay switch saves opaque message backgrounds", !store.Load().TranslucentMessageBackgrounds);
        check("The default position uses one plain label at the end of Chat and capture",
            view.PopupPosition.SelectionBoxItem is "Bottom right" &&
            Visuals<C.GroupBox>(view).Any(group => Equals(group.Header, "Chat and capture") &&
                Visuals<C.ComboBox>(group).Contains(view.PopupPosition)) &&
            view.Hdr.TranslatePoint(new System.Windows.Point(0, view.Hdr.ActualHeight), view).Y <
                view.PopupPosition.TranslatePoint(new System.Windows.Point(), view).Y);
        view.PopupPosition.Focus();
        view.EndEditing();
        check("Ending an editor interaction preserves focus on the position selector", view.PopupPosition.IsKeyboardFocused);
        await SelectPopupPositionAsync(form, view, 0);
        check($"Clicking Bottom left selects its plain label and saves it without an attachment (shown: {view.PopupPosition.SelectionBoxItem}, saved: {store.Load().ResponsePopupPosition})",
            view.PopupPosition.SelectionBoxItem is "Bottom left" && store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomLeft);
        await SelectPopupPositionAsync(form, view, 2);
        check("Clicking Bottom right restores the default anchor and shows its plain label",
            view.PopupPosition.SelectionBoxItem is "Bottom right" && store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomRight);
        view.OverlayScroll.ScrollToTop();
        await Until(() => view.OverlayScroll.VerticalOffset == 0);
        Capture(view, directory, "preferences-overlay-chat-and-capture");
        void Edit(C.TextBox field, string input)
        {
            field.BringIntoView();
            view.UpdateLayout();
            if (!field.Focus()) throw new InvalidOperationException("Could not focus " + field.Name);
            field.SelectAll();
            field.SelectedText = input;
        }
        bool NoApply() => !Visuals<C.Button>(view).Any(button => Equals(button.Content, "Apply"));
        check("Overlay has no Apply button", NoApply());
        await CheckShortcutRecordingAsync(run, form, view, store, directory, check);
        Edit(view.Dim, "65");
        Toggle(view.HidePrefix);
        view.MemoryTab.IsSelected = true;
        view.OverlayTab.IsSelected = true;
        check("A numeric edit commits independently of shortcut recording when switching tabs", view.Dim.Text == "65" &&
            store.Load().RegionDimmingPercent == 65 && !store.Load().HideGamePrefix);
        Edit(view.Duration, "200");
        await ClickPreferenceAsync(form, view.DurationHint);
        check("Clicking help text commits the bounded duration and keeps the recorded shortcut", store.Load().ChatHotkey.ToString() == "Ctrl+Shift+G" &&
            store.Load().ResponseNotificationSeconds == 120 && view.Duration.Text == "120" && !view.Duration.IsKeyboardFocused);
        Toggle(view.EscapeGame);
        check("Escape-to-game takes effect on the switch itself", store.Load().SendEscapeToGame);
        Edit(view.Dim, "500");
        if (Native.GetForegroundWindow() != form.Handle) throw new InvalidOperationException("Preferences must own keyboard input.");
        SendKeys.SendWait("{ENTER}");
        check("Enter saves a clamped dimming value and clears the active input", store.Load().RegionDimmingPercent == 100 &&
            view.Dim.Text == "100" && !view.Dim.IsKeyboardFocused);
        Capture(view, directory, "preferences-overlay");

        view.MemoryTab.IsSelected = true;
        check("Memory has no Apply button", NoApply());
        var user = run.Controller.Conversation!;
        foreach (var id in new[] { "older", "newer" })
            user.Buffer.Add(new(id, Saved, id + " synthetic turn") { Complete = true, Response = "fixture answer" });
        await user.SessionHistory.SaveHistoryAsync();
        Edit(view.TextBudget, "19");
        Edit(view.ImageBudget, "9999");
        await ClickPreferenceAsync(form, Visuals<C.Label>(view).Single(label => label.Target == view.ImageBudget));
        await Until(() => user.Buffer.Images.Limit == 1024 * HistoryLimits.BytesPerMiB);
        check("Clicking the Image cache label clears focus and saves clamped text and image budgets",
            !view.ImageBudget.IsKeyboardFocused && view.ImageBudget.Text == "1024" && view.TextBudget.Text == "20" &&
            store.Load() is { HistoryTextMemoryMiB: 20, HistoryImageMemoryMiB: 1024 } && user.History.Count == 2);
        Edit(view.Depth, "1");
        view.Depth.CaretIndex = view.Depth.Text.Length;
        view.Depth.SelectedText = "00";
        check("Typing the prefix of 100 cannot trim the feed to one turn", store.Load().HistoryDepth == 50 && user.History.Count == 2);
        await ClickPreferenceAsync(form, view.Fox);
        check("Clicking the header artwork commits depth without trimming either turn", view.Depth.Text == "100" &&
            store.Load().HistoryDepth == 100 && !view.Depth.IsKeyboardFocused && user.History.Count == 2);
        Edit(view.Preload, "0");
        var blank = view.Surface.PointToScreen(new System.Windows.Point(8, 8));
        await ClickPreferencePointAsync(form, new((int)blank.X, (int)blank.Y));
        check("Empty window background ends the edit and applies the minimum preload", !view.Preload.IsKeyboardFocused &&
            view.Preload.Text == "1" && store.Load().HistoryPreload == 1);
        Edit(view.TextBudget, "60");
        var caption = new System.Drawing.Point(form.Left + form.Width / 2, form.PointToScreen(System.Drawing.Point.Empty).Y - SystemInformation.CaptionHeight / 2);
        await ClickPreferencePointAsync(form, caption);
        check("Clicking the native title bar ends the edit and saves its value", !view.TextBudget.IsKeyboardFocused && store.Load().HistoryTextMemoryMiB == 60);
        Edit(view.ImageBudget, "100");
        var bar = Visuals<C.Primitives.ScrollBar>(view.MemoryScroll).Single(b => b.IsVisible && b.Orientation == C.Orientation.Vertical);
        await ClickPreferenceAsync(form, Visuals<C.Primitives.Thumb>(bar).Single());
        check("Clicking the scrollbar thumb clears the editor and commits the image limit", !view.ImageBudget.IsKeyboardFocused && store.Load().HistoryImageMemoryMiB == 100);
        foreach (string pasted in new[] { "77", "12a", "-5", "1.5", "3 4", "１２" })
        {
            var args = new DataObjectPastingEventArgs(new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, pasted),
                false, System.Windows.DataFormats.UnicodeText);
            view.ImageBudget.RaiseEvent(args);
            check($"Numeric paste accepts only ASCII digits ({pasted})", args.CommandCancelled == (pasted != "77"));
        }
        Edit(view.Depth, "1");
        var help = view.DepthHint.PointToScreen(new System.Windows.Point(2, 2));
        await ClickPreferencePointAsync(form, new((int)help.X, (int)help.Y), wheel: true);
        await Until(() => !user.SessionHistory.HistoryBusy && user.History.Count == 1);
        check("Scrolling the page commits the finished edit and trims only the synthetic feed",
            store.Load() is { HistoryTextMemoryMiB: 60, HistoryImageMemoryMiB: 100, HistoryDepth: 1, HistoryPreload: 1 } &&
            user.SessionHistory.HistoryDepth == 1 && user.SessionHistory.Preload == 1 && !view.Depth.IsKeyboardFocused && view.MemoryScroll.VerticalOffset > 0 &&
            (await user.Archive.RestoreAsync(5, 0)).Single().Id == "newer");
        Toggle(view.SaveHistory);
        await Until(() => !store.Load().SaveHistoryEnabled && view.SaveHistory.IsEnabled);
        check("Disabling history saving reaches the active conversation and retains the existing archive",
            !user.SessionHistory.SaveHistoryEnabled && await user.SessionHistory.SavedHistorySizeAsync() > 0);
        Toggle(view.SaveHistory);
        await Until(() => store.Load().SaveHistoryEnabled && view.SaveHistory.IsEnabled);
        Invoke(view.RefreshSize);
        await Until(() => view.ArchiveSize.Text.Contains("bytes)") && !view.ArchiveSize.Text.Contains("(0 bytes)"));
        Invoke(view.ClearHistory);
        await Until(() => view.CancelClear.IsVisible);
        Invoke(view.CancelClear);
        await Until(() => !view.CancelClear.IsVisible);
        check("Cancelling Clear preserves the synthetic saved turn", (await user.Archive.RestoreAsync(5, 0)).Count == 1);
        Invoke(view.ClearHistory);
        await Until(() => view.ConfirmClear.IsVisible);
        Invoke(view.ConfirmClear);
        await Until(() => view.ArchiveResult.Text.Contains("cleared") && view.ArchiveSize.Text.Contains("(0 bytes)"));
        check("Confirmed Clear refreshes the archive size and removes the retained entries", await user.SessionHistory.SavedHistorySizeAsync() == 0 && user.History.Count == 0);
        Directory.CreateDirectory(Path.GetDirectoryName(user.Archive.Root)!);
        File.WriteAllText(user.Archive.Root, "Synthetic blocked archive folder");
        try
        {
            Invoke(view.OpenFolder);
            await Until(() => view.ArchiveResult.Text.Contains("Could not open"));
            user.Buffer.Add(new("retry", Saved, "synthetic retry") { Complete = true, Response = "fixture answer" });
            Edit(view.ImageBudget, "120");
            await ClickPreferenceAsync(form, view.Fox);
            await Until(() => view.RetryHistory.IsVisible && view.RetryHistory.IsEnabled);
            check("Archive failure exposes its notice, folder error and retry control", view.RetryHistory.IsVisible &&
                view.ArchiveNotice.Text.Contains("attention") && view.OpenFolder.IsEnabled && view.ImageBudget.Text == "120" &&
                user.Buffer.Images.Limit == 100 * HistoryLimits.BytesPerMiB);
        }
        finally { File.Delete(user.Archive.Root); }
        Invoke(view.RetryHistory);
        await Until(() => !view.RetryHistory.IsVisible && view.ArchiveResult.Text == "History saved." &&
            view.ArchiveSize.Text.Contains("bytes)") && !view.ArchiveSize.Text.Contains("(0 bytes)"));
        check("Retry writes the retained synthetic turn and completes the pending memory budget change",
            (await user.Archive.RestoreAsync(5, 0)).Single().Id == "retry" && user.Buffer.Images.Limit == 120 * HistoryLimits.BytesPerMiB);
        view.MemoryScroll.ScrollToTop();
        Capture(view, directory, "preferences-memory");
        view.DebugTab.IsSelected = true;
        run.Controller.Timing.Mark("disabled_probe");
        check("Diagnostics starts off without creating a timing log", view.Timing.IsChecked == false &&
            !run.Controller.Timing.Enabled && !File.Exists(Path.Combine(store.DataDirectory, "startup-timing.jsonl")));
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
