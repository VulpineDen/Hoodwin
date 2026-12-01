using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MenuItem = System.Windows.Controls.MenuItem;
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
    static readonly WpfBrush ActionFill = new LinearGradientBrush(System.Windows.Media.Color.FromRgb(255, 151, 34),
        System.Windows.Media.Color.FromRgb(250, 113, 19), new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
    readonly SetupController controller;
    readonly MenuItem signOut = new() { Header = "Sign Out" };
    bool rendering, restored, editingId, disconnecting;
    string? selectedId, notice, lastFailure;
    IReadOnlyList<ChatChoice>? listed;
    string? listedSavedId, listedSavedTitle;
    bool listedManual;

    internal LauncherView(SetupController controller, Action preferences, Action exit)
    {
        this.controller = controller;
        InitializeComponent();
        Fox.Source = Artwork("fox-header-main");
        Provider.ItemsSource = controller.Providers.Select(p => new ProviderRow(p, Artwork("provider-" + p.DefaultScope.ProviderId))).ToArray();
        Provider.SelectedIndex = 0;
        Provider.SelectionChanged += async (_, _) =>
        {
            if (rendering || !controller.CanEditDestination || Current == null) return;
            ResetChoice();
            await RunAsync(() => controller.BrowseAsync(controller.Settings.PickerStartScope(Current.DefaultScope)));
        };
        Conversation.SelectionChanged += (_, _) =>
        {
            if (rendering || !controller.CanEditDestination) return;
            if (Conversation.SelectedItem is ChatChoice choice)
            {
                editingId = choice == ManualEntry;
                if (!editingId) selectedId = choice.Id;
                notice = null;
                Render();
                if (editingId) Manual.Focus();
            }
        };
        Manual.TextChanged += (_, _) => { if (!rendering) { notice = null; Render(); } };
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
        Primary.Click += async (_, _) => await RunAsync(PrimaryAsync);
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
        var menu = new System.Windows.Controls.ContextMenu();
        var options = new MenuItem { Header = "Preferences" };
        options.Click += (_, _) => preferences();
        signOut.Click += async (_, _) => await RunAsync(async () => { await controller.SignOutHermesAsync(); await ResumeBrowsingAsync(); });
        var quit = new MenuItem { Header = "Exit" };
        quit.Click += (_, _) => exit();
        menu.Items.Add(options); menu.Items.Add(signOut); menu.Items.Add(quit);
        Gear.Click += (_, _) => { menu.PlacementTarget = Gear; menu.IsOpen = true; };
        controller.Changed += Render;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Render();
    }

    internal void Release()
    {
        controller.Changed -= Render;
        if (controller.Conversation != null) controller.Conversation.Changed -= Render;
    }

    void StageChanged(object sender, RoutedEventArgs args)
    {
        if (rendering) return;
        notice = null;
        Render();
    }

    static BitmapImage Artwork(string name)
    {
        using var stream = typeof(LauncherView).Assembly.GetManifestResourceStream("GameFox.Assets." + name + ".png")
            ?? throw new InvalidDataException("Missing launcher artwork: " + name);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit();
        image.Freeze();
        return image;
    }

    ITransportProvider? Current => (Provider.SelectedItem as ProviderRow)?.Transport;
    string Input => editingId ? Manual.Text : selectedId ?? "";
    bool Authorized => Current?.DefaultScope.ProviderId == controller.PickerScope.ProviderId && controller.PickerReady;
    bool Creating => NewChat.IsChecked == true;

    void ResetChoice()
    {
        rendering = true;
        NewChat.IsChecked = false;
        editingId = false;
        selectedId = Current?.DefaultScope.ProviderId == controller.Settings.Scope.ProviderId ? controller.Settings.ConversationId : null;
        Manual.Clear();
        listed = null;
        notice = null;
        rendering = false;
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
        await controller.BrowseAsync(controller.Settings.PickerStartScope(Current.DefaultScope));
    }

    async Task RecoverAsync(Task action)
    {
        await action;
        notice = controller.Message;
        await ResumeBrowsingAsync();
    }

    async Task PrimaryAsync()
    {
        if (controller.ConnectingFromLauncher) { controller.CancelConnectionAttempt(); return; }
        if (controller.LauncherConnected)
        {
            disconnecting = true;
            try { await controller.DisconnectAsync(); notice = controller.Message; }
            finally { disconnecting = false; }
            await ResumeBrowsingAsync();
            return;
        }
        if (!controller.CanEditDestination) return;
        notice = null;
        if (!Authorized)
        {
            if (controller.PickerFailed || !controller.ChatPickerOpen) await ResumeBrowsingAsync();
            if (controller.PickerSignInRequired || controller.PickerFailed && Current is ChatGptProvider)
                await controller.SignInToPickerAsync();
            return;
        }
        bool create = Creating;
        var created = await controller.ConnectFromLauncherAsync(create, Input);
        if (created != null || controller.LauncherConnected)
        {
            NewChat.IsChecked = false;
            editingId = false;
            selectedId = created ?? controller.Settings.ConversationId;
            listed = null;
        }
        if (!controller.LauncherConnected)
        {
            notice = controller.Message;
            await ResumeBrowsingAsync();
        }
    }

    void Render()
    {
        if (rendering) return;
        rendering = true;
        try
        {
            string? failure = controller.ConnectionNeedsAttention ? controller.Message : null;
            if (failure != lastFailure && failure != null) notice = failure;
            lastFailure = failure;
            if (!restored && controller.LauncherAvailable)
            {
                restored = true;
                Provider.SelectedItem = Provider.Items.Cast<ProviderRow>().FirstOrDefault(p => p.Transport.DefaultScope.ProviderId == controller.Settings.Scope.ProviderId);
                selectedId = controller.Settings.ConversationId;
            }
            string name = Current?.DisplayName ?? "ChatGPT";
            bool attempting = controller.ConnectingFromLauncher, connected = controller.LauncherConnected;
            bool locked = attempting || connected || disconnecting;
            bool edit = controller.CanEditDestination && !disconnecting;
            bool ready = Authorized && edit;
            bool signedIn = Authorized || locked;
            Provider.IsEnabled = edit;
            Startup.IsEnabled = restored;
            Startup.IsChecked = controller.Settings.ConnectOnStartup;
            bool manualAllowed = Current is ChatGptProvider;
            UpdateRows(manualAllowed, locked);
            Conversation.IsEnabled = ready && !Creating;
            Manual.Visibility = editingId && !Creating ? Visibility.Visible : Visibility.Collapsed;
            Manual.IsEnabled = Conversation.IsEnabled;
            NewChat.IsEnabled = ready;
            signOut.IsEnabled = ready && controller.CanSignOutHermes;
            Placeholder.Text = Conversation.SelectedItem != null ? "" : Creating ? "New chat" :
                signedIn ? "Choose a conversation" : "Sign in to choose a conversation";
            CardTitle.Text = signedIn ? name + " account" : "Connect your " + name + " account";
            CardBody.Text = signedIn ? (connected ? "This account is connected to the selected conversation." : "Choose an existing conversation or prepare a new chat for GameFox.") :
                "Sign in to access your existing conversations and create a new chat for GameFox.";
            CardState.Text = connected ? "Assistant · " + controller.AgentName : signedIn ? (attempting ? "Connecting" : "Signed in") :
                controller.SigningIn ? "Signing in…" : controller.PickerSignInRequired ? "Authentication required" :
                controller.PickerFailed ? "Access check failed" : "Checking access…";
            Primary.Content = attempting ? "Cancel" : connected || disconnecting ? "Disconnect" : ready ? "FOX IT!" : "Sign in";
            Primary.Background = connected || disconnecting ? (WpfBrush)FindResource("Surface") : ActionFill;
            Primary.BorderBrush = (WpfBrush)FindResource(connected || disconnecting ? "Edge" : "Orange");
            Primary.IsEnabled = attempting ? !controller.CancellingConnection : connected ? !disconnecting :
                edit && (ready ? Creating || controller.ParsePickerInput(Input) != null :
                    controller.PickerSignInRequired || controller.PickerFailed || !controller.ChatPickerOpen && controller.CanOpenChatPicker);
            Status.Text = StatusMessage(name, ready);
            Signal.Fill = connected || ready && (lastFailure == null || notice == null) ? WpfBrushes.LightGreen : (WpfBrush)FindResource("Orange");
            Stop.Visibility = !attempting && !disconnecting && controller.CanStopWaiting ? Visibility.Visible : Visibility.Collapsed;
            Discard.Visibility = !attempting && !disconnecting && controller.CanDiscardIdleImage ? Visibility.Visible : Visibility.Collapsed;
            Inspect.Visibility = !attempting && !disconnecting && Current is ChatGptProvider && controller.Settings.Scope == ChatGptProvider.SignedInAccount &&
                controller.CanOpenRecoveryBrowser ? Visibility.Visible : Visibility.Collapsed;
            Recovery.Visibility = Stop.Visibility == Visibility.Visible || Discard.Visibility == Visibility.Visible || Inspect.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { rendering = false; }
    }

    string StatusMessage(string name, bool ready)
    {
        if (controller.CancellingConnection) return "Cancelling connection…";
        if (controller.ConnectingFromLauncher || disconnecting) return controller.SettingsStatus;
        if (controller.LauncherConnected) return "Connected to " + name;
        if (controller.PickerFailed) return controller.PickerMessage;
        if (controller.SigningIn) return "Complete sign-in in the opened window.";
        if (controller.PickerSignInRequired) return "Sign in required";
        if (!string.IsNullOrEmpty(notice)) return notice;
        return ready ? "Ready to connect" : "Checking authorization…";
    }

    void UpdateRows(bool manualAllowed, bool locked)
    {
        var rows = controller.PickerChats;
        var settings = controller.Settings;
        bool sameProvider = Current?.DefaultScope.ProviderId == settings.Scope.ProviderId;
        var savedId = sameProvider ? settings.ConversationId : null;
        var savedTitle = sameProvider ? settings.ConversationTitle : null;
        if (listed != rows || savedId != listedSavedId || savedTitle != listedSavedTitle || manualAllowed != listedManual)
        {
            listed = rows; listedSavedId = savedId; listedSavedTitle = savedTitle; listedManual = manualAllowed;
            var choices = rows.ToList();
            if (savedId != null && choices.All(c => c.Id != savedId)) choices.Add(new(savedId, savedTitle ?? savedId));
            if (manualAllowed) choices.Add(ManualEntry);
            Conversation.ItemsSource = choices;
        }
        if (locked && savedId != null && controller.LauncherConnected) selectedId = savedId;
        Conversation.SelectedItem = !Authorized && !locked ? null : editingId ? ManualEntry :
            Conversation.Items.Cast<ChatChoice>().FirstOrDefault(c => c.Id == selectedId);
    }
}
