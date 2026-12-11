using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using Hoodwin.Desktop;
using MenuItem = System.Windows.Controls.MenuItem;

internal static partial class LauncherChecks
{
    static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    static bool AboutIsCentered(AboutForm about, LauncherForm launcher) =>
        Math.Abs(2 * (about.Left - launcher.Left) + about.Width - launcher.Width) <= 1 &&
        Math.Abs(2 * (about.Top - launcher.Top) + about.Height - launcher.Height) <= 1;

    static async Task CheckAboutPlacementAsync(StartupRun run, Action<string, bool> check)
    {
        var launcher = run.Window;
        var original = launcher.Bounds;
        launcher.Location = Screen.FromControl(launcher).WorkingArea.Location;
        Choose(run.View.AboutItem);
        var about = launcher.OwnedForms.OfType<AboutForm>().Single();
        check("About opens centered on the signed-out launcher", AboutIsCentered(about, launcher));
        foreach (var screen in Screen.AllScreens)
        {
            var area = screen.WorkingArea;
            launcher.Location = new(area.Right - launcher.Width, area.Top);
            await Task.Yield();
            check($"Open About follows the launcher on {screen.DeviceName}", AboutIsCentered(about, launcher));
        }
        launcher.Size = new(launcher.Width + 51, launcher.Height + 33);
        check("Open About stays centered when the launcher is resized", AboutIsCentered(about, launcher));
        launcher.WindowState = FormWindowState.Maximized;
        check("Open About is centered on the maximized launcher", AboutIsCentered(about, launcher));
        launcher.WindowState = FormWindowState.Normal;
        check("Open About is centered on the restored launcher", AboutIsCentered(about, launcher));
        about.Left += 45;
        Choose(run.View.AboutItem);
        check("Selecting About again centers the existing window", AboutIsCentered(about, launcher) &&
            launcher.OwnedForms.OfType<AboutForm>().Single() == about);
        about.Close();
        launcher.Bounds = original;
    }

    internal static async Task CheckGearAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "gear")).FullName;
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        var web = new LoginBrowser { Chats = [new(Saved, "Fixture chat")] };
        var connection = new LifecycleSelfTest.FakeBrowser();
        var gameplay = new LifecycleSelfTest.FakeBrowser();
        using var gateway = new OpenClawFixture();
        var other = new ProviderDraft(OpenClawProvider.Local with { AccountOrEndpoint = gateway.Url.AbsoluteUri, AgentId = "alpha" },
            "global", "physical-a");
        store.Save(new HoodwinSettings { ConversationId = Saved, LastOpenClawUrl = gateway.Url.AbsoluteUri,
            SaveHistoryEnabled = true }.WithLauncherChoice(other));
        int pickerCount = 0;
        ISetupBrowser OpenWebPicker() { pickerCount++; return web; }
        var opened = new List<Uri>();
        Action? whenProjectPageOpens = null;
        var supportPage = new Uri("https://ko-fi.com/hoodwin");
        var gitHubPage = new Uri("https://github.com/VulpineDen/Hoodwin");
        const string draft = "Keep this unsent draft";
        using var run = new StartupRun(new(new ChatGptProvider(connection, gameplay, OpenWebPicker), new OpenClawProvider(new(root))),
            store, root, openProjectPage: page => { opened.Add(page); whenProjectPageOpens?.Invoke(); });
        var view = run.View;
        var controller = run.Controller;
        bool KoFiCaptionUnderlined() => view.KoFiLink.TextDecorations is null or { Count: 0 } &&
            view.KoFiCaption.TextDecorations is { Count: 1 } &&
            view.KoFiCaption.TextDecorations[0].Location == TextDecorationLocation.Underline;
        await run.Window.StartAsync();
        var feed = controller.Conversation!;
        feed.Buffer.Add(new("fixture-history", Saved, "synthetic history") { Complete = true, Response = "fixture answer" });
        await feed.SessionHistory.SaveHistoryAsync();

        void MenuKey(string keys)
        {
            if (Native.GetForegroundWindow() != run.Window.Handle &&
                (PresentationSource.FromVisual(view.GearMenu) as HwndSource)?.Handle != Native.GetForegroundWindow())
                throw new InvalidOperationException("The gear fixture must own keyboard input.");
            SendKeys.SendWait(keys);
        }
        async Task<bool> ClickProjectLinkAndReturnAsync(Form owner, FrameworkElement link, Func<bool> focusMoved)
        {
            var previous = opened.Count;
            bool focusMovedBeforeBrowser = false;
            using (var browserWindow = new Form { ShowInTaskbar = false, Text = "Project link browser fixture" })
            {
                whenProjectPageOpens = () =>
                {
                    focusMovedBeforeBrowser = focusMoved();
                    browserWindow.Show(owner);
                    browserWindow.Activate();
                };
                try
                {
                    await ClickPreferenceAsync(owner, link);
                    if (opened.Count != previous + 1 || !browserWindow.Visible)
                        throw new InvalidOperationException("The mouse click did not open the project link fixture window.");
                    await Until(() => Native.GetForegroundWindow() == browserWindow.Handle);
                }
                finally { whenProjectPageOpens = null; }
                browserWindow.Close();
            }
            owner.Activate();
            await Until(() => Native.GetForegroundWindow() == owner.Handle);
            return focusMovedBeforeBrowser;
        }
        async Task CloseAboutAsync(bool connected)
        {
            var before = view.Conversation.SelectedItem;
            var form = run.Window.OwnedForms.OfType<AboutForm>().Single();
            var about = (AboutView)form.Controls.OfType<ElementHost>().Single().Child;
            check("Reopened About is centered " + (connected ? "while connected" : "before sign-in"),
                AboutIsCentered(form, run.Window));
            var version = FileVersionInfo.GetVersionInfo(typeof(AboutForm).Assembly.Location).ProductVersion;
            check("About contains the fox, accepted copy and product version from the running build", about.Fox.Source != null &&
                about.Tagline.Text == "Your in-game companion" && about.VersionText.Text == "Version " + version &&
                about.AuthorText.Text == "Created by Vladyslav Merdov" && about.LicenseText.Text == "GNU GPL v3" &&
                Equals(about.CloseButton.Content, "Close"));
            about.UpdateLayout();
            var badge = about.KoFiButton.TranslatePoint(new System.Windows.Point(), about);
            var versionBottom = about.VersionText.TranslatePoint(new System.Windows.Point(0, about.VersionText.ActualHeight), about).Y;
            var authorTop = about.AuthorText.TranslatePoint(new System.Windows.Point(), about).Y;
            check("The accessible red Ko-fi badge is centered between the version and the author", about.KoFiBadge.Source != null &&
                AutomationProperties.GetName(about.KoFiButton) == "Buy Hoodwin a coffee on Ko-fi" &&
                Math.Abs(2 * badge.X + about.KoFiButton.ActualWidth - about.ActualWidth) <= 1 &&
                versionBottom <= badge.Y && badge.Y + about.KoFiButton.ActualHeight <= authorTop);
            var gitHubTop = about.GitHubText.TranslatePoint(new System.Windows.Point(), about).Y;
            check("The official GitHub link is under Ko-fi and above the author", about.GitHubCaption.Text == "official GitHub page" &&
                AutomationProperties.GetName(about.GitHubLink) == "official GitHub page" &&
                gitHubTop >= badge.Y + about.KoFiButton.ActualHeight && gitHubTop + about.GitHubText.ActualHeight <= authorTop);
            if (!connected)
            {
                Capture(about, root, "about");
                Invoke(about.CloseButton);
            }
            else
            {
                feed.Draft = draft;
                var game = controller.Games!.Current;
                var previous = opened.Count;
                bool Retained() => game != null && ReferenceEquals(controller.Games.Current, game) &&
                    controller.LauncherConnected && feed.Draft == draft && gameplay.UserCalls == 0 && form.Visible;

                await Until(() => Native.GetForegroundWindow() == form.Handle && about.CloseButton.IsKeyboardFocused);
                check("Opening About keeps focus on Close and preserves the attached game", Retained());
                SendKeys.SendWait("+{TAB}");
                await Until(() => about.GitHubLink.IsKeyboardFocused);
                SendKeys.SendWait("{ENTER}");
                await Until(() => opened.Count == previous + 1);
                check("Enter opens the public GitHub repository and retains keyboard focus and the attached game", opened[^1] == gitHubPage &&
                    about.GitHubLink.IsKeyboardFocused && Retained());
                SendKeys.SendWait("+{TAB}");
                await Until(() => about.KoFiButton.IsKeyboardFocused);
                Capture(about, root, "about-kofi-focus");
                SendKeys.SendWait("{ENTER}");
                await Until(() => opened.Count == previous + 2);
                check("Enter requests the Hoodwin Ko-fi page and preserves the attached game and draft", opened[^1] == supportPage && Retained());
                SendKeys.SendWait(" ");
                await Until(() => opened.Count == previous + 3);
                check("Space requests the same Ko-fi page and preserves the attached game and draft", opened[^1] == supportPage && Retained());
                await ClickPreferenceAsync(form, about.KoFiButton);
                check("Click requests the same Ko-fi page and preserves the attached game and draft",
                    opened.Count == previous + 4 && opened[^1] == supportPage && Retained());
                var cleared = await ClickProjectLinkAndReturnAsync(form, about.GitHubText, () => about.Surface.IsKeyboardFocused);
                check("Mouse activation opens the public GitHub repository and clears link focus and highlight before returning",
                    opened[^1] == gitHubPage && cleared && !about.GitHubLink.IsKeyboardFocused &&
                    about.GitHubLink.Foreground.ToString() == "#FFDDB38F" && Retained());
                SendKeys.SendWait("{ESC}");
            }
            await Until(() => form.IsDisposed);
            check("About returns to the launcher with the same selection and connection", run.Window.Visible &&
                Native.GetForegroundWindow() == run.Window.Handle && Equals(view.Conversation.SelectedItem, before) && controller.LauncherConnected == connected);
            if (connected) check("Closing About preserves the draft", feed.Draft == draft);
        }
        await CheckAboutPlacementAsync(run, check);
        Native.SetForegroundWindow(run.Window.Handle);
        if (Native.GetForegroundWindow() != run.Window.Handle)
        {
            run.Window.Location = Screen.FromControl(run.Window).WorkingArea.Location;
            run.Window.TopMost = true;
            try { await ClickPreferenceAsync(run.Window, view.Fox); }
            finally { run.Window.TopMost = false; }
        }
        await ClickPreferenceAsync(run.Window, view.Gear);
        await Until(() => view.GearMenu.IsOpen);
#if HOODWIN_RELEASE_UPDATES
        object[] actions = ["Preferences", "About", "Check for updates", typeof(Separator), "Sign Out", typeof(Separator), "Exit"];
        var aboveSignOut = view.UpdateItem;
#else
        object[] actions = ["Preferences", "About", typeof(Separator), "Sign Out", typeof(Separator), "Exit"];
        var aboveSignOut = view.AboutItem;
#endif
        check("Gear shows the ordered actions and isolates disabled Sign Out with two separators", !view.SignOutItem.IsEnabled &&
            view.GearMenu.Items.Cast<object>().Select(item => item is MenuItem command ? command.Header : item.GetType()).SequenceEqual(actions));
        static Border MenuRow(MenuItem item) => (Border)item.Template.FindName("Row", item);
        var oldPointer = System.Windows.Forms.Cursor.Position;
        try
        {
            var target = view.AboutItem.PointToScreen(new System.Windows.Point(12, 8));
            System.Windows.Forms.Cursor.Position = new((int)target.X, (int)target.Y);
            await Until(() => view.AboutItem.IsMouseOver && view.AboutItem.IsHighlighted);
            var row = MenuRow(view.AboutItem);
            check("Mouse hover uses a graphite highlight and disabled Sign Out has muted text",
                row.Background.ToString() == "#FF444A55" && row.BorderBrush.ToString() == "#00FFFFFF" &&
                view.SignOutItem.Foreground.ToString() == "#FF9296A0");
            Capture(view.GearMenu, root, "menu-hover");
        }
        finally { System.Windows.Forms.Cursor.Position = oldPointer; }
        view.PreferencesItem.Focus();
        MenuKey("{DOWN}");
        await Until(() => view.AboutItem.IsKeyboardFocused);
        Capture(view.GearMenu, root, "menu-keyboard");
        MenuKey("{ENTER}");
        await Until(() => run.Window.OwnedForms.OfType<AboutForm>().Any());
        await CloseAboutAsync(false);
        var startupValue = view.Startup.IsChecked;
        var focusMovedBeforeBrowser = await ClickProjectLinkAndReturnAsync(run.Window, view.KoFiFooter, () => view.Page.IsKeyboardFocused);
        check("Mouse activation clears the link focus before opening Ko-fi and keeps its normal color on return",
            focusMovedBeforeBrowser && !view.KoFiLink.IsKeyboardFocused && view.KoFiLink.Foreground.ToString() == "#FFDDB38F");
        check("The launcher Ko-fi link opens the same destination before sign-in",
            opened.Count == 1 && opened[0] == supportPage && !web.SignInVisible && !controller.LauncherConnected &&
            view.Startup.IsChecked == startupValue && AutomationProperties.GetName(view.KoFiLink) == "Buy Hoodwin a coffee on Ko-fi");
#if HOODWIN_RELEASE_UPDATES
        await CheckUpdatesAsync(run, root, check);
#endif

        async Task LoginAsync()
        {
            Invoke(view.Primary);
            await Until(() => web.SignInVisible);
            web.State = "signedIn";
            await controller.MonitorAsync();
            await Until(() => view.SignOutItem.IsEnabled);
        }
        await LoginAsync();
        view.Conversation.SelectedItem = controller.PickerChats.Single();
        Capture(view, root, "launcher-ko-fi");
        var pointerBeforeHover = Cursor.Position;
        try
        {
            var linkText = view.KoFiFooter.PointToScreen(new System.Windows.Point(view.KoFiFooter.ActualWidth - 8,
                view.KoFiFooter.ActualHeight / 2));
            Cursor.Position = new((int)linkText.X, (int)linkText.Y);
            await Until(() => view.KoFiLink.IsMouseOver);
            check("Hover underlines only the Ko-fi caption", KoFiCaptionUnderlined());
            Capture(view, root, "launcher-ko-fi-hover");
        }
        finally { Cursor.Position = pointerBeforeHover; }
        Toggle(view.NewChat);
        await ClickPreferenceAsync(run.Window, view.Gear);
        await Until(() => view.GearMenu.IsOpen);
        aboveSignOut.Focus();
        MenuKey("{DOWN}");
        await Until(() => view.SignOutItem.IsKeyboardFocused);
        Capture(view.GearMenu, root, "menu-sign-out");
        MenuKey("{DOWN}");
        await Until(() => view.ExitItem.IsKeyboardFocused);
        MenuKey("{UP}");
        await Until(() => view.SignOutItem.IsKeyboardFocused);
        MenuKey("{UP}");
        await Until(() => aboveSignOut.IsKeyboardFocused);
        check("Keyboard navigation skips both separators in both directions", view.GearMenu.IsOpen && web.SignOutCalls == 0);
        check("Arrow navigation keeps the orange keyboard focus outline", MenuRow(aboveSignOut).BorderBrush.ToString() == "#FFFF9D43");
        var separators = view.GearMenu.Items.OfType<Separator>().ToArray();
        System.Drawing.Point MoveMenuPointer(FrameworkElement element)
        {
            var target = element.PointToScreen(new System.Windows.Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var position = new System.Drawing.Point((int)target.X, (int)target.Y);
            Cursor.Position = position;
            return position;
        }
        var pointerBeforeSeparators = Cursor.Position;
        try
        {
            foreach (var (separator, item) in separators.Zip(new[] { aboveSignOut, view.SignOutItem }))
            {
                MoveMenuPointer(item);
                await Until(() => item.IsMouseOver && item.IsHighlighted);
                var separatorPoint = MoveMenuPointer(separator);
                await Until(() => Cursor.Position == separatorPoint && view.GearMenu.IsMouseOver && !item.IsMouseOver);
                check("Moving from " + item.Header + " to a separator leaves every menu outline clear",
                    view.GearMenu.Items.OfType<MenuItem>().All(command => MenuRow(command).BorderBrush.ToString() == "#00FFFFFF"));
            }
            Capture(view.GearMenu, root, "menu-separator-hover");
            MenuKey("{DOWN}");
            await Until(() => view.ExitItem.IsKeyboardFocused);
            check("The next arrow key restores a visible outline after hovering a separator",
                MenuRow(view.ExitItem).BorderBrush.ToString() == "#FFFF9D43");
        }
        finally { Cursor.Position = pointerBeforeSeparators; }
        MenuKey("{ESC}");
        await Until(() => !view.GearMenu.IsOpen);
        await ClickPreferenceAsync(run.Window, view.Gear);
        await Until(() => view.GearMenu.IsOpen);
        await ClickPreferenceAsync(run.Window, view.Fox);
        check("Escape and an outside click dismiss the gear and retain the staged chat", !view.GearMenu.IsOpen && view.NewChat.IsChecked == true);

        bool Locked() => !view.Provider.IsEnabled && !view.Conversation.IsEnabled && !view.Manual.IsEnabled &&
            !view.NewChat.IsEnabled && !view.Primary.IsEnabled && !view.SignOutItem.IsEnabled && !controller.CanAttach;
        Task SignedOut() => Until(() => controller.PickerSignInRequired && !controller.SigningOut && view.Primary.IsEnabled);
        var pendingLogout = new TaskCompletionSource();
        web.BeforeSignOut = () => pendingLogout.Task;
        web.Delay = new();
        web.Reading = false;
        var oldPoll = controller.MonitorAsync();
        await Until(() => web.Reading);
        var pickersBeforeLogout = pickerCount;
        Choose(view.SignOutItem);
        check("Sign Out before FOX IT! immediately locks settings, chat and duplicate actions", Locked() && controller.SigningOut &&
            !view.Provider.Focus() && !view.Conversation.Focus() && connection.Requests.Count == 0);
        Choose(view.SignOutItem);
        web.Delay.SetResult();
        await oldPoll;
        web.Delay = null;
        await Until(() => web.SignOutCalls == 1);
        check("A late signed-in poll cannot restore chat editing during logout", Locked() && !controller.PickerReady);
        web.ReleaseGate = new();
        pendingLogout.SetResult();
        await SignedOut();
        check("ChatGPT Sign Out reuses the already open picker after draining its poll", pickerCount == pickersBeforeLogout);
        check("Direct sign-out discards the draft and preserves the other provider and saved chat", web.SignOutCalls == 1 &&
            view.NewChat.IsChecked == false && view.Provider.IsEnabled && view.Conversation.SelectedItem == null &&
            store.Load().LauncherChoice(OpenClawProvider.Id) == other && store.Load().ConversationId == Saved);
        view.Provider.SelectedIndex = 1;
        await Until(() => controller.PickerReady && view.SignOutItem.IsEnabled);
        check("Confirmed ChatGPT logout unlocks the launcher and another provider during browser cleanup",
            !web.ReleaseGate.Task.IsCompleted && controller.PickerScope.ProviderId == OpenClawProvider.Id);
        view.Provider.SelectedIndex = 0;
        await Task.Yield();
        check("The next ChatGPT picker waits for the retiring browser", pickerCount == pickersBeforeLogout);
        web.ReleaseGate.SetResult();
        web.ReleaseGate = null;
        await SignedOut();
        await LoginAsync();
        view.Conversation.SelectedItem = controller.PickerChats.Single();
        Invoke(view.Primary);
        await Until(() => Equals(view.Primary.Content, "Disconnect"));
        await controller.AttachAsync(run.Processes.Process);
        run.Window.OpenLauncher();
        run.Window.Location = Screen.FromControl(run.Window).WorkingArea.Location;
        Choose(view.AboutItem);
        await CloseAboutAsync(true);
        var attached = controller.Games!.Current;
        var previousOpens = opened.Count;
        view.Startup.Focus();
        await Until(() => view.Startup.IsKeyboardFocused);
        MenuKey("{TAB}");
        await Until(() => view.KoFiLink.IsKeyboardFocused);
        check("Keyboard focus underlines only the Ko-fi caption", KoFiCaptionUnderlined());
        Capture(view, root, "launcher-ko-fi-focus");
        MenuKey("{ENTER}");
        await Until(() => opened.Count == previousOpens + 1);
        check("Keyboard activation retains the visible link focus", view.KoFiLink.IsKeyboardFocused && KoFiCaptionUnderlined());
        check("The launcher Ko-fi link follows Startup in tab order and Enter preserves the attached game and draft",
            opened[^1] == supportPage && attached != null && ReferenceEquals(controller.Games.Current, attached) &&
            controller.LauncherConnected && feed.Draft == draft && gameplay.UserCalls == 0 && view.Startup.IsChecked == startupValue);
        feed.Draft = string.Empty;
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        gameplay.OnRelease = async () =>
        {
            gameplay.OnRelease = null;
            entered.SetResult();
            await release.Task;
            throw new IOException("Synthetic Disconnect failure");
        };
        var errors = new List<string>();
        controller.Changed += Watch;
        void Watch() { if (view.Status.Text.Contains("Synthetic Disconnect failure")) errors.Add(view.Status.Text); }
        pendingLogout = new();
        gameplay.DelayedUser = new();
        var sending = controller.SendTextAsync("Synthetic in-flight request");
        await Until(() => gameplay.UserCalls == 1);
        check("An in-flight ordinary request preserves the enabled Disconnect and Sign Out actions",
            Equals(view.Primary.Content, "Disconnect") && view.Primary.IsEnabled && view.SignOutItem.IsEnabled);
        Choose(view.SignOutItem);
        gameplay.DelayedUser.SetResult(true);
        await sending;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        check("Connected sign-out waits for Disconnect with provider and chat locked", Locked() && web.SignOutCalls == 1);
        release.SetResult();
        await Until(() => web.SignOutCalls == 2);
        check("Failed Disconnect continues into account logout with the controls still locked", Locked());
        pendingLogout.SetResult();
        await SignedOut();
        controller.Changed -= Watch;
        check("Silent Disconnect failure ends at Sign in with retained history and no tray error", errors.Count == 0 &&
            run.Attention.Count == 0 && !controller.CanAttach && !controller.LauncherConnected && !view.SignOutItem.IsEnabled &&
            !view.Conversation.IsEnabled && view.Provider.IsEnabled && (await feed.Archive.RestoreAsync(5, 0)).Any(t => t.Id == "fixture-history") &&
            gameplay.UserCalls == 1);

        await LoginAsync();
        check("Signing back into ChatGPT asks for a chat before FOX IT!", view.Conversation.SelectedItem == null &&
            !view.Primary.IsEnabled && view.Status.Text == ReadyWithoutChat);
        Toggle(view.NewChat);
        check("Staging a new ChatGPT chat clears the selection prompt", view.Primary.IsEnabled && view.Status.Text == "Ready to connect");
        Toggle(view.NewChat);
        view.Conversation.SelectedItem = controller.PickerChats.Single();
        check("Selecting an existing ChatGPT chat clears the selection prompt", view.Primary.IsEnabled && view.Status.Text == "Ready to connect");
        Invoke(view.Primary);
        await Until(() => Equals(view.Primary.Content, "Disconnect"));
        run.Window.OpenLauncher();
        bool threw = false;
        void FailDisconnectCompletion()
        {
            if (!controller.SigningOut || !controller.CanReconnect || controller.State != ConnectionState.Disconnected || threw) return;
            threw = true;
            throw new IOException("Synthetic Disconnect completion exception");
        }
        controller.Changed += FailDisconnectCompletion;
        Choose(view.SignOutItem);
        await SignedOut();
        controller.Changed -= FailDisconnectCompletion;
        check("An exception from Disconnect completion still logs out once", threw && web.SignOutCalls == 3 && run.Attention.Count == 0);
        await LoginAsync();
        view.Conversation.SelectedItem = controller.PickerChats.Single();
        Invoke(view.Primary);
        await Until(() => Equals(view.Primary.Content, "Disconnect"));
        await run.DisconnectAsync();
        await Until(() => view.SignOutItem.IsEnabled);
        check("ChatGPT Sign Out is available after ordinary Disconnect", view.SignOutItem.IsEnabled);
        web.BeforeSignOut = () => Task.FromException(new IOException("Synthetic account sign-out failure"));
        Choose(view.SignOutItem);
        await Until(() => view.Provider.IsEnabled && view.SignOutItem.IsEnabled && view.Status.Text.Contains("Synthetic account sign-out failure"));
        web.BeforeSignOut = null;
        Choose(view.SignOutItem);
        await SignedOut();
        check("A failed provider logout permits retry", web.SignOutCalls == 5 && web.State == "signIn");
        await LoginAsync();
        view.Conversation.SelectedItem = controller.PickerChats.Single();
        Invoke(view.Primary);
        await Until(() => Equals(view.Primary.Content, "Disconnect"));
        run.Window.OpenLauncher();
        await controller.AttachAsync(run.Processes.Process);
        gameplay.DelayedUser = new();
        var interrupted = controller.SendTextAsync("Synthetic interrupted receipt");
        await Until(() => gameplay.UserCalls == 2 && feed.Pending != null);
        using (var held = File.Open(TestProfile.Create(root).UserJournal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Choose(view.SignOutItem);
            gameplay.DelayedUser.SetException(new IOException("Interrupted test transport"));
            await interrupted;
            await SignedOut();
            view.Provider.SelectedIndex = 1;
            await Until(() => controller.PickerReady && view.Provider.IsEnabled);
            view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == "global");
            check("A partial recovery write preserves the receipt, permits switching accounts and blocks new sends",
                feed.Pending != null && controller.LastRecoveryRecord != null && view.SignOutItem.IsEnabled &&
                view.Conversation.IsEnabled && !view.Primary.IsEnabled && gateway.Count("chat.send") == 0);
        }
        await controller.StopWaitingAsync();
        run.Window.Close();
        check("Closing the main window hides it without invoking Exit", !run.Window.Visible && run.ExitRequests == 0);
        run.Window.OpenLauncher();
        Choose(view.ExitItem);
        check("Gear Exit invokes the application's orderly shutdown action once", run.ExitRequests == 1);
        await controller.PrepareExitAsync();
    }
}
