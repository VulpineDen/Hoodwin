using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

internal static class NewChatChecks
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const string OtherChat = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    const string RetiredId = "1234567890abcdef1234567890abcdef";
    const string RetiredText = "[Hoodwin service " + RetiredId + "]\nOld connection check";
    const string Introduction = "This chat is dedicated to Hoodwin.\nSuggested title: Hoodwin Chat.\nNo response required.";
    enum Outcome { Connect, RestoredIntroduction, EditedDraft, AttachedDraft, EditAfterCheck, SwitchChat, SwitchBeforeTurn, ListedChat, Timeout, ReplaceDocument }

    public static async Task RunAsync(string root, Action<string, bool> check)
    {
        foreach (var fallback in Enum.GetValues<MissingChatPage>())
            await CheckSavedChatAsync(Path.Combine(root, "missing-chat", fallback.ToString()), fallback, check);
        foreach (var outcome in Enum.GetValues<SlowHandshakeOutcome>())
            await CheckSlowSavedHandshakeAsync(Path.Combine(root, "slow-handshake", outcome.ToString()), outcome, check);
        foreach (var outcome in Enum.GetValues<Outcome>())
            await RunScenarioAsync(Path.Combine(root, "new-chat", outcome.ToString()), outcome, check);
    }

    enum MissingChatPage { ImmediateHome, LateHome, LateErrorPage, HomeBeforeClick, DifferentThread, HomeAfterSend }
    enum SlowHandshakeOutcome { Success, Cancel, WrongId }

    static async Task CheckSlowSavedHandshakeAsync(string folder, SlowHandshakeOutcome outcome, Action<string, bool> check)
    {
        var sends = new List<string>();
        const string savedThread = """
            <script>
            window.holdHandshake = true;
            if (!main.firstElementChild) main.innerHTML = "<article><div data-message-author-role='user' data-message-id='old'>Earlier turn</div></article>";
            </script>
            """;
        void Configure(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(Page + savedThread)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            core.WebMessageReceived += (_, e) => sends.Add(e.TryGetWebMessageAsString());
        }
        var profile = new BrowserProfile(Path.Combine(folder, "profile"));
        var browser = new SetupBrowser(profile, configure: Configure);
        var gameplay = new SetupBrowser(profile, configure: Configure);
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        store.Save(new() { ConversationId = Chat, HandshakeTimeoutSeconds = 1, SaveHistoryEnabled = false });
        var providers = new ProviderCatalog(new ChatGptProvider(browser, gameplay, browser.CreateSibling));
        var services = new ServiceCoordinator(providers, Path.Combine(folder, "service.json"));
        using var conversation = new UserConversation(providers, TestProfile.Create(folder));
        var processes = new Stage3SelfTest.FakeProcesses();
        using var controller = new SetupController(providers, store, services,
            new GameSessions(processes, Path.Combine(folder, "games.json")), conversation);
        var warnings = new List<string>();
        controller.SlowHandshake += warning => warnings.Add(warning.ToString());
        var connecting = controller.StartAsync();
        await OpenClawChecks.Until(() => warnings.Count != 0 || connecting.IsCompleted);
        check($"ChatGPT {outcome}: the production WebView keeps the acknowledged request and warns once",
            !connecting.IsCompleted && services.Pending?.MessageId != null && !controller.ConnectionNeedsAttention &&
            !controller.CanStopWaiting && warnings is [var warning] && warning.Contains("(1 s). Still waiting.") &&
            sends.SequenceEqual([$"service /c/{Chat}"]));
        var page = browser.BrowserControl.CoreWebView2;
        Task? attaching = null;
        if (outcome != SlowHandshakeOutcome.WrongId)
        {
            attaching = controller.AttachAsync(processes.Process);
            await OpenClawChecks.Until(() => controller.CanSend);
            await controller.SendTextAsync("queued WebView fixture");
            check($"ChatGPT {outcome}: the manually queued message stays local during the warning",
                controller.HasQueuedMessage && sends.SequenceEqual([$"service /c/{Chat}"]));
        }
        // The adapter must keep inspecting even after its original submission-only deadline.
        string replyScript = outcome == SlowHandshakeOutcome.WrongId
            ? $"finish({JsonSerializer.Serialize("HOODWIN_OK wrong\nHOODWIN_NAME \"Other\"")})" : "finishHandshake()";
        var delivering = page.ExecuteScriptAsync("const timeNow = Date.now.bind(Date); Date.now = () => timeNow() + 60000; " + replyScript);
        if (outcome == SlowHandshakeOutcome.Cancel) controller.Cancel();
        await delivering;
        await connecting.WaitAsync(TimeSpan.FromSeconds(10));
        if (attaching != null) await attaching;
        if (outcome == SlowHandshakeOutcome.Success)
        {
            await OpenClawChecks.Until(() => conversation.History.LastOrDefault()?.Complete == true);
            check("ChatGPT: the valid late acknowledgment dispatches precisely one queued turn",
                controller.LauncherConnected && !controller.HasQueuedMessage && conversation.History.Single().Failure == null &&
                sends.SequenceEqual([$"service /c/{Chat}", $"[Hoodwin | game=fixture-game] queued WebView fixture /c/{Chat}"]));
        }
        else check($"ChatGPT {outcome}: the late response does not verify a cancelled or invalid check",
            !controller.LauncherConnected && sends.SequenceEqual([$"service /c/{Chat}"]) &&
            (outcome == SlowHandshakeOutcome.Cancel || controller.ConnectionNeedsAttention && services.Pending == null));
        check($"ChatGPT {outcome}: completion removes the warning without a second notification",
            warnings.Count == 1 && !controller.SettingsStatus.Contains("Still waiting"));
        await controller.PrepareExitAsync();
    }

    static async Task CheckSavedChatAsync(string folder, MissingChatPage fallback, Action<string, bool> check)
    {
        var sends = new List<string>();
        const string oldTurn = "<article><div data-message-author-role='user' data-message-id='old'>Earlier turn</div></article>";
        var timing = new StartupTiming();
        timing.SetEnabled(true, folder);
        var profile = new BrowserProfile(Path.Combine(folder, "profile"));
        string settings = Path.Combine(folder, "settings.json"), journal = Path.Combine(folder, "service.json");
        string? diagnosticLog = null;
#if HOODWIN_SHARED_PROFILE
        HoodwinProfile? storage = null;
        // The separate runner can also target a revision with only the browser-path constructor.
        if (fallback == MissingChatPage.DifferentThread &&
            typeof(BrowserProfile).GetConstructor([typeof(HoodwinProfile)]) is { } constructor)
        {
            storage = new HoodwinProfile(folder);
            profile = (BrowserProfile)constructor.Invoke([storage]);
            settings = storage.Settings;
            journal = Path.Combine(storage.Recovery, "service-journal.json");
            diagnosticLog = Path.Combine(storage.Diagnostics, "connection-errors.jsonl");
        }
#endif
        var browser = new SetupBrowser(profile, configure: core => {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => {
                var path = new Uri(e.Request.Uri).AbsolutePath;
                var html = Page;
                if (path == "/c/" + OtherChat || fallback is MissingChatPage.HomeBeforeClick or MissingChatPage.HomeAfterSend)
                    html += "<script>main.insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(oldTurn) + ")</script>";
                if (path == "/c/" + Chat && fallback == MissingChatPage.ImmediateHome)
                    html += "<script>history.replaceState(null,'','/')</script>";
                if (path == "/c/" + Chat && fallback == MissingChatPage.HomeAfterSend)
                    html += "<script>document.querySelector('[data-testid=send-button]').addEventListener('click',()=>history.replaceState(null,'','/'))</script>";
                if (path == "/c/" + Chat && fallback == MissingChatPage.HomeBeforeClick)
                    html += "<script>editor.oninput=()=>history.replaceState(null,'','/')</script>";
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            core.WebMessageReceived += (_, e) => sends.Add(e.TryGetWebMessageAsString());
        }, startupTiming: timing);
        var store = new SettingsStore(settings);
        store.Save(new() { ConversationId = Chat, ConversationTitle = "Deleted fixture" });
        var gameplay = diagnosticLog == null ? browser : browser.CreateSibling();
        var providers = new ProviderCatalog(new ChatGptProvider(browser, gameplay, browser.CreateSibling));
        var services = new ServiceCoordinator(diagnosticLog == null ? browser : providers, journal);
        using var controller = new SetupController(providers, store, services: services
#if HOODWIN_SHARED_PROFILE
            , profile: storage
#endif
            );
        var startup = controller.StartAsync();
        if (fallback is MissingChatPage.LateHome or MissingChatPage.LateErrorPage or MissingChatPage.DifferentThread)
        {
            while (!startup.IsCompleted && !Observed(folder, "exchange_inspect", "not_ready")) await Task.Delay(20);
            if (startup.IsCompleted) throw new IOException("Fixture missed the pending thread shell.");
            check("Attach stays unavailable on an unmounted saved-chat shell (" + fallback + ")", !controller.CanAttach);
            await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync(fallback switch {
                MissingChatPage.LateHome => "history.replaceState(null,'','/')",
                MissingChatPage.DifferentThread => $"history.replaceState(null,'','/c/{OtherChat}')",
                _ => "document.body.insertAdjacentHTML('beforeend','<div role=alert>会話が見つかりません</div>')"
            });
        }
        await startup;
        if (fallback == MissingChatPage.DifferentThread)
        {
            check("an unexpected switch to another thread remains a wrong-chat failure",
                controller.State == ConnectionState.ServiceError && controller.Message.Contains("wrong_chat") && sends.Count == 0);
            if (diagnosticLog == null) return;
            string rootLog = Path.Combine(store.DataDirectory, "connection-errors.jsonl");
            var lines = File.ReadAllLines(diagnosticLog);
            var failure = JsonSerializer.Deserialize<JsonElement>(lines.Single()).GetProperty("failure");
            check("the WebView and controller record one sanitized handshake failure in profile diagnostics",
                failure.GetProperty("kind").GetString() == "connection" && failure.GetProperty("adapterReason").GetString() == "wrong_chat" &&
                !lines[0].Contains(Chat) && !lines[0].Contains(OtherChat) && !lines[0].Contains("Deleted fixture") &&
                !File.Exists(rootLog));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await gameplay.InitializeAsync(timeout.Token);
            await gameplay.NavigateAsync("https://chatgpt.com/c/" + OtherChat, timeout.Token);
            const string privateRequest = "Private synthetic gameplay handshake";
            var request = new ServiceRequest(Guid.NewGuid().ToString("N"), "connection", "connection", privateRequest, Chat);
            try { await gameplay.ExchangeAsync(request, _ => { }, timeout.Token); }
            catch (IOException) { }
            lines = File.ReadAllLines(diagnosticLog);
            check("a sibling gameplay host appends its own failure to the shared diagnostic log",
                lines.Length == 2 && JsonSerializer.Deserialize<JsonElement>(lines[1]).GetProperty("failure").GetProperty("requestId").GetString() == request.Id &&
                !lines[1].Contains(privateRequest) && !File.Exists(rootLog) && sends.Count == 0);
            return;
        }
        if (fallback == MissingChatPage.HomeAfterSend)
        {
            check("home redirect after a dispatched handshake keeps the uncertain receipt",
                controller.State == ConnectionState.ServiceError && services.Pending?.MayHaveSent == true &&
                sends.Count == 1 && !controller.CanOpenChatPicker);
            return;
        }
        check($"deleted chat ({fallback}) offers the picker without sending or retaining a receipt",
            controller.State == ConnectionState.Unavailable && controller.HandshakeStatus == "Chat not found" &&
            controller.Message.Contains("accessible conversation") && controller.CanOpenChatPicker &&
            controller.CanConnect && !controller.CanDisconnect && sends.Count == 0 && services.Pending == null &&
            store.Load().ConversationId == Chat);
        await controller.OpenChatPickerAsync();
        check($"deleted chat ({fallback}) allows new or existing selection", controller.CanSelectChat);
        await controller.ConnectFromLauncherAsync(false, OtherChat);
        check($"deleted chat ({fallback}) connects only after the replacement is chosen",
            controller.CanDisconnect && store.Load().ConversationId == OtherChat && sends.SequenceEqual([$"service /c/{OtherChat}"]));
    }

    static async Task RunScenarioAsync(string folder, Outcome outcome, Action<string, bool> check)
    {
        var sends = new List<string>();
        void Configure(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => {
                var html = Page;
                if (outcome == Outcome.ListedChat)
                    html += $"<nav><a href='/c/{OtherChat}'>Earlier Hoodwin Chat</a></nav>";
                if (new Uri(e.Request.Uri).AbsolutePath == "/" && HasRestoredDraft(outcome))
                {
                    var draft = outcome == Outcome.RestoredIntroduction ? Introduction.Replace('\n', ' ') :
                        RetiredText.Replace('\n', ' ') + (outcome == Outcome.EditedDraft ? " my edit" : "");
                    html += "<script>editor.innerText=" + JsonSerializer.Serialize(draft) + ";</script>";
                    if (outcome == Outcome.AttachedDraft)
                        html += "<script>editor.closest('form').append(document.createElement('img'));</script>";
                    if (outcome == Outcome.EditAfterCheck) html += "<script>window.editOnBaseline=true;</script>";
                }
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            core.WebMessageReceived += (_, e) => sends.Add(e.TryGetWebMessageAsString());
        }
        var profile = new BrowserProfile(Path.Combine(folder, "profile"));
        var timing = new StartupTiming();
        timing.SetEnabled(true, folder);
        var connection = new SetupBrowser(profile, configure: Configure, startupTiming: timing);
        var gameplay = new SetupBrowser(profile, configure: Configure);
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        store.Save(new() { SaveHistoryEnabled = false });
        if (HasRestoredDraft(outcome))
        {
            store.Save(new() { NewChatPending = true });
            var archive = Directory.CreateDirectory(Path.Combine(folder, "recovery-records", "old"));
            var retired = new ServiceRequest(RetiredId, "connection", "connection", RetiredText, null, MayHaveSent: true);
            File.WriteAllText(Path.Combine(archive.FullName, "receipt.json"),
                JsonSerializer.Serialize(new { ServiceJournal = new { Pending = retired } }));
        }
        var processes = new Stage3SelfTest.FakeProcesses();
        var games = new GameSessions(processes, Path.Combine(folder, "games.json"));
        var services = new ServiceCoordinator(connection, Path.Combine(folder, "service.json"));
        var conversation = new UserConversation(gameplay, TestProfile.Create(folder));
        using var controller = ControllerFixture.Create(connection, store, services: services, games: games,
            conversation: conversation, gameplayBrowser: gameplay,
            handshakeTimeout: TimeSpan.FromSeconds(outcome == Outcome.Timeout ? 3 : 15));

        bool connects = outcome is Outcome.Connect or Outcome.RestoredIntroduction;
        using var launcherShortcuts = new OverlayHotkeys();
        using var launcher = outcome == Outcome.Connect ? new LauncherForm(controller, () => { }, hotkeys: launcherShortcuts) : null;
        Task selecting;
        if (launcher != null)
        {
            await launcher.StartAsync();
            var view = LauncherChecks.Content(launcher);
            LauncherChecks.Toggle(view.NewChat);
            check("the launcher stages a new chat with the restored service draft still unsent",
                launcher.Visible && view.NewChat.IsChecked == true && view.Primary.IsEnabled &&
                Equals(view.Primary.Content, "FOX IT!") && store.Load().NewChatPending && sends.Count == 0);
            LauncherChecks.Invoke(view.Primary);
            await OpenClawChecks.Until(() => controller.ConnectingFromLauncher);
            selecting = FinishLauncherAttemptAsync().WaitAsync(TimeSpan.FromMinutes(1));
            async Task FinishLauncherAttemptAsync()
            {
                while (controller.ConnectingFromLauncher) await Task.Delay(30);
            }
        }
        else
        {
            await controller.StartAsync();
            if (outcome == Outcome.RestoredIntroduction)
                check("startup preserves the restored introduction and offers explicit creation", controller.State == ConnectionState.Unavailable &&
                    controller.Message.Contains("+ New chat") && sends.Count == 0);
            await controller.OpenChatPickerAsync();
            selecting = controller.ConnectFromLauncherAsync(true, "");
        }
        if (outcome == Outcome.EditAfterCheck)
        {
            await selecting;
            var core = connection.BrowserControl.CoreWebView2;
            check("new chat: edit made after ownership check survives preparation", sends.Count == 0 &&
                controller.State == ConnectionState.Unavailable && controller.Message.Contains("existing_draft") &&
                services.Pending is { MayHaveSent: false } &&
                await core.ExecuteScriptAsync("editor.innerText.endsWith('my last edit')") == "true");
            return;
        }
        if (outcome is Outcome.EditedDraft or Outcome.AttachedDraft)
        {
            await selecting;
            check($"new chat ({outcome}): preserved without dispatch", controller.State == ConnectionState.Unavailable &&
                sends.Count == 0 && services.Pending == null && store.Load().NewChatPending);
            return;
        }
        async Task<bool> WaitWhileConnecting(Func<bool> condition)
        {
            while (!selecting.IsCompleted && !condition()) await Task.Delay(30);
            return !selecting.IsCompleted;
        }
        // Advance the page only after the real host has polled at each route.
        if (outcome != Outcome.Timeout && await WaitWhileConnecting(() => Observed(folder, "exchange_inspect", "waiting")))
        {
            var core = connection.BrowserControl.CoreWebView2;
            if (outcome == Outcome.ReplaceDocument)
                await core.ExecuteScriptAsync($"location.replace('/c/{Chat}')");
            else if (outcome == Outcome.ListedChat)
                await core.ExecuteScriptAsync($"history.replaceState(null, '', '/c/{OtherChat}'); mountRequest()");
            else if (outcome == Outcome.SwitchBeforeTurn)
            {
                // A route and its stale transcript can change between two host polls.
                await core.ExecuteScriptAsync($"""
                    history.replaceState(null, '', '/c/{Chat}');
                    mountRequest();
                    history.replaceState(null, '', '/c/{OtherChat}');
                    finishHandshake();
                    """);
            }
            else
            {
                await core.ExecuteScriptAsync($"history.replaceState(null, '', '/c/{Chat}'); mountRequest(); holdComposer()");
                if (await WaitWhileConnecting(() => Observed(folder, "exchange_prepare", "not_ready")))
                {
                    check("introduction alone binds the ID and waits for an available composer (" + outcome + ")",
                        store.Load().ConversationId == Chat && !services.IsVerified(Chat) &&
                        sends.SequenceEqual([Introduction + " /"]));
                    var replyChat = outcome == Outcome.SwitchChat ? OtherChat : Chat;
                    await core.ExecuteScriptAsync($"history.replaceState(null, '', '/c/{replyChat}'); delete sessionStorage.introGenerating; document.querySelector('[data-testid=stop-button]').remove()");
                }
            }
        }
        await selecting;
        var expected = new List<string> { Introduction + " /" };
        if (connects) expected.Add($"service /c/{Chat}");
        check($"new chat ({outcome}): exact three-line introduction first, handshake only in the created chat", sends.SequenceEqual(expected));
        if (!connects)
        {
            var reason = outcome switch {
                Outcome.Timeout => "did not finish within",
                Outcome.SwitchChat or Outcome.SwitchBeforeTurn or Outcome.ListedChat => "wrong_chat",
                _ => "inactive_operation"
            };
            check($"new chat ({outcome}): fails with {reason} and keeps gameplay unavailable",
                controller.State == (outcome == Outcome.SwitchChat ? ConnectionState.ServiceError : ConnectionState.Unavailable) && controller.Message.Contains(reason) &&
                !controller.CanAttach && !services.IsVerified(Chat) && !services.IsVerified(OtherChat) &&
                store.Load().ConversationId != OtherChat);
            if (outcome == Outcome.SwitchChat)
                check("confirmed creation survives its failed handshake with local history disabled",
                    !store.Load().SaveHistoryEnabled && store.Load().ConversationId == Chat && !store.Load().NewChatPending);
            if (outcome == Outcome.Timeout)
            {
                await controller.ReconnectAsync();
                check("reconnect after uncertain creation cannot send a duplicate introduction",
                    !store.Load().HasSelection && sends.SequenceEqual(expected));
            }
            return;
        }
        var saved = store.Load();
        check("new chat: first picker connection verifies the new ID and name (" + controller.Message + ")",
            controller.State == ConnectionState.Idle && controller.CanAttach && controller.AgentName == "Fixture" &&
            services.IsVerified(Chat) && saved.ConversationId == Chat && !saved.NewChatPending);
        if (outcome == Outcome.RestoredIntroduction) return;
        var current = LauncherChecks.Content(launcher!);
        bool ShowsTitle(string title) => current.Conversation.SelectedItem is ChatChoice { Id: Chat } row && row.LauncherTitle == title;
        await connection.BrowserControl.CoreWebView2.ExecuteScriptAsync($"""
            document.body.insertAdjacentHTML('beforeend','<nav><a href="/c/{OtherChat}">Wrong title</a><a href="/c/{Chat}">New chat</a></nav>')
            """);
        await controller.MonitorAsync();
        check("placeholder and foreign titles keep the verified connection available", controller.CanAttach && ShowsTitle("New chat") &&
            store.Load().ConversationTitlePending && store.Load().ConversationTitle == "New chat");
        await connection.BrowserControl.CoreWebView2.ExecuteScriptAsync("document.title = document.querySelector('nav a:last-child').textContent = " +
            JsonSerializer.Serialize(Introduction.Replace('\n', ' ')));
        await controller.MonitorAsync();
        check("first-message preview keeps title tracking active", ShowsTitle("New chat") && store.Load().ConversationTitlePending &&
            store.Load().ConversationTitle == "New chat");
        await connection.BrowserControl.CoreWebView2.ExecuteScriptAsync("document.querySelector('nav a:last-child').textContent='Fixture conversation title'");
        await controller.MonitorAsync();
        var titled = store.Load();
        check("late title reaches the launcher's selected conversation and disk before attachment", launcher!.Visible &&
            !current.Conversation.IsEnabled && ShowsTitle("Fixture conversation title") &&
            titled.ConversationTitle == "Fixture conversation title" && titled.ConversationId == Chat &&
            !titled.ConversationTitlePending && connection.BrowserControl.CoreWebView2 == null);
        await controller.AttachAsync(processes.Process);
        await controller.SendTextAsync("First question");
        check("new chat: explicit ordinary turn completes in the created chat after exactly one handshake",
            sends.SequenceEqual([Introduction + " /", $"service /c/{Chat}", $"[Hoodwin | game=fixture-game] First question /c/{Chat}"]) &&
            controller.State == ConnectionState.Ready && conversation.History.SingleOrDefault() is
                { Chat: Chat, Complete: true, Response: "Fixture answer" });
        await controller.ReconnectAsync();
        check("reconnect to the saved chat sends only a fresh handshake", sends.Count == 4 &&
            sends[^1] == $"service /c/{Chat}" && services.IsVerified(Chat));
    }

    static bool HasRestoredDraft(Outcome outcome) =>
        outcome is Outcome.Connect or Outcome.RestoredIntroduction or Outcome.EditedDraft or Outcome.AttachedDraft or Outcome.EditAfterCheck;

    static bool Observed(string folder, string phase, string state)
    {
        foreach (var line in File.ReadLines(Path.Combine(folder, "startup-timing.jsonl")))
        {
            using var entry = JsonDocument.Parse(line);
            if (entry.RootElement.GetProperty("phase").GetString() == phase &&
                entry.RootElement.GetProperty("state").GetString() == state) return true;
        }
        return false;
    }

    const string Page = """
        <!doctype html><meta charset="utf-8"><button data-testid="accounts-profile-button">Account</button>
        <main></main><form><div id="prompt-textarea" contenteditable="true"></div>
        <button data-testid="send-button" type="button">Send</button></form>
        <script>
        const main = document.querySelector('main'), editor = document.querySelector('#prompt-textarea');
        const loadedPath = location.pathname;
        main.innerHTML = localStorage.getItem(location.pathname) || '';
        if (sessionStorage.introGenerating && loadedPath !== '/') holdComposer();
        let submitted, handshakeId;
        const queryAll = document.querySelectorAll.bind(document);
        document.querySelectorAll = selector => {
          if (location.pathname === '/c/synthetic-pending') throw Error('Inspected DOM on temporary route');
          if (window.editOnBaseline && selector.includes('data-message-author-role="user"')) {
            editor.append(' my last edit');
            window.editOnBaseline = false;
          }
          return queryAll(selector);
        };
        function mountRequest() {
          const turn = document.createElement('article');
          turn.dataset.turnKey = handshakeId ? handshakeId : submitted.startsWith('This chat') ? 'introduction' : 'ordinary';
          const user = document.createElement('div');
          user.dataset.messageAuthorRole = 'user';
          user.dataset.messageId = turn.dataset.turnKey;
          user.innerText = submitted;
          turn.append(user);
          main.append(turn);
        }
        function finish(text) {
          const reply = document.createElement('div');
          reply.dataset.messageAuthorRole = 'assistant';
          reply.className = 'markdown';
          reply.innerText = text;
          const copy = document.createElement('button');
          copy.dataset.testid = 'copy-turn-action-button';
          main.lastElementChild.append(reply, copy);
          localStorage.setItem(location.pathname, main.innerHTML);
        }
        function finishHandshake() { finish('HOODWIN_OK ' + handshakeId + '\nHOODWIN_NAME "Fixture"'); }
        function holdComposer() {
          sessionStorage.introGenerating = 'yes';
          localStorage.setItem(location.pathname, main.innerHTML);
          document.body.insertAdjacentHTML('beforeend','<button data-testid="stop-button">Stop</button>');
        }
        document.querySelector('[data-testid=send-button]').onclick = () => {
          submitted = editor.innerText;
          editor.replaceChildren();
          handshakeId = /^\[Hoodwin service ([a-f0-9]+)\]/.exec(submitted)?.[1];
          chrome.webview.postMessage((handshakeId ? 'service' : submitted) + ' ' + location.pathname);
          if (location.pathname === '/') history.replaceState(null, '', '/c/synthetic-pending');
          else if (handshakeId && loadedPath === location.pathname) { mountRequest(); if (!window.holdHandshake) finishHandshake(); }
          else { mountRequest(); finish('Fixture answer'); }
        };
        </script>
        """;
}
