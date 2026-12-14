using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

// Production hidden host with isolated profiles and intercepted synthetic pages.
// No saved user profile, remote conversation, or real game is accessed.
internal static class HiddenTranscriptChecks
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const string ServiceId = "0123456789abcdef0123456789abcdef";
    const string ServiceText = "[Hoodwin service " + ServiceId + "]\nHidden transcript fixture.";

    public static async Task RunAsync(string root, Action<string, bool> check)
    {
        var folder = Path.Combine(root, "hidden-transcript-selftest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        await ReceiptChecks(folder, check);
        await QueuedHandshakeCheck(folder, check);
    }

    static string Turn(string key, string text, string answer, bool complete = true) =>
        "<div data-turn-key='" + key + "'><div data-chatgpt-search-unit-key='" + key + ":0:user' data-chatgpt-search-message-ids='" + key + "'>" + text +
        "</div><div data-chatgpt-search-unit-key='" + key + ":0:assistant' data-chatgpt-search-message-ids='a-" + key + "'>" +
        "<h4 class='sr-only'>Assistant said:</h4><div class='markdown'>" + answer + "</div></div>" +
        (complete ? "<button data-testid='copy-turn-action-button'>Copy</button>" : "") + "</div>";

    static async Task ReceiptChecks(string folder, Action<string, bool> check)
    {
        using var fixture = new Fixture(Path.Combine(folder, "receipts"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var service = new ServiceRequest(ServiceId, "connection", "connection", ServiceText, Chat);
        await fixture.Open(Turn("old-user", "Old user history", "Old assistant history"), deadline.Token);
        await fixture.PoisonHistory();
        await fixture.SetSubmission(Turn("service-user", WebUtility.HtmlEncode(ServiceText).Replace("\n", "<br>"),
            "<p>HOODWIN_OK " + ServiceId + "</p><p>HOODWIN_NAME &quot;Fixture Agent&quot;</p>"));
        ServiceRequest latestService = service;
        var serviceReceipt = await fixture.Host.ExchangeAsync(service, update => latestService = update, deadline.Token);
        var visibility = await fixture.Eval("({state:document.visibilityState,rendered:document.querySelector('[data-chatgpt-search-message-ids=service-user]').innerText,content:document.querySelector('[data-chatgpt-search-message-ids=service-user]').textContent})");
        check("active hidden service completes with its name without reading old user or assistant text", !fixture.Host.Visible &&
            visibility.GetProperty("state").GetString() == "hidden" && visibility.GetProperty("rendered").GetString() == "" &&
            visibility.GetProperty("content").GetString()!.Contains(ServiceId) && serviceReceipt.AgentName == "Fixture Agent" &&
            latestService.MessageId == "service-user" && await fixture.SendCount() == 1 && await fixture.HistoryReads() == 0);

        bool oldReceiptRejected = false;
        try { await fixture.Host.ExchangeAsync(latestService, _ => { }, deadline.Token); }
        catch (IOException) { oldReceiptRejected = true; }
        check("old receipt is rejected before text lookup and without another send", oldReceiptRejected &&
            await fixture.SendCount() == 1 && await fixture.HistoryReads() == 0);

        const string repeated = "Same\u00a0text\r\nsecond line  ";
        var old = Turn("old-user", "Same text<br>second line", "Wrong old response");
        var current = Turn("new-user", "<span>Same&nbsp;text</span><br><span>second line</span>",
            "<span>Current answer</span><br><span>second line</span><span class='sr-only'>SCREEN READER LABEL</span>" +
            "<button>CONTROL TEXT</button><script type='application/json'>SCRIPT TEXT</script><span hidden>HIDDEN TEXT</span>");
        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.SetSubmission(current);
        var user = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", repeated, Chat);
        ServiceRequest latest = user;
        ResponseContent? response = null;
        var receipt = await fixture.Host.SendUserAsync(user, update => latest = update, update => response = update, deadline.Token);
        check("hidden repeated text binds only the active new ID without reading old text", receipt.MessageId == "new-user" &&
            latest.MessageId == "new-user" && response is { Text: "Current answer\nsecond line", GenerationComplete: true } &&
            await fixture.SendCount() == 1 && await fixture.HistoryReads() == 0);
#if HOODWIN_DATA_MINIMIZATION
        foreach (var checkpoint in new[] { latestService, latest })
        {
            string json = JsonSerializer.Serialize(checkpoint);
            check(checkpoint.Kind + " receipt records readiness without previous message IDs",
                checkpoint.BaselineCaptured && !json.Contains("old-user") && !json.Contains("BaselineIds"));
        }
#endif

        check("final receipt releases the page token and cached pixels",
            (await fixture.Eval("!window.__hoodwinActiveExchange && !window.__hoodwinResponseMedia")).GetBoolean());
        // Keep a new synthetic operation active while inspecting different rendered forms.
        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.SetSubmission(current);
        await fixture.BeginOperation(user);
        await fixture.Dispatch(user);
        await fixture.Inspect(user);
        // A rendered transcript still takes the existing line-preserving path.
        await fixture.Eval("document.querySelector('main').style.visibility='visible'");
        var rendered = await fixture.Inspect(latest);
        check("rendered transcript still reads the anchored response", rendered.GetProperty("state").GetString() == "complete" &&
            rendered.GetProperty("messageId").GetString() == "new-user" && rendered.GetProperty("text").GetString()!.StartsWith("Current answer\nsecond line"));

        await fixture.Eval("document.querySelector('main').style.visibility='hidden';document.querySelector('[data-turn-key=new-user] .markdown').innerHTML='<br>First<br><br><br>Last<br>'");
        var spaced = await fixture.Inspect(latest);
        check("hidden plain extraction preserves explicit blank lines and edge breaks",
            spaced.GetProperty("text").GetString() == "\nFirst\n\n\nLast\n");

        await fixture.Eval("document.querySelector('[data-turn-key=new-user] .markdown').innerHTML='Current answer<br>second line';document.querySelector('main').insertAdjacentHTML('beforeend'," +
            JsonSerializer.Serialize(Turn("later-user", "Same text<br>second line", "Wrong later response")) + ")");
        var anchored = await fixture.Inspect(latest);
        check("active exact anchor excludes a later reply and keeps old history unread",
            anchored.GetProperty("messageId").GetString() == "new-user" && anchored.GetProperty("text").GetString() == "Current answer\nsecond line" &&
            await fixture.SendCount() == 1 && await fixture.HistoryReads() == 0);

        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.BeginOperation(user);
        await fixture.SetSubmission(current + Turn("foreign-user", "Foreign message", "Foreign answer"));
        await fixture.Dispatch(user);
        await fixture.PoisonHistory("new-user");
        await fixture.PoisonHistory("foreign-user");
        var ambiguous = await fixture.Inspect(user);
        check("multiple fresh IDs are rejected before reading any candidate or answer", ambiguous.GetProperty("reason").GetString() == "ambiguous_message" &&
            await fixture.HistoryReads() == 0 && await fixture.SendCount() == 1);

        await fixture.Open(old, deadline.Token);
        await fixture.BeginOperation(user);
        await fixture.SetSubmission("<div data-turn-key='first'><div data-message-author-role='user' data-message-id='first'>External</div></div>" +
            "<div data-turn-key='different'><div data-message-author-role='assistant'>Unrelated answer</div></div>" +
            "<div data-turn-key='last'><div data-message-author-role='user' data-message-id='last'>Same text<br>second line</div></div>");
        await fixture.Dispatch(user);
        foreach (var id in new[] { "first", "different", "last" }) await fixture.PoisonHistory(id);
        var unrelated = await fixture.Inspect(user);
        check("conflicting turn containers cannot close a candidate by proximity",
            unrelated.GetProperty("reason").GetString() == "ambiguous_message" && await fixture.HistoryReads() == 0);

        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.BeginOperation(user);
        await fixture.Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," +
            JsonSerializer.Serialize(Turn("intervening-user", "Intervening message", "Intervening answer")) + ")");
        await fixture.PoisonHistory("intervening-user");
        await fixture.SetSubmission(current);
        await fixture.Dispatch(user);
        var intervening = await fixture.Inspect(user);
        check("pre-Send ID refresh excludes an intervening external turn without reading it", intervening.GetProperty("messageId").GetString() == "new-user" &&
            await fixture.HistoryReads() == 0 && await fixture.SendCount() == 1);

        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.BeginOperation(user);
        await fixture.SetSubmission(Turn("foreign-user", "Unrelated fresh message", "Foreign answer"));
        await fixture.Dispatch(user);
        await fixture.PoisonHistory("foreign-user", assistantOnly: true);
        var foreign = await fixture.Inspect(user);
        check("a foreign fresh message cannot authorize reading its assistant answer", foreign.GetProperty("reason").GetString() == "unexpected_new_message" &&
            await fixture.HistoryReads() == 0 && await fixture.SendCount() == 1);

        await fixture.Open(old, deadline.Token);
        await fixture.PoisonHistory();
        await fixture.BeginOperation(user);
        await fixture.SetSubmission("");
        await fixture.Dispatch(user);
        await fixture.Eval("document.querySelector('main').insertAdjacentHTML('afterbegin'," +
            JsonSerializer.Serialize(Turn("remounted-user", "Virtualized old text", "Virtualized old answer")) + ")");
        await fixture.PoisonHistory("remounted-user");
        var remounted = await fixture.Inspect(user);
        check("a previously unmounted old turn before the baseline boundary is never read", remounted.GetProperty("state").GetString() == "absent" &&
            await fixture.HistoryReads() == 0 && await fixture.SendCount() == 1);
        await fixture.Eval("document.querySelector('[data-turn-key=old-user]').remove()");
        var missingBoundary = await fixture.Inspect(user);
        check("loss of the pre-Send boundary fails closed before candidate text", missingBoundary.GetProperty("reason").GetString() == "history_boundary_unavailable" &&
            await fixture.HistoryReads() == 0);

        await fixture.Open("", deadline.Token);
        var missingOrdinaryBoundary = await fixture.StartOperation(user);
        check("ordinary send fails closed when existing-chat boundaries are absent", missingOrdinaryBoundary.GetProperty("state").GetString() == "error" &&
            missingOrdinaryBoundary.GetProperty("reason").GetString() == "history_boundary_missing" && await fixture.SendCount() == 0);
        var unmounted = await fixture.StartOperation(service);
        check("existing-chat handshake waits for ID metadata without preparing or sending", unmounted.GetProperty("state").GetString() == "not_ready" &&
            unmounted.GetProperty("reason").GetString() == "history_boundary_missing" && await fixture.SendCount() == 0);
        await fixture.Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(old) + ")");
        await fixture.PoisonHistory();
        var hydrated = await fixture.Inspect(service);
        check("metadata-only readiness admits a baseline without reading hydrated history", hydrated.GetProperty("state").GetString() == "baseline" &&
            await fixture.HistoryReads() == 0 && await fixture.SendCount() == 0);

        var expired = await fixture.Call("prepare", service, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1);
        check("expired handshake cannot prepare the browser composer", expired.GetProperty("reason").GetString() == "handshake_deadline_expired" &&
            (await fixture.Eval("document.querySelector('#prompt-textarea').innerText")).GetString() == "" && await fixture.SendCount() == 0);
        await fixture.Call("prepare", service);
        // Advance only the fixture's clock between entry and the final click guard.
        // No real-time sleep or forged operation ownership is involved.
        await fixture.Eval("window.fixtureNow=Date.now;window.fixtureClockReads=0;Date.now=()=>++window.fixtureClockReads===1?100:200");
        try {
            var expiredAtClick = await fixture.Call("send", service, 150);
            check("deadline reached after script entry still prevents native Send", expiredAtClick.GetProperty("reason").GetString() == "handshake_deadline_expired" &&
                await fixture.SendCount() == 0 && await fixture.HistoryReads() == 0);
        } finally { await fixture.Eval("Date.now=window.fixtureNow;delete window.fixtureNow"); }

        await ScrollRedrawChecks(fixture, check, deadline.Token);
    }

    static async Task ScrollRedrawChecks(Fixture page, Action<string, bool> check, CancellationToken token)
    {
        var user = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Question", Chat);
        var anchored = user with { MayHaveSent = true, MessageId = "current" };
        foreach (var (change, expected) in new[] {
            ("row.replaceWith(copy)", "complete"),
            ("copy.firstElementChild.dataset.chatgptSearchMessageIds='foreign';row.replaceWith(copy)", "unowned_message"),
            ("row.after(copy)", "ambiguous_message"),
            ("history.replaceState(null,'','/')", "wrong_chat"),
            ("delete window.__hoodwinActiveExchange", "inactive_operation")
        }) {
            await page.Open(Turn("old-user", user.Text, "Other answer") + "<div style='height:500px'></div>", token);
            await page.PoisonHistory();
            await page.SetSubmission(Turn("current", user.Text, "Stale answer"));
            await page.Eval($$"""
                const list = document.querySelector('main');
                list.style.height='120px';
                list.style.overflowY='auto';
                list.addEventListener('scroll', () => {
                  const row = list.lastElementChild, copy = row.cloneNode(true);
                  copy.querySelector('.markdown').textContent = 'New answer';
                  window.poisonTurn('current',true);
                  {{change}};
                }, {once:true});
                """);
            await page.BeginOperation(user);
            await page.Dispatch(user);
            var scroll = await page.Inspect(user);
            var after = await page.Inspect(anchored);
            check("scroll redraw rechecks ownership before reading the reply: " + expected,
                scroll.Field("state") == "waiting" && scroll.Field("messageId") == anchored.MessageId &&
                !scroll.TryGetProperty("text", out _) && await page.SendCount() == 1 && await page.HistoryReads() == 0 &&
                (expected == "complete" ? after.Field("state") == "complete" && after.Field("text") == "New answer" :
                    after.Field("state") == "error" && after.Field("reason") == expected && !after.TryGetProperty("text", out _)));
        }
    }

    static async Task QueuedHandshakeCheck(string folder, Action<string, bool> check)
    {
        var profile = new BrowserProfile(Path.Combine(folder, "queue-profile"));
        using var fixture = new Fixture(Path.Combine(folder, "queue"), interactive: true, profile);
        using var gameplay = new Fixture(Path.Combine(folder, "gameplay"), interactive: true, profile);
        var local = Path.Combine(folder, "queue-state");
        var store = new SettingsStore(Path.Combine(local, "settings.json"));
        var providers = new ProviderCatalog(new ChatGptProvider(fixture.Host, gameplay.Host, fixture.Host.CreateSibling));
        var services = new ServiceCoordinator(providers, Path.Combine(local, "service.json"));
        var conversation = new UserConversation(providers, TestProfile.Create(local));
        var processes = new FixtureGame();
        var games = new GameSessions(processes, Path.Combine(local, "games.json"));
        using var controller = new SetupController(providers, store, services: services, games: games, conversation: conversation);
        using var launcherShortcuts = new OverlayHotkeys();
        using var launcher = new LauncherForm(controller, () => { }, hotkeys: launcherShortcuts);
        await launcher.StartAsync();
        var view = LauncherChecks.Content(launcher);
        view.Conversation.SelectedItem = view.Conversation.Items.OfType<ChatChoice>().Single(row => row.Id == Chat);
        check("the launcher stages the listed ChatGPT conversation without dispatch",
            launcher.Visible && view.Provider.SelectedItem is Hoodwin.Desktop.ProviderRow { Transport: ChatGptProvider } &&
            view.Conversation.IsEnabled && view.Conversation.SelectedItem is ChatChoice { Id: Chat } &&
            Equals(view.Primary.Content, "FOX IT!") && view.Primary.IsEnabled && !store.Load().HasSelection &&
            fixture.Sends.Count == 0 && gameplay.Sends.Count == 0);
        LauncherChecks.Invoke(view.Primary);
        await Until(() => fixture.Sends.Count == 1);
        await fixture.Eval("localStorage.setItem('fixture-profile','shared')");
        var attaching = controller.AttachAsync(processes.Process);
        try {
            await Until(() => controller.CanQueueMessage && fixture.Sends.Count == 1);
            await controller.SendTextAsync("Immediate fixture message");
            conversation.Draft = "Independent next draft";
            check("attachment queues an immediate message behind the hidden handshake", controller.HasQueuedMessage &&
                conversation.Pending == null && fixture.Sends.Count == 1 && !attaching.IsCompleted);
            await fixture.Eval("window.finishHandshake()");
            await attaching.WaitAsync(TimeSpan.FromSeconds(15));
            await Until(() => !controller.ConnectingFromLauncher && !controller.Busy);
            check("hidden handshake acknowledgement drains the queued message exactly once", !controller.HasQueuedMessage &&
                controller.State == ConnectionState.Ready && conversation.Pending == null && conversation.History.Single().Complete &&
                conversation.History.Single().Text == "Immediate fixture message" && fixture.Sends.Count == 1 && gameplay.Sends.Count == 1 &&
                gameplay.Sends[0] == "[Hoodwin | game=Fixture game] Immediate fixture message" &&
                conversation.Draft == "Independent next draft" && !fixture.Host.Visible);
            using var savedBuffer = await ArchivedTurnsFixture.LoadAsync(conversation.Archive, 50);
            var saved = savedBuffer.Turns;
            check("unified feed persists only the ordinary local WebView exchange with its source",
                saved.Count == 1 && saved[0].Id == conversation.History.Single().Id && saved[0].Text == "Immediate fixture message" &&
                saved[0].Response == conversation.History.Single().Response && saved[0].Origin == new HistoryOrigin("ChatGPT Web", Game: processes.Process.Executable));
            check("the two controls share profile storage and only gameplay remains initialized",
                (await gameplay.Eval("localStorage.getItem('fixture-profile')")).GetString() == "shared" &&
                fixture.Host.BrowserControl.CoreWebView2 == null && gameplay.Host.BrowserControl.CoreWebView2 != null);
            await ExternalTurnsAsync(gameplay, controller, conversation, check);
            await VirtualizedTurnsAsync(gameplay, controller, conversation, check);
            // Restore the fixture's native send handler after the competing-turn scenarios.
            await gameplay.Eval("document.querySelector('[data-testid=send-button]').onclick=window.submitFixture");
            using var bitmap = new Bitmap(4, 5);
            using var bytes = new MemoryStream();
            bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            var image = new ImageSelection(bytes.ToArray(), "fixture.png", "image/png", "fixture");
            foreach (var caption in new[] { "Check the picture", "" })
            {
                var count = conversation.History.Count;
                var sends = gameplay.Sends.Count;
                await controller.SendImageAsync(Chat, caption, image);
                var turn = conversation.History.Last();
                const string prefix = "[Hoodwin | game=Fixture game]";
                var expected = caption.Length == 0 ? prefix : prefix + " " + caption;
                var uploaded = await gameplay.Eval("window.uploadedImage");
                check("launcher-selected destination receives one owned image turn, caption=" + (caption.Length > 0),
                    gameplay.Sends.Count == sends + 1 && gameplay.Sends.Last() == expected &&
                    uploaded.GetString() == Convert.ToBase64String(image.Bytes) &&
                    conversation.History.Count == count + 1 && turn.Complete && turn.Failure == null &&
                    turn.Text == caption && turn.Response == "Queued response" && turn.DisplayText(true) == caption && turn.DisplayText(false) == expected);
            }
            var reconnect = controller.ReconnectAsync();
            await Until(() => fixture.Sends.Count == 2);
            await fixture.Eval("window.finishHandshake()");
            await reconnect;
            check("reconnect detaches gameplay and sends only its own fresh handshake", controller.CanContinue &&
                games.Current == null && gameplay.Sends.Count == 3 && conversation.Pending == null && controller.Settings.ConversationId == Chat &&
                gameplay.Host.BrowserControl.CoreWebView2 == null && fixture.Host.BrowserControl.CoreWebView2 == null);
        } finally {
            if (!attaching.IsCompleted) controller.Cancel();
            try { await attaching; } catch (OperationCanceledException) { }
        }
    }

    static async Task ExternalTurnsAsync(Fixture page, SetupController controller, UserConversation conversation, Action<string, bool> check)
    {
        const string question = "Message after phone exchanges";
        const string submitted = "[Hoodwin | game=Fixture game] " + question;
        string Phone(int n) => Turn("phone-" + n, submitted, new string('x', 4096));
        string Open(string id) => "<div data-turn-key='" + id + "'><div data-message-author-role='user' data-message-id='" + id + "'>" + submitted + "</div></div>";
        // Two phone turns are already mounted; three more and the open local turn
        // arrive in one update after click. All five have identical user text.
        await page.Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(Phone(1) + Phone(2)) + ")");
        await page.PoisonHistory("phone-1");
        await page.PoisonHistory("phone-2");
        await page.SetSubmission(Phone(3) + Phone(4) + Phone(5) + Open("owned"));
        await page.Eval("const dispatchPhoneBatch=document.querySelector('[data-testid=send-button]').onclick;" +
            "document.querySelector('[data-testid=send-button]').onclick=()=>{dispatchPhoneBatch();for(const id of ['phone-3','phone-4','phone-5'])window.poisonTurn(id,false)}");
        int initial = await page.SendCount();
        var sending = controller.SendTextAsync(question);
        await Until(() => conversation.Pending?.MessageId == "owned");
        await page.Eval("document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend',\"<div data-message-author-role='assistant'><div class='markdown'>Local reply</div></div><button data-testid='copy-turn-action-button'>Copy</button>\")");
        await sending;
        var own = conversation.History.Single(t => t.Text == question);
        check("five external exchanges are skipped without payload reads or reconnect", controller.CanSend && own.Complete &&
            own.Response == "Local reply" && await page.HistoryReads() == 0 && await page.SendCount() == initial + 1 &&
            conversation.History.Count == 2);

        await page.SetSubmission(Open("open-one") + Open("open-two"));
        var uncertain = controller.SendTextAsync(question);
        conversation.Draft = "Independent next draft";
        await uncertain;
        var failed = conversation.History.Last();
        check("two open turns leave a failed row and the ordinary composer ready on the same connection",
            failed.Failure == OrdinaryTurnFailure.ReplyUnconfirmed && failed.Response == "" && !failed.Submitted &&
            controller.CanSend && !controller.CanConnect && conversation.Pending == null &&
            conversation.Draft == "Independent next draft" && await page.SendCount() == initial + 2);
        using var archivedBuffer = await ArchivedTurnsFixture.LoadAsync(conversation.Archive, 50);
        var archived = archivedBuffer.Turns.Single(t => t.Id == failed.Id);
        var paged = (await conversation.Archive.RestoreAsync(50, 1)).Single(t => t.Id == failed.Id);
        check("failed row survives archive restore without claiming a delivered reply",
            archived.Text == question && archived.Failure == failed.Failure && !archived.Submitted && !archived.GenerationComplete &&
            !paged.TextResident && paged.Failure == failed.Failure && !paged.Submitted);

        await page.Eval("document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
        await controller.SendTextAsync(conversation.Draft);
        check("a new message during ongoing generation stays unsent and leaves the connection usable",
            controller.CanSend && conversation.History.Last().Failure == OrdinaryTurnFailure.GenerationInProgress &&
            await page.SendCount() == initial + 2);
        await page.Eval("document.querySelector('[data-testid=stop-button]').remove()");
        const string nextText = "Continue chatting";
        await page.SetSubmission(Turn("following", "[Hoodwin | game=Fixture game] " + nextText, "Next reply"));
        var next = controller.SendTextAsync(nextText);
        await controller.SendTextAsync(nextText);
        await next;
        var following = conversation.History.Last();
        check("ordinary Send creates one fresh turn and retains the previous failed message",
            controller.CanSend && following.Id != failed.Id && following.Text == nextText && following.Response == "Next reply" &&
            following.Failure == null && conversation.History.Contains(failed) && await page.SendCount() == initial + 3);

        await page.SetSubmission(Open("lost"));
        var interrupted = controller.SendTextAsync(question);
        await Until(() => conversation.Pending?.MessageId == "lost");
        await page.Eval("document.querySelector('[data-turn-key=lost]').insertAdjacentHTML('beforeend',\"<div data-message-author-role='assistant'><div class='markdown'>Owned fragment</div></div>\")");
        await Until(() => conversation.History.Last().Response == "Owned fragment");
        await page.Eval("document.querySelector('[data-turn-key=lost]').remove()");
        await interrupted;
        var partial = conversation.History.Last();
        check("loss of the submitted anchor retains only the observed fragment and ends observation",
            partial.Submitted && partial.Failure == OrdinaryTurnFailure.ReplyInterrupted && partial.Response == "Owned fragment" &&
            conversation.Pending == null && controller.CanSend && await page.HistoryReads() == 0 && await page.SendCount() == initial + 4);
    }

    static async Task VirtualizedTurnsAsync(Fixture page, SetupController controller, UserConversation conversation, Action<string, bool> check)
    {
        const string question = "Repeat this question";
        const string submitted = "[Hoodwin | game=Fixture game] " + question;
        int initial = conversation.History.Count, sends = await page.SendCount();
        // The site keeps the streaming turn mounted. On completion it retains only
        // turns in the range last reported to its virtualizer by a scroll event.
        await page.Eval("""
            const transcript = document.querySelector('main');
            transcript.style.cssText = 'height:140px;overflow-y:auto;overflow-anchor:none;visibility:hidden';
            transcript.insertAdjacentHTML('beforeend','<div style="height:500px"></div>');
            transcript.onscroll = () => {
              const row = transcript.lastElementChild;
              const top = row.getBoundingClientRect().top - transcript.getBoundingClientRect().top;
              if (top >= 0 && top < transcript.clientHeight) window.inRange = row;
            };
            window.finishReply = () => {
              const row = transcript.lastElementChild;
              if (row !== window.inRange) { row.remove(); return; }
              row.querySelector('.markdown').append(' and final text');
              row.insertAdjacentHTML('beforeend','<button data-testid="copy-turn-action-button">Copy</button>');
            };
            """);
        await page.SetSubmission(Turn("stream", submitted, "First fragment", complete: false));
        var first = controller.SendTextAsync(question);
        await Until(() => conversation.History.Last().Response == "First fragment");
        var turn = conversation.History.Last();
        await Task.Delay(TimeSpan.FromMilliseconds(2500));
        check("a paused hidden reply without final actions stays pending beyond the stability interval",
            !first.IsCompleted && !turn.GenerationComplete && !controller.CanSend && conversation.Pending?.MessageId == "stream");
        await page.Eval("window.finishReply()");
        await first.WaitAsync(TimeSpan.FromSeconds(12));
        check("the virtualized reply survives completion with its final text and no failed labels",
            turn.Submitted && turn.Complete && turn.GenerationComplete && turn.Failure == null && turn.FailureText == null &&
            turn.Response == "First fragment and final text" && conversation.Pending == null && controller.CanSend &&
            conversation.History.Count == initial + 1 && await page.SendCount() == sends + 1);

        await page.PoisonHistory("stream");
        string tall = string.Join('\n', Enumerable.Range(1, 40).Select(i => "Line " + i));
        await page.SetSubmission(Turn("long", submitted, tall.Replace("\n", "<br>"), complete: false));
        var second = controller.SendTextAsync(question);
        await Until(() => conversation.History.Last().Response.StartsWith("Line", StringComparison.Ordinal));
        await page.Eval("window.finishReply()");
        await second.WaitAsync(TimeSpan.FromSeconds(12));
        var next = conversation.History.Last();
        check("the next explicit send keeps a tall turn in the same hidden viewport without reading the first reply",
            next.Id != turn.Id && next.Complete && next.GenerationComplete && next.Failure == null &&
            next.Response == tall + " and final text" &&
            controller.CanSend && conversation.Pending == null && conversation.History.Count == initial + 2 &&
            await page.HistoryReads() == 0 && await page.SendCount() == sends + 2);
        await page.Eval("transcript.onscroll=null;transcript.style.cssText='visibility:hidden'");
    }

    static async Task Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) {
            if (timer.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("Hidden transcript fixture condition timed out.");
            await Task.Delay(50);
        }
    }

    sealed class FixtureGame : IGameProcesses
    {
        public GameProcess Process { get; } = new(43210, 123456, "Fixture game");
        public GameProcess? Find(int pid) => pid == Process.Pid ? Process : null;
    }

    sealed class Fixture : IDisposable
    {
        string transcript = "<div data-message-author-role='user' data-message-id='fixture-existing-user'></div>";
        string? directOperation;
        readonly string adapter = BrowserScripts.Service;
        public SetupBrowser Host { get; }
        public List<string> Sends { get; } = [];
        public Fixture(string folder, bool interactive = false, BrowserProfile? profile = null)
        {
            Directory.CreateDirectory(folder);
            Host = new SetupBrowser(profile ?? new BrowserProfile(Path.Combine(folder, "profile")), configure: core => {
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) => {
                    var html = "<!doctype html><style>.sr-only{position:absolute;width:1px;height:1px;overflow:hidden}</style>" +
                        "<nav><a href='/c/" + Chat + "'>Fixture conversation</a></nav><button data-testid='accounts-profile-button'>Account</button><main style='visibility:hidden'>" + transcript + "</main>" +
                        "<form><div id='prompt-textarea' contenteditable='true'></div><input type='file' accept='image/png'><button type='button' data-testid='send-button'>Send</button></form>" +
                        "<script>window.sends=0;window.historyReads=0;document.querySelector('[data-testid=send-button]').onclick=()=>window.sends++;</script>" +
                        (interactive ? SubmissionScript : "");
                    e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html");
                };
                core.WebMessageReceived += (_, e) => Sends.Add(e.TryGetWebMessageAsString());
            });
        }
        public async Task Open(string main, CancellationToken token)
        {
            transcript = main; directOperation = null;
            if (Host.BrowserControl.CoreWebView2 == null) await Host.InitializeAsync(token);
            await Host.NavigateAsync("https://chatgpt.com/c/" + Chat, token);
        }
        public async Task<JsonElement> Eval(string script) => JsonSerializer.Deserialize<JsonElement>(await Host.BrowserControl.CoreWebView2.ExecuteScriptAsync(script));
        public async Task<int> SendCount() => (await Eval("window.sends")).GetInt32();
        public async Task<int> HistoryReads() => (await Eval("window.historyReads")).GetInt32();
        public async Task SetSubmission(string added) => await Eval("document.querySelector('[data-testid=send-button]').onclick=()=>{window.sends++;document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(added) + ")}");
        public async Task PoisonHistory(string key = "old-user", bool assistantOnly = false) => await Eval("""
            (window.poisonTurn=(key,assistantOnly)=>{
              const turn=document.querySelector('[data-turn-key="'+key+'"]');
              const root=assistantOnly?turn.querySelector('[data-chatgpt-search-unit-key$=":assistant"],[data-message-author-role="assistant"]'):turn;
              const nodes=[root];for(let i=0;i<nodes.length;i++)nodes.push(...nodes[i].childNodes);
              for(const node of nodes)for(const property of ['innerText','textContent','nodeValue'])
                Object.defineProperty(node,property,{configurable:true,get(){window.historyReads++;throw Error('history_text_read');}});
            })
            """ + "(" + JsonSerializer.Serialize(key) + "," + (assistantOnly ? "true" : "false") + ")");
        public async Task BeginOperation(ServiceRequest request)
        {
            var baseline = await StartOperation(request);
            if (baseline.GetProperty("state").GetString() != "baseline") throw new IOException("Fixture did not begin a fresh operation.");
        }
        public Task<JsonElement> StartOperation(ServiceRequest request)
        {
            directOperation = Guid.NewGuid().ToString("N");
            return Call("inspect", request);
        }
        public async Task Dispatch(ServiceRequest request)
        {
            var prepared = await Call("prepare", request);
            if (prepared.GetProperty("state").GetString() != "prepared") throw new IOException("Fixture did not prepare its active send.");
            var sent = await Call("send", request);
            if (sent.GetProperty("state").GetString() != "clicked") throw new IOException("Fixture did not dispatch its active send.");
        }
        public async Task<JsonElement> Call(string action, ServiceRequest request, long? deadlineUnixMs = null)
        {
            var operationId = directOperation;
            return await Eval(adapter + "(" + JsonSerializer.Serialize(new {
                action, operationId, deadlineUnixMs, mayHaveSent = request.MayHaveSent, id = request.Id, kind = request.Kind, text = request.Text, conversationId = request.ConversationId,
                messageId = request.MessageId
            }) + ")");
        }
        public Task<JsonElement> Inspect(ServiceRequest request) => Call("inspect", request);
        public void Dispose() => Host.Dispose();

        const string SubmissionScript = """
            <script>
            const input=document.querySelector('input[type=file]');
            input.onchange=()=>{
              if(!input.files.length)return;
              const reader=new FileReader();
              reader.onload=()=>{
                window.uploadedImage=reader.result.split(',')[1];
                const preview=document.createElement('img');preview.src=reader.result;input.form.append(preview);
              };
              reader.readAsDataURL(input.files[0]);
            };
            document.querySelector('[data-testid=send-button]').onclick=window.submitFixture=()=>{
              window.sends++;
              const editor=document.querySelector('#prompt-textarea'), text=editor.innerText;
              editor.replaceChildren();
              const id='u'+window.sends, turn=document.createElement('div');turn.dataset.turnKey=id;
              const user=document.createElement('div');user.dataset.messageAuthorRole='user';user.dataset.messageId=id;
              user.append(document.createTextNode(text));const preview=input.form.querySelector('img');if(preview){user.append(preview);input.value='';}turn.append(user);
              const assistant=document.createElement('div');assistant.dataset.messageAuthorRole='assistant';assistant.dataset.messageId='a'+id;
              const content=document.createElement('div');content.className='markdown';assistant.append(content);turn.append(assistant);
              document.querySelector('main').append(turn);
              const service=text.match(/\[Hoodwin service ([a-f0-9]+)\]/);
              const complete=()=>{
                content.replaceChildren(document.createTextNode(service?'HOODWIN_OK '+service[1]:'Queued response'));
                if(service){content.append(document.createElement('br'),document.createTextNode('HOODWIN_NAME "Fixture Agent"'));}
                const copy=document.createElement('button');copy.dataset.testid='copy-turn-action-button';copy.textContent='Copy';turn.append(copy);
              };
              if(service)window.finishHandshake=complete;else complete();
              window.chrome.webview.postMessage(text);
            };
            </script>
            """;
    }
}
