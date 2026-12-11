using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

internal static partial class LauncherChecks
{
    const string Saved = "87654321-1234-1234-1234-123456789abc";
    const string Created = "12345678-1234-1234-1234-123456789abc";
    const string ReadyWithoutChat = "Ready to connect. Select a chat to continue.";

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var root = Path.Combine(directory, "launcher");
        Directory.CreateDirectory(root);
        using var gateway = new HermesFixture(false);
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = Saved, ConversationTitle = "Remembered conversation", LastHermesUrl = gateway.Url.AbsoluteUri });
        var connection = new LifecycleSelfTest.FakeBrowser();
        var gameplay = new LifecycleSelfTest.FakeBrowser();
        var login = new LoginBrowser();
        var providers = new ProviderCatalog(new ChatGptProvider(connection, gameplay, () => login),
            new CodexProvider(new CodexCli(), root), new HermesProvider(new HermesAccess(root, gateway.Handler())), new OpenClawProvider(new(root)));
        var services = new ServiceCoordinator(providers, Path.Combine(root, "service.json"));
        var processes = new Stage3SelfTest.FakeProcesses();
        var games = new GameSessions(processes, Path.Combine(root, "games.json"));
        var feed = new UserConversation(providers, TestProfile.Create(root));
        using var controller = new SetupController(providers, store, services, games, feed);
        using var windowShortcuts = new OverlayHotkeys();
        using var window = new LauncherForm(controller, () => { }, hotkeys: windowShortcuts);
        window.Show();
        var view = (LauncherView)window.Controls.OfType<ElementHost>().Single().Child;
        await controller.StartAsync(browseOnly: true);
        await Until(() => window.MinimumSize.Width > 0);
        window.Size = new System.Drawing.Size(390, 400);
        Capture(view, root, "signed-out");
        check("ChatGPT card requests authentication", view.CardState.Text == "Authentication required");
        check("launcher: the native minimum keeps the entire signed-out page visible", window.Size == window.MinimumSize &&
            LauncherFits(view, view) && (window.Height == Screen.FromControl(window).WorkingArea.Height ||
            view.Page.ActualHeight <= view.ActualHeight + 1));
        var signedOutMinimum = window.MinimumSize.Height;
        var primaryTop = view.Primary.TranslatePoint(new System.Windows.Point(), view).Y;
        view.Provider.Focus();
        bool keyboardFocus = view.Provider.IsKeyboardFocusWithin &&
            view.Provider.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        check("launcher: keyboard focus skips locked choices and reaches Sign in", keyboardFocus && view.Primary.IsKeyboardFocusWithin);
        check("launcher: signed out state locks destinations and offers one Sign in action", view.Primary.Content.Equals("Sign in") &&
            view.Status.Text == "Sign in required" && view.Primary.IsEnabled && !view.NewChat.IsEnabled && !view.Conversation.IsEnabled &&
            !controller.CanAttach && controller.CanEditDestination && connection.Requests.Count == 0);

        view.Provider.IsDropDownOpen = true;
        await Task.Delay(60);
        var popup = (Popup)view.Provider.Template.FindName("PART_Popup", view.Provider);
        Capture((FrameworkElement)popup.Child, root, "provider-list");
        check("launcher: all four published icons are visible in the open selector", view.Provider.Items.Count == 4 &&
            view.Provider.Items.Cast<ProviderRow>().All(row => Visuals<System.Windows.Controls.Image>((FrameworkElement)view.Provider.ItemContainerGenerator.ContainerFromItem(row))
                .Any(image => image.Source == row.Icon)));
        view.Provider.IsDropDownOpen = false;
        foreach (var row in view.Provider.Items.Cast<ProviderRow>())
        {
            // Exercise the real control template in its collapsed disabled state, without opening a transport.
            var sample = new System.Windows.Controls.ComboBox { Width = 260, Style = view.Provider.Style,
                ItemTemplate = view.Provider.ItemTemplate, ItemsSource = view.Provider.ItemsSource, SelectedItem = row, IsEnabled = false };
            sample.Measure(new System.Windows.Size(260, 45)); sample.Arrange(new Rect(0, 0, 260, 45)); sample.UpdateLayout();
            check("launcher: disabled selector retains the publisher icon for " + row.Name, Visuals<System.Windows.Controls.Image>(sample).Any(i => i.Source == row.Icon));
        }
        Invoke(view.Primary);
        await Until(() => controller.SigningIn);
        check("ChatGPT card follows sign-in progress", view.CardState.Text == "Signing in…");
        check("launcher: authentication keeps its label, locks provider selection and opens one WebView", !view.Provider.IsEnabled &&
            !view.Primary.IsEnabled && view.Primary.Content.Equals("Sign in") && login.OpenCount == 1 && login.SignInVisible);
        login.Error = string.Join(" ", Enumerable.Repeat("The sign-in page failed to load. Reopen the local sign-in window to try again.", 8));
        await controller.MonitorAsync();
        check("launcher: reported sign-in error closes WebView and enables retry with the reason", !login.SignInVisible &&
            view.Status.Text.Contains(login.Error) && view.Primary.IsEnabled);
        await Until(() => window.MinimumSize.Height > signedOutMinimum || window.Height == Screen.FromControl(window).WorkingArea.Height);
        window.Size = window.MinimumSize;
        Capture(view, root, "minimum-error");
        check("launcher: a multiline error raises the minimum or fits the monitor, with the footer visible", LauncherFits(view, view));
        login.Error = null;
        Invoke(view.Primary);
        await Until(() => controller.SigningIn);
        login.State = "signedIn";
        login.PageAt = path => path == "/c/" + Saved ? new("signedIn", [], path) : null;
        await controller.MonitorAsync();
        check("launcher: successful sign-in with empty sidebar enables remembered chat, URL and new chat", !login.SignInVisible &&
            view.Conversation.IsEnabled && view.Conversation.SelectedItem is ChatChoice { Id: Saved } && view.NewChat.IsEnabled && view.Primary.IsEnabled);
        Capture(view, root, "ready");
        check("ChatGPT card confirms access before connecting", view.CardState.Text == "Signed in");
        OverlayPaletteChecks.CompareLauncherFill(view.Primary, check);
        var readySignal = view.Signal.Fill;
        var actionFill = view.Primary.Background;
        var actionBorder = view.Primary.BorderBrush;
        check("launcher: Sign in and FOX IT! occupy the same position", Math.Abs(view.Primary.TranslatePoint(new System.Windows.Point(), view).Y - primaryTop) < 1);
        view.Conversation.SelectedIndex = view.Conversation.Items.Count - 1;
        view.Manual.Text = "not a chat";
        check("launcher: an invalid manual ID disables confirmation and asks for a chat",
            !view.Primary.IsEnabled && view.Status.Text == ReadyWithoutChat);
        view.Manual.Text = "https://chatgpt.com/c/" + Saved;
        Toggle(view.NewChat);
        check("launcher: staging creation does not change settings or send", !view.Conversation.IsEnabled && !view.Manual.IsEnabled &&
            store.Load().ConversationId == Saved && !store.Load().NewChatPending && !connection.Requests.Any());
        Toggle(view.NewChat);
        check("launcher: unstaging restores valid manual input and the ready status", view.Manual.IsEnabled &&
            view.Manual.Text.EndsWith(Saved) && view.Primary.IsEnabled && view.Status.Text == "Ready to connect");
        Toggle(view.NewChat);
        using (var restarted = ControllerFixture.Create(new LifecycleSelfTest.FakeBrowser(), store,
            picker: () => new LoginBrowser { State = "signedIn", PageAt = login.PageAt }))
        using (var restoredShortcuts = new OverlayHotkeys())
        using (var restored = new LauncherForm(restarted, () => { }, hotkeys: restoredShortcuts))
        {
            restored.Show();
            await restarted.StartAsync(browseOnly: true);
            var restoredView = (LauncherView)restored.Controls.OfType<ElementHost>().Single().Child;
            check("launcher: reopening from saved selection starts with new-chat off", restoredView.NewChat.IsChecked == false &&
                restoredView.Manual.IsEnabled && restoredView.Manual.Text == "https://chatgpt.com/c/" + Saved);
        }

        connection.PageGate = new();
        Invoke(view.Primary);
        await Until(() => controller.BackgroundHandshake);
        check("launcher: while verifying access the Cancel action locks destination controls and Attach", view.Primary.Content.Equals("Cancel") &&
            !view.Provider.IsEnabled && !view.Conversation.IsEnabled && !view.NewChat.IsEnabled && view.Startup.IsEnabled && !controller.CanAttach);
        var labels = new List<string>();
        var content = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
            System.Windows.Controls.ContentControl.ContentProperty, view.Primary.GetType());
        void RecordLabel(object? sender, EventArgs args) => labels.Add((string)view.Primary.Content);
        content.AddValueChanged(view.Primary, RecordLabel);
        bool ReadyAfterCancel() => labels.SequenceEqual(["FOX IT!"]) && view.Primary.IsEnabled &&
            view.Status.Text == "Ready to connect" && view.Signal.Fill == readySignal;
        login.Delay = new();
        login.Reading = false;
        Invoke(view.Primary);
        await Until(() => login.Reading);
        check("launcher: Cancel retains sign-in during a delayed picker refresh",
            labels.SequenceEqual(["FOX IT!"]) && !view.Primary.IsEnabled && view.CardState.Text == "Signed in" &&
            view.Status.Text == "Checking authorization…");
        login.Delay.SetResult();
        await Until(() => !controller.ConnectingFromLauncher && controller.PickerReady);
        login.Delay = null;
        check("launcher: cancellation before creation restores the ready status without a Sign in transition", ReadyAfterCancel());
        check("launcher: cancel before creation preserves previous chat and sends nothing", connection.Requests.Count == 0 && store.Load().ConversationId == Saved);
        connection.PageGate = null;
        connection.IntroductionGate = new();
        Invoke(view.Primary);
        await Until(() => services.Pending is { Kind: "introduction", MayHaveSent: true });
        labels.Clear();
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection);
        check("launcher: cancellation waits for in-flight creation with FOX IT! disabled", controller.ConnectingFromLauncher &&
            view.Primary.Content.Equals("FOX IT!") && view.Status.Text == "Cancelling connection…" && !view.Primary.IsEnabled && !controller.CanAttach);
        connection.IntroductionGate.SetResult(true);
        await Until(() => !controller.ConnectingFromLauncher && controller.PickerReady);
        check("launcher: one introduction and no handshake after cancellation, created chat selected", connection.Requests.Select(r => r.Kind).SequenceEqual(["introduction"]) &&
            controller.State == ConnectionState.Disconnected && view.NewChat.IsChecked == false && view.Conversation.SelectedItem is ChatChoice { Id: Created } && store.Load().ConversationId == Created);
        check("launcher: cancellation with a confirmed new chat restores the ready status without a Sign in transition", ReadyAfterCancel());

        connection.HandshakeGate = new();
        Invoke(view.Primary);
        await Until(() => services.Pending?.Kind == "connection");
        check("ChatGPT card waits for the handshake identity", view.CardState.Text == "Connecting");
        check("launcher: confirmed conversation allows Attach with main window open and handshake delayed", window.Visible && controller.CanAttach);
        var attach = controller.AttachAsync(processes.Process);
        await Until(() => controller.CanSend);
        await controller.SendTextAsync("Queue only for this fixture");
        labels.Clear();
        Invoke(view.Primary);
        await Until(() => !controller.ConnectingFromLauncher && controller.PickerReady);
        await attach;
        check("launcher: handshake cancellation restores the ready status without a Sign in transition", ReadyAfterCancel());
        Capture(view, root, "ready-after-cancel");
        check("launcher: cancelling handshake retires unsent turn and game, sends no duplicate creation", gameplay.UserCalls == 0 &&
            !controller.HasQueuedMessage && games.Current == null && !controller.CanAttach && connection.Requests.Count == 2 && !controller.LauncherConnected);
        connection.HandshakeGate = null;
        Invoke(view.Primary);
        await Until(() => view.Primary.Content.Equals("Disconnect"));
        Capture(view, root, "connected");
        check("ChatGPT card shows the verified chat name", view.CardState.Text == "Assistant · Fixture");
        check("launcher: Disconnect uses the FOX IT! orange gradient, border and white text",
            view.Primary.Background == actionFill && view.Primary.BorderBrush == actionBorder &&
            actionFill is LinearGradientBrush gradient && gradient.GradientStops.Select(stop => stop.Color)
                .SequenceEqual([System.Windows.Media.Color.FromRgb(255, 151, 34), System.Windows.Media.Color.FromRgb(250, 113, 19)]) &&
            view.Primary.Foreground is SolidColorBrush foreground && foreground.Color == Colors.White);
        check("launcher: reconnect reuses chat, names provider and locks destination until Disconnect", view.Status.Text == "Connected to ChatGPT" &&
            !view.Provider.IsEnabled && !view.Manual.IsEnabled && !view.NewChat.IsEnabled && connection.Requests.Count(r => r.Kind == "introduction") == 1);
        login.Delay = new();
        login.Reading = false;
        labels.Clear();
        bool switchedDuringCleanup = false;
        void ObserveDisconnect()
        {
            if (controller.State == ConnectionState.Checking && controller.Message == "Disconnecting…")
                switchedDuringCleanup = view.Primary.Content.Equals("FOX IT!") && !view.Primary.IsEnabled && !view.Provider.IsEnabled;
        }
        controller.Changed += ObserveDisconnect;
        try
        {
            Invoke(view.Primary);
            await Until(() => login.Reading);
            check("launcher: pressing Disconnect switches to FOX IT! before transport cleanup finishes", switchedDuringCleanup);
            check("launcher: disconnect immediately offers FOX IT! while the authorized picker reloads",
                labels.SequenceEqual(["FOX IT!"]) && !view.Primary.IsEnabled && view.CardState.Text == "Signed in" &&
                view.Conversation.SelectedItem is ChatChoice { Id: Created } && !view.Conversation.IsEnabled && view.Provider.IsEnabled);
            check("launcher: the status shows the pending authorization check while the picker reloads",
                view.Status.Text == "Checking authorization…" && view.Signal.Fill != readySignal);
            login.Delay.SetResult();
            await Until(() => controller.PickerReady && view.Primary.IsEnabled);
            check("launcher: disconnect goes directly to enabled FOX IT! without asking for sign-in",
                labels.SequenceEqual(["FOX IT!"]) && view.Conversation.IsEnabled && controller.State == ConnectionState.Disconnected);
            check("launcher: completed disconnect restores the initial ready status and indicator",
                view.Status.Text == "Ready to connect" && view.Signal.Fill == readySignal);
            Capture(view, root, "ready-after-disconnect");
        }
        finally
        {
            controller.Changed -= ObserveDisconnect;
            content.RemoveValueChanged(view.Primary, RecordLabel);
            login.Delay = null;
        }
        Toggle(view.NewChat);
        connection.RefuseCreation = "The fixture rejected the introduction.";
        Invoke(view.Primary);
        await Until(() => view.Status.Text.Contains("Chat creation failed.") && controller.PickerReady);
        check("launcher: a definite creation failure retains the previous chat and reports the reason", view.Status.Text.Contains(connection.RefuseCreation) &&
            store.Load().ConversationId == Created && connection.Requests.Count(r => r.Kind == "introduction") == 1);
        connection.RefuseCreation = null;
        connection.IntroductionGate = new();
        Invoke(view.Primary);
        await Until(() => services.Pending is { Kind: "introduction", MayHaveSent: true });
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection);
        connection.IntroductionGate.SetException(new IOException("Lost contact with fixture provider."));
        await Until(() => !controller.ConnectingFromLauncher && controller.PickerReady);
        check("launcher: losing contact after creation dispatch reports uncertainty and never repeats", view.Status.Text.Contains("could not be confirmed") &&
            connection.Requests.Count(r => r.Kind == "introduction") == 2 && store.Load().ConversationId == Created && !controller.LauncherConnected);
        Toggle(view.NewChat);
        connection.Unavailable = true;
        Invoke(view.Primary);
        await Until(() => controller.State == ConnectionState.Unavailable && controller.PickerReady);
        check("launcher: inaccessible chat has an actionable recovery and no handshake", view.Status.Text.Contains("accessible conversation") &&
            view.Conversation.IsEnabled && connection.Requests.Count(r => r.Kind == "connection") == 2 && !controller.CanAttach);
        connection.Unavailable = false;
        login.Delay = new();
        var slow = controller.BrowseAsync(ChatGptProvider.SignedInAccount);
        await Until(() => login.Reading);
        view.Provider.SelectedItem = view.Provider.Items.Cast<ProviderRow>().Single(r => r.Name == "Hermes");
        login.State = "signIn";
        login.Delay.SetResult();
        await slow;
        await Until(() => controller.PickerUsesHermes && controller.PickerReady);
        check("Switching from ChatGPT to Hermes shows the new provider's access", view.CardState.Text == "Signed in");
        check("launcher: late signed-out response cannot disable authorized Hermes selection", view.NewChat.IsEnabled && !controller.PickerSignInRequired);
        view.Provider.SelectedIndex = 0;
        await Until(() => controller.PickerSignInRequired);
        check("launcher: returning to signed-out provider clears prior access", !view.Conversation.IsEnabled && !view.NewChat.IsEnabled && view.Primary.Content.Equals("Sign in"));
        gateway.RequireGrant = true;
        login.Delay = new(); login.Reading = false;
        login.State = "signedIn";
        var oldAuthorization = controller.MonitorAsync();
        await Until(() => login.Reading);
        view.Provider.SelectedItem = view.Provider.Items.Cast<ProviderRow>().Single(r => r.Name == "Hermes");
        login.Delay.SetResult();
        await oldAuthorization;
        await Until(() => controller.PickerUsesHermes && controller.PickerSignInRequired);
        check("launcher: late authorization cannot unlock a signed-out endpoint", !view.NewChat.IsEnabled && !view.Conversation.IsEnabled && !controller.PickerReady);
        login.Delay = null;
        login.Chats = [new(Saved, new string('W', 190))];
        view.Provider.SelectedIndex = 0;
        await Until(() => controller.PickerReady);
        view.Conversation.SelectedIndex = 0;
        check("launcher: choosing a different chat retires the earlier destination error", view.Status.Text == "Ready to connect");
        var host = window.Controls.OfType<ElementHost>().Single();
        host.Child = null;
        var scaledRoot = new System.Windows.Controls.Grid();
        scaledRoot.Children.Add(view);
        host.Child = scaledRoot;
        window.ClientSize = new System.Drawing.Size(600, 660);
        view.LayoutTransform = new ScaleTransform(1.5, 1.5);
        scaledRoot.UpdateLayout();
        Capture(scaledRoot, root, "narrow-scaled");
        check("launcher: a long chat at 150% layout scale fits without scrolling", LauncherFits(view, scaledRoot) && view.Primary.IsEnabled &&
            view.Conversation.SelectedItem is ChatChoice { Id: Saved });
        Invoke(view.Primary);
        await Until(() => view.Primary.Content.Equals("Disconnect"));
        login.State = "signIn";
        Invoke(view.Primary);
        await Until(() => controller.PickerSignInRequired && view.Primary.IsEnabled);
        check("launcher: an expired provider session discovered after disconnect offers Sign in",
            view.Primary.Content.Equals("Sign in") && view.Status.Text == "Sign in required" && !view.Conversation.IsEnabled);
        login.State = "signedIn";
        await controller.MonitorAsync();
        connection.PageGate = new();
        Invoke(view.Primary);
        await Until(() => controller.BackgroundHandshake);
        login.State = "signIn";
        Invoke(view.Primary);
        await Until(() => controller.PickerSignInRequired && view.Primary.IsEnabled);
        check("launcher: an expired provider session discovered after Cancel asks for sign-in",
            view.Primary.Content.Equals("Sign in") && view.Status.Text == "Sign in required" && !view.NewChat.IsEnabled);
        await controller.PrepareExitAsync();
    }

    static Task Until(Func<bool> done) => OpenClawChecks.Until(done);
    internal static LauncherView Content(LauncherForm window) =>
        (LauncherView)window.Controls.OfType<ElementHost>().Single().Child;
    internal static void Invoke(System.Windows.Controls.Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    internal static void Toggle(System.Windows.Controls.CheckBox box) =>
        ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();

    static bool LauncherFits(LauncherView view, FrameworkElement viewport)
    {
        viewport.UpdateLayout();
        var bounds = new Rect(viewport.RenderSize);
        bounds.Inflate(1, 1); // Allow layout rounding at fractional scale.
        FrameworkElement[] controls = [view.Page, view.Gear, view.Provider, view.CardState, view.CodexVersion, view.CodexAgent, view.CodexModels, view.CodexEfforts,
            view.CodexWorkspace, view.BrowseCli, view.GatewayUrl, view.TestGateway, view.GatewayAgents, view.GatewayLevels,
            view.Conversation, view.NewChat, view.AnotherFolder, view.Status, view.Recovery, view.Primary, view.Startup];
        foreach (var element in controls.Where(element => element.IsVisible))
        {
            var actual = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
            if (actual.Width > 0 && actual.Height > 0 && bounds.Contains(actual)) continue;
            Console.Error.WriteLine($"{element.Name} at {actual} falls outside launcher bounds {bounds}.");
            return false;
        }
        return view.CardState.IsVisible && !Visuals<System.Windows.Controls.Primitives.ScrollBar>(view).Any(bar => bar.IsVisible);
    }

    static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    static void Capture(FrameworkElement element, string directory, string name, double dpi = 96)
    {
        element.UpdateLayout();
        double scale = dpi / 96;
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * scale),
            (int)Math.Ceiling(element.ActualHeight * scale), dpi, dpi, PixelFormats.Pbgra32);
        image.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(directory, name + ".png"));
        png.Save(output);
    }

    sealed class LoginBrowser : ISetupBrowser, IIdleBrowser
    {
        public string State = "signIn";
        public string? Error;
        public ChatChoice[] Chats = [];
        public Func<string, PageSnapshot?>? PageAt;
        string path = "/";
        public bool SignInVisible { get; private set; }
        public int OpenCount;
        public bool Reading;
        public TaskCompletionSource? Delay;
        public int SignOutCalls;
        public Func<Task>? BeforeSignOut;
        public TaskCompletionSource? ReleaseGate;
        public Task ReleaseAsync(CancellationToken token) => ReleaseGate?.Task.WaitAsync(token) ?? Task.CompletedTask;
        public async Task SignOutAsync(CancellationToken token)
        {
            SignOutCalls++;
            if (BeforeSignOut != null) await BeforeSignOut();
            State = "signIn";
        }
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task NavigateAsync(string url, CancellationToken token)
        {
            path = new Uri(url).AbsolutePath;
            return Task.CompletedTask;
        }
        public async Task<PageSnapshot> ReadAsync(CancellationToken token)
        {
            if (Delay != null) { Reading = true; await Delay.Task; }
            if (Error != null) throw new IOException(Error);
            return PageAt?.Invoke(path) ?? new(State, Chats, "/");
        }
        public void ShowSignIn() { OpenCount++; SignInVisible = true; }
        public void HideSignIn() => SignInVisible = false;
        public void Dispose() => HideSignIn();
    }
}
