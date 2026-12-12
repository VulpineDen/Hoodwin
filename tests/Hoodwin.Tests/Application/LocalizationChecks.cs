using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hoodwin.Localization;
using Hoodwin.Desktop;
using System.Windows.Automation;
using W = System.Windows;
using C = System.Windows.Controls;

internal static partial class LauncherChecks
{
    internal static async Task<bool> ReopenLocalizedLauncherAsync(HoodwinProfile profile, string expected)
    {
        var login = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "Choose a conversation")] };
        var providers = new ProviderCatalog(new ChatGptProvider(new LifecycleSelfTest.FakeBrowser(),
            new LifecycleSelfTest.FakeBrowser(), () => login));
        using var run = new StartupRun(providers, new SettingsStore(profile.Settings), profile.Root);
        await run.Window.StartAsync();
        return run.Controller.Settings.UiLanguage == expected && UiLanguage.Current.Tag == expected &&
            run.View.Gear.ContextMenu.Items.OfType<C.MenuItem>().Any(item => Equals(item.Header, UiLanguage.Get("Preferences")));
    }

    static partial void StartLocalizationChecks(string directory, Action<string, bool> check, ref Task work) =>
        work = CheckLanguagesAsync(directory, check);

    static async Task CheckGatewayCardLanguagesAsync(LauncherForm window, LauncherView launcher,
        string directory, Func<int> requests, Action<string, bool> check)
    {
        var (form, preferences) = OpenPreferences(window, launcher);
        var provider = (ProviderRow)launcher.Provider.SelectedItem;
        bool claw = provider.Transport is OpenClawProvider;
        var address = launcher.GatewayUrl.Text;
        var agent = launcher.GatewayAgents.SelectedItem;
        var before = requests();
        try
        {
            foreach (var language in UiLanguage.Choices)
            {
                preferences.LanguagePicker.SelectedValue = language.Tag;
                await System.Windows.Threading.Dispatcher.Yield();
                var text = UiLanguage.Read(language.Tag);
                var expectedStatus = claw
                    ? string.Format(text["MessageDetail"], text["ClawAccessDenied"],
                        string.Format(text["DeniedMethod"], "OpenClaw", "connect", "AUTH_TOKEN_MISSING"))
                    : text["ReadySelect"];
                check(provider.Name + " updates its open card captions and accessible names in " + language.Tag,
                    launcher.GatewayUrlLabel.Text == text[claw ? "GatewayUrl" : "ServerUrl"] &&
                    launcher.GatewayAgentLabel.Text == text[claw ? "Agent" : "AgentProfile"] &&
                    AutomationProperties.GetName(launcher.GatewayUrl) == text[claw ? "WebSocketUrl" : "HermesWebUrl"] &&
                    AutomationProperties.GetName(launcher.GatewayAgents) == text[claw ? "ClawAgent" : "HermesProfile"] &&
                    AutomationProperties.GetName(launcher.GatewayLevels) == text[claw ? "ClawReasoning" : "HermesReasoning"]);
                check(provider.Name + " renders its current status in " + language.Tag + " from the existing result",
                    launcher.CardState.Text == text[claw ? "AuthRequired" : "SignedIn"] &&
                    launcher.Status.Text == expectedStatus && launcher.GatewayUrl.Text == address &&
                    launcher.GatewayAgents.SelectedItem == agent && requests() == before &&
                    (claw || Equals(launcher.GatewayLevels.SelectedItem, text["ProfileDefault"] + " (high)")));
                if (language.Tag == (claw ? "el" : "es")) Capture(launcher, directory, "localized-card");
            }
        }
        finally
        {
            preferences.LanguagePicker.SelectedValue = "en";
            form.Close();
        }
    }

    static async Task CheckLanguagesAsync(string directory, Action<string, bool> check)
    {
        var profile = new HoodwinProfile(Path.Combine(directory, "language-profile"));
        var store = new SettingsStore(profile.Settings);
        int Initialize(string tag) => Program.InitializeLanguage(["--initialize-language", tag], profile);
        string[] tags = ["en", "es", "de", "fr", "zh-Hans", "ru", "uk", "ko", "ja", "el", "tlh"];
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            UiLanguage.Current.Select(store.ReadLanguage());
            check("Fresh source profile uses English on a French UI culture", UiLanguage.Current.Tag == "en" && !File.Exists(profile.Settings));
            check("Unknown setup language cannot create settings", Initialize("xx") != 0 && !File.Exists(profile.Settings));
            check("Setup seeds the chosen language and fresh profile defaults", Initialize("uk") == 0 &&
                store.Load() is { UiLanguage: "uk", SaveHistoryEnabled: true });
            File.WriteAllText(profile.Settings, """{"UseCtrlEnterToSend":true,"Extra":{"kept":42}}""");
            check("A legacy profile gains only the language property", Initialize("de") == 0 &&
                System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profile.Settings)),
                    System.Text.Json.Nodes.JsonNode.Parse("""{"UseCtrlEnterToSend":true,"Extra":{"kept":42},"UiLanguage":"de"}""")));
            var before = File.ReadAllBytes(profile.Settings);
            using (profile.Acquire()) check("Setup respects the active player lease", Initialize("fr") != 0);
            check("Repeat initialization preserves the settings bytes", Initialize("fr") == 0 && before.SequenceEqual(File.ReadAllBytes(profile.Settings)));
            File.WriteAllText(profile.Settings, "{");
            check("Unreadable settings survive initialization", Initialize("fr") != 0 && File.ReadAllText(profile.Settings) == "{");
            store.Save(new() { UiLanguage = "en", ConversationId = Saved, ConversationTitle = "Choose a conversation" });
            var login = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "Choose a conversation")] };
            StartupRun Launch() => new(new ProviderCatalog(new ChatGptProvider(new LifecycleSelfTest.FakeBrowser(),
                new LifecycleSelfTest.FakeBrowser(), () => login)), store, profile.Root, false);
            using (var run = Launch())
            {
                await run.Window.StartAsync();
                const string gameName = "Orion {1} — 星";
                run.Processes.Process = run.Processes.Process with { Executable = gameName };
                var games = run.Controller.Games!;
                games.Attach(run.Processes.Process);
                var session = games.Current!;
                var (form, view) = OpenPreferences(run);
                form.Width = form.MinimumSize.Width;
                var sameForm = form.Handle;
                var english = UiLanguage.Read("en");
                var picker = view.LanguagePicker;
                picker.IsDropDownOpen = true;
                await System.Windows.Threading.Dispatcher.Yield();
                var popup = (C.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
                var list = (W.FrameworkElement)popup.Child;
                list.UpdateLayout();
                check("The open language list displays all eleven native names",
                    popup.IsOpen && UiLanguage.Choices.All(choice =>
                        picker.ItemContainerGenerator.ContainerFromItem(choice) is C.ComboBoxItem item &&
                        Visuals<C.TextBlock>(item).Select(text => text.Text).SequenceEqual([choice.Name])));
                Capture(list, directory, "language-list");
                picker.IsDropDownOpen = false;
                var menu = run.View.Gear.ContextMenu;
                var aboutItem = menu.Items.OfType<C.MenuItem>().Single(item => Equals(item.Header, "About"));
                aboutItem.RaiseEvent(new W.RoutedEventArgs(C.MenuItem.ClickEvent));
                var about = run.Window.OwnedForms.OfType<AboutForm>().Single();
                var aboutView = (Hoodwin.Desktop.AboutView)about.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                var group = Visuals<C.GroupBox>(view.GeneralScroll).First();
                var panel = (C.StackPanel)group.Content;
                var firstRow = (C.DockPanel)panel.Children[0];
                var languageLabel = firstRow.Children.OfType<C.Label>().Single();
                const string providerText = "Choose a conversation";
                var media = new DurableHistory.Media("fixture", "unavailable", null, 0, 0, 0,
                    Notice: GatewayResponseImages.DescribeFailure("Hermes", System.Net.HttpStatusCode.Forbidden, providerText));
                var archived = JsonSerializer.Deserialize<DurableHistory.Media>(JsonSerializer.Serialize(media))!;
                var toast = new StatusToast { ShowActivated = false };
                toast.SetText(UiMessage.Resource("ConnectedGame", "Choose a conversation"));
                toast.Show();
                var toastText = (C.TextBlock)((C.Border)toast.Content).Child;
                var preview = new ScreenshotPreview();
                UiMessage? missingRuntime = null;
                if (english.ContainsKey("WebViewRuntimeRecovery"))
                {
                    var empty = Directory.CreateDirectory(Path.Combine(directory, "empty-webview-runtime")).FullName;
                    try
                    {
                        await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(empty, Path.Combine(directory, "webview-player"));
                    }
                    catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException ex) { missingRuntime = UiMessage.From(ex); }
                    check("Empty browser distribution yields WebView2 recovery guidance", missingRuntime.HasValue);
                }
                check("Language is first in General / Application", languageLabel.Target == view.LanguagePicker &&
                    firstRow.Children.Contains(view.LanguagePicker) && UiLanguage.Choices.Select(choice => choice.Tag).SequenceEqual(tags));
                var aboutVersion = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(AboutForm).Assembly.Location).ProductVersion;
                foreach (var tag in tags)
                {
                    var entries = UiLanguage.Read(tag);
                    static string[] Parameters(string text) => Regex.Matches(text, @"\{\d+(?::[^}]+)?\}").Select(m => m.Value).Order().ToArray();
                    check(tag + " supplies every key and formatting argument", entries.Count == english.Count &&
                        english.All(pair => entries.TryGetValue(pair.Key, out var value) && !string.IsNullOrWhiteSpace(value) &&
                            Parameters(pair.Value).SequenceEqual(Parameters(value))));
                    check(tag + " keeps the exact FOX IT! trademark in every instruction",
                        english.Where(pair => pair.Value.Contains("FOX IT!")).All(pair => entries[pair.Key].Contains("FOX IT!")));
                    view.LanguagePicker.SelectedValue = tag;
                    await System.Windows.Threading.Dispatcher.Yield();
                    view.UpdateLayout();
                    if (tag is "es" or "de")
                    {
                        view.OverlayTab.IsSelected = true;
                        view.UpdateLayout();
                        var status = tag == "es" ? $"Juego vinculado: {gameName} | Sesión: {session.Id[..8]}"
                            : $"Verbundenes Spiel: {gameName} | Sitzung: {session.Id[..8]}";
                        check(tag + " displays both localized game-status labels, the literal process name and the original session ID",
                            form.Handle == sameForm && view.GameStatus.IsVisible && games.Current == session &&
                            view.GameStatus.Text == status);
                        view.GeneralTab.IsSelected = true;
                        view.UpdateLayout();
                    }
                    if (entries.TryGetValue("WebViewRuntimeRecovery", out var recovery))
                    {
                        const string download = "https://developer.microsoft.com/microsoft-edge/webview2/#download-section";
                        check(tag + " names both Evergreen installers and the Microsoft recovery link",
                            missingRuntime?.ToString() == string.Format(recovery, download) &&
                            recovery.Contains("Evergreen Bootstrapper") && recovery.Contains("Evergreen Standalone Installer"));
                    }
                    var selected = (C.ContentPresenter)picker.Template.FindName("Selected", picker);
                    var name = UiLanguage.Choices.Single(choice => choice.Tag == tag).Name;
                    check(tag + " displays only the native language name in the closed selector",
                        Visuals<C.TextBlock>(selected).Select(text => text.Text).SequenceEqual([name]));
                    if (tag == "ru") Capture(view, directory, "language-setting");
                    check(tag + " updates the same Preferences, launcher and About", form.Handle == sameForm &&
                        Equals(languageLabel.Content, entries["Language"]) &&
                        Equals(group.Header, entries["Application"]) && Equals(aboutItem.Header, entries["About"]) &&
                        about.Text.Contains(entries["About"]) && form.Text.Contains(entries["Preferences"]));
                    check(tag + " keeps the branded launcher button and archived provider diagnostic verbatim",
                        Equals(run.View.Primary.Content, "FOX IT!") &&
                        archived.Notice?.Render() == UiLanguage.Format("ImageHttp", 403, "Hermes") + " · " + providerText);
                    var providerReply = await MarkdownPresentation.ParseAsync(providerText, true, false, CancellationToken.None);
                    check(tag + " preserves the original provider reply in the chat renderer",
                        providerReply.Blocks.Single().Spans is [{ Text: providerText, ResourceKey: null }]);
                    check(tag + " preserves the external conversation title", run.View.Conversation.SelectedItem is ChatChoice { Id: Saved, Title: "Choose a conversation" });
                    check(tag + " updates a retained overlay notice and preview title",
                        toast.IsVisible && toastText.Text == UiLanguage.Format("ConnectedGame", "Choose a conversation") &&
                        preview.Title == entries["ShotTitle"]);
                    var fresh = new StatusToast();
                    fresh.SetText(UiMessage.Resource("WebUploadTimeout", 60));
                    fresh.FitContent(new W.Size(260, 440));
                    var freshText = (C.TextBlock)((C.Border)fresh.Content).Child;
                    aboutView.UpdateLayout();
                    var tagline = aboutView.Tagline;
                    check(tag + " fits a new wrapped notification and the About dialog",
                        freshText.Text == UiLanguage.Format("WebUploadTimeout", 60) &&
                        freshText.DesiredSize.Height <= fresh.Height && tagline.TextWrapping == W.TextWrapping.Wrap &&
                        tagline.ActualWidth <= aboutView.ActualWidth && aboutView.CloseButton.IsVisible);
                    var close = aboutView.CloseButton;
                    var closeBottom = close.TranslatePoint(new W.Point(0, close.ActualHeight), aboutView).Y;
                    check(tag + " updates the open About copy, accessible link names and license within the client area",
                        tagline.Text == entries["AboutTagline"] &&
                        aboutView.VersionText.Text == UiLanguage.Format("AboutVersion", aboutVersion) &&
                        aboutView.AuthorText.Text == UiLanguage.Format("AboutCreatedBy", "Vladyslav Merdov") &&
                        aboutView.LicenseText.Text == "GNU GPL v3" && Equals(close.Content, entries["Close"]) &&
                        AutomationProperties.GetName(aboutView.KoFiButton) == entries["KoFiSupportAction"] &&
                        aboutView.GitHubCaption.Text == entries["AboutGitHub"] &&
                        AutomationProperties.GetName(aboutView.GitHubLink) == entries["AboutGitHub"] &&
                        closeBottom <= aboutView.ActualHeight);
                    var launcher = run.View;
                    launcher.UpdateLayout();
                    var startupEdge = launcher.Startup.TranslatePoint(new W.Point(launcher.Startup.ActualWidth, 0), launcher);
                    var linkStart = launcher.KoFiFooter.TranslatePoint(new W.Point(), launcher);
                    var linkBottom = launcher.KoFiFooter.TranslatePoint(new W.Point(0, launcher.KoFiFooter.ActualHeight), launcher).Y;
                    var primaryBottom = launcher.Primary.TranslatePoint(new W.Point(0, launcher.Primary.ActualHeight), launcher).Y;
                    check(tag + " updates the launcher Ko-fi link and keeps it beside Startup below the primary action",
                        launcher.KoFiCaption.Text == entries["BuyMeACoffee"] &&
                        AutomationProperties.GetName(launcher.KoFiLink) == entries["KoFiSupportAction"] &&
                        startupEdge.X <= linkStart.X && primaryBottom <= linkStart.Y && linkBottom <= launcher.ActualHeight);
                    if (tag == "de")
                    {
                        Capture(aboutView, directory, "about-de");
                        Capture(aboutView, directory, "about-de-150", dpi: 144);
                        Capture(aboutView, directory, "about-de-200", dpi: 192);
                    }
                    fresh.Close();
                    var hint = (C.TextBlock)panel.Children[1];
                    check(tag + " keeps the language hint and selector usable at minimum width",
                        hint.Text == entries["LanguageHelp"] && hint.TextWrapping == W.TextWrapping.Wrap &&
                        languageLabel.ActualWidth >= languageLabel.DesiredSize.Width &&
                        picker.ActualWidth == view.PopupPosition.Width && Equals(languageLabel.Foreground, view.OverlayEnabled.Foreground) &&
                        languageLabel.TranslatePoint(new W.Point(), panel).X == hint.TranslatePoint(new W.Point(), panel).X &&
                        view.CloseButton.IsVisible && Equals(view.CloseButton.Content, entries["Close"]));
                }
                toast.Close();
                preview.Close();
                about.Close();
            }
            before = File.ReadAllBytes(profile.Settings);
            check("Different setup language after a Preferences edit leaves Klingon and all bytes intact",
                Initialize("de") == 0 && before.SequenceEqual(File.ReadAllBytes(profile.Settings)) && store.ReadLanguage() == "tlh");
            var secondCopy = Directory.CreateDirectory(Path.Combine(directory, "second-copy")).FullName;
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
                File.Copy(file, Path.Combine(secondCopy, Path.GetFileName(file)), overwrite: true);
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(secondCopy, "Hoodwin.Tests.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = secondCopy,
                ArgumentList = { "reopen-language", Path.GetDirectoryName(profile.Root)!, "tlh" }
            };
            using (var process = System.Diagnostics.Process.Start(start)!)
            {
                await process.WaitForExitAsync();
                check("A separate process running the copied binaries reopens the player's Klingon preference", process.ExitCode == 0);
            }
            UiLanguage.Current.Select("en");
            using var reopened = Launch();
            await reopened.Window.StartAsync();
            check("A fresh application controller reopens the same saved language",
                reopened.Controller.Settings.UiLanguage == "tlh" && UiLanguage.Current.Tag == "tlh");
        }
        finally { CultureInfo.CurrentUICulture = originalCulture; UiLanguage.Current.Select("en"); }
    }
}
