#if HOODWIN_RELEASE_UPDATES
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Documents;
using Hoodwin.Localization;

internal static partial class LauncherChecks
{
    internal static readonly HttpClient EmptyReleaseFeed = new(new ReleaseFeed());
    sealed class ReleaseFeed : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, Uri? Uri, string[] Headers, bool HasContent)> Requests = [];
        public Func<Task<HttpResponseMessage>> Respond = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var headers = request.Headers.SelectMany(header => header.Value.Select(value => header.Key + ": " + value)).Order().ToArray();
            Requests.Add((request.Method, request.RequestUri, headers, request.Content != null));
            return Respond().WaitAsync(token);
        }
    }

    static HttpResponseMessage Release(string tag, bool preview = false, params string[] assets)
    {
        var metadata = new { tag_name = tag, draft = false, prerelease = preview,
            assets = assets.Select(name => new { name, state = "uploaded", size = 123 }) };
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(metadata)) };
    }

    // Explicit network probe. The public endpoint is real and the player and provider are synthetic.
    internal static async Task CheckPublicReleaseAsync(string root, string expected, Action<string, bool> check)
    {
        var providers = new ProviderCatalog(new ChatGptProvider(new LifecycleSelfTest.FakeBrowser(),
            new LifecycleSelfTest.FakeBrowser(), () => new LoginBrowser()));
        using var run = new StartupRun(providers, new SettingsStore(Path.Combine(root, "settings.json")), root);
        var service = new ReleaseUpdates(root);
        Uri? opened = null;
        run.Window.ConnectUpdates(service, uri => opened = uri);
        await run.Window.StartAsync();
        Choose(run.View.UpdateItem);
        var result = await service.CheckAsync(CancellationToken.None);
        var version = typeof(ReleaseUpdates).Assembly.GetName().Version!.ToString(3);
        check("Build " + version + " received " + result.MessageKey + " from GitHub",
            expected switch { "none" => result.MessageKey == "UpdateNotPublished", "current" => result.MessageKey == "UpdateCurrent",
                _ => result.Available?.ToString() == expected });
        if (result.Available != null)
        {
            run.View.ReleaseLink.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            check("Release page from the launcher action is " + opened, opened?.AbsoluteUri ==
                "https://github.com/VulpineDen/Hoodwin/releases/tag/v" + expected);
        }
        Capture(run.View, root, "public-release");
    }

    static async Task CheckUpdatesAsync(StartupRun run, string root, Action<string, bool> check)
    {
        var installed = typeof(ReleaseUpdates).Assembly.GetName().Version!;
        var offered = new Version(installed.Major, installed.Minor, installed.Build + 10);
        string latest = "v" + offered, setup = $"Hoodwin-{offered}-win-x64-setup.exe";
        string target = $"https://github.com/VulpineDen/Hoodwin/releases/tag/{latest}";
        string zip = $"Hoodwin-{offered}-win-x64.zip";
        var feed = new ReleaseFeed();
        using var http = new HttpClient(feed);
        var updates = new ReleaseUpdates(root, http);
        Uri? opened = null;
        var view = run.View;
        run.Window.ConnectUpdates(updates, uri => opened = uri);
        check("No announcement before a suitable newer release", view.UpdateFooter.Visibility == Visibility.Collapsed);
        var gate = new TaskCompletionSource<HttpResponseMessage>();
        feed.Respond = () => gate.Task;
        run.Window.Hide();
        run.Controller.Games!.Attach(run.Processes.Process);
        run.Window.CheckForUpdatesIfDue();
        run.Window.CheckForUpdatesIfDue();
        gate.SetResult(Release(latest, false, zip, setup));
        await Until(() => view.UpdateFooter.Visibility == Visibility.Visible);
        check("Discovery while attached keeps the game session, hidden launcher and silent tray",
            run.Controller.Games.Current?.ProcessKey == run.Processes.Process.Key && !run.Window.Visible &&
            run.Window.OwnedForms.Length == 0 && run.BackgroundNotices == 0 && run.Notifications == 0);
        run.Controller.Games.Detach();
        run.Window.OpenLauncher();
        await Until(() => view.ReleaseCaption.Text.Contains(offered.ToString()));
        view.UpdateLayout();
        var footer = view.UpdateFooter.TransformToAncestor(view).TransformBounds(new Rect(view.UpdateFooter.RenderSize));
        var startup = view.Startup.TransformToAncestor(view).TransformBounds(new Rect(view.Startup.RenderSize));
        check("Latest release link is centered below the startup option and fits the launcher",
            footer.Top >= startup.Bottom && Math.Abs(footer.Left + footer.Width / 2 - view.ActualWidth / 2) <= 2 &&
            footer.Bottom <= view.ActualHeight + 1);
        view.ReleaseLink.Focus();
        check("Release link accepts keyboard focus", view.ReleaseLink.IsKeyboardFocused);
        if (!view.ReleaseLink.IsKeyboardFocused || Native.GetForegroundWindow() != run.Window.Handle)
            throw new InvalidOperationException("The launcher link must own keyboard input.");
        SendKeys.SendWait("{ENTER}");
        await Until(() => opened != null);
        check("Keyboard activation opens the versioned public release page", opened!.AbsoluteUri == target);
        Capture(view, root, "release-available");
        var restored = new ReleaseUpdates(root, http);
        check("Restart retains the 24-hour schedule and the offered release", !restored.AutomaticCheckDue &&
            restored.Result.Page?.AbsoluteUri == target && feed.Requests.Count == 1);
        var cacheFile = Path.Combine(root, "release-check.json");
        var cached = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(cacheFile))!;
        cached["LastAttempt"] = DateTimeOffset.UtcNow.AddHours(-25);
        File.WriteAllText(cacheFile, cached.ToJsonString());
        check("The next automatic check becomes due after one day", new ReleaseUpdates(root, http).AutomaticCheckDue);
        gate = new();
        Choose(view.UpdateItem);
        Choose(view.UpdateItem);
        var popup = run.Window.OwnedForms.OfType<ReleaseResultForm>().Single();
        gate.SetResult(Release(latest, false, setup));
        var link = SetupSelfTest.Descendants(popup).OfType<LinkLabel>().Single();
        await Until(() => link.Visible);
        check("Repeated manual checks share one lookup and one owned result window", feed.Requests.Count == 2 && popup.Visible);
        var close = SetupSelfTest.Descendants(popup).OfType<Button>().Single();
        void CheckPopupLayout(Label text, string state)
        {
            popup.PerformLayout();
            var client = popup.RectangleToScreen(popup.ClientRectangle);
            var caption = text.RectangleToScreen(text.ClientRectangle);
            var action = close.RectangleToScreen(close.ClientRectangle);
            check("Result and Close are centered, separated and fully visible: " + state,
                client.Contains(caption) && client.Contains(action) &&
                Math.Abs(action.Left + action.Right - client.Left - client.Right) <= 2 &&
                Math.Abs(caption.Left + caption.Right - client.Left - client.Right) <= 2 &&
                action.Top - caption.Bottom >= popup.LogicalToDeviceUnits(14));
        }
        void CapturePopup(string name)
        {
            var body = popup.Controls[0];
            using var image = new Bitmap(body.Width, body.Height);
            body.DrawToBitmap(image, new System.Drawing.Rectangle(System.Drawing.Point.Empty, body.Size));
            image.Save(Path.Combine(root, name + ".png"));
        }
        CapturePopup("update-dialog-available");
        foreach (var choice in UiLanguage.Choices)
        {
            UiLanguage.Current.Select(choice.Tag);
            await System.Windows.Threading.Dispatcher.Yield();
            string expected = UiLanguage.Format("UpdateAvailable", offered);
            check("Release controls update immediately in " + choice.Tag, link.Text == expected &&
                view.ReleaseCaption.Text == expected && Equals(view.UpdateItem.Header, UiLanguage.Get("CheckUpdates")));
            CheckPopupLayout(link, choice.Tag);
        }
        UiLanguage.Current.Select("en");
        opened = null;
        if (!link.Focus() || Native.GetForegroundWindow() != popup.Handle)
            throw new InvalidOperationException("The result link must own keyboard input.");
        SendKeys.SendWait("{ENTER}");
        await Until(() => opened != null);
        check("Manual result opens the same release", opened!.AbsoluteUri == target);
        async Task Expect(Func<Task<HttpResponseMessage>> reply, string key)
        {
            feed.Respond = reply;
            Choose(view.UpdateItem);
            var label = SetupSelfTest.Descendants(popup).OfType<Label>().Single(c => c is not LinkLabel);
            await Until(() => label.Visible && label.Text == UiLanguage.Get(key));
            check(key + " clears the previous launcher offer", view.UpdateFooter.Visibility == Visibility.Collapsed && !link.Visible);
            CheckPopupLayout(label, key);
            if (key == "UpdateCurrent") CapturePopup("update-dialog-current");
        }
        await Expect(() => Task.FromResult(Release("v" + installed.ToString(3))), "UpdateCurrent");
        await Expect(() => Task.FromResult(Release("v0.9.9")), "UpdateCurrent");
        await Expect(() => Task.FromResult(Release("v1.0.10-rc1", true, setup)), "UpdateUnsuitable");
        await Expect(() => Task.FromResult(Release("v1.0.10.0", false, setup)), "UpdateUnsuitable");
        await Expect(() => Task.FromResult(Release("v1.0.99999", false, "Hoodwin-1.0.99999-win-x64-setup.exe")), "UpdateUnsuitable");
        await Expect(() => Task.FromResult(Release(latest, false, zip)), "UpdateUnsuitable");
        await Expect(() => Task.FromResult(Release(latest, false, setup, setup)), "UpdateUnsuitable");
        await Expect(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)), "UpdateNotPublished");
        await Expect(() => Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")), "UpdateCheckFailed");
        await Expect(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)), "UpdateRateLimited");
        int requests = feed.Requests.Count;
        await new ReleaseUpdates(root, http).CheckAsync(CancellationToken.None);
        check("A restart respects rate limiting and every request targets the single Latest endpoint", feed.Requests.Count == requests &&
            feed.Requests.All(request => request.Uri?.AbsoluteUri == "https://api.github.com/repos/VulpineDen/Hoodwin/releases/latest"));
#if HOODWIN_DATA_MINIMIZATION
        check("Scheduled and manual GETs have no body, credentials or installed version in any header or URL",
            feed.Requests.Count >= 2 && feed.Requests.All(request => request.Method == HttpMethod.Get && !request.HasContent &&
                request.Uri?.AbsoluteUri == "https://api.github.com/repos/VulpineDen/Hoodwin/releases/latest" &&
                request.Headers.SequenceEqual(["Accept: application/vnd.github+json", "User-Agent: Hoodwin"])));
#endif
        popup.Close();
        run.Window.Activate();
    }
}
#endif
