using System.Text.Json;

internal static class ChatGptHandshakeDiagnosticsChecks
{
    internal static async Task RunAsync(string directory, SetupBrowser host, ChatGptHandshakeTrace trace, string chat,
        Action<string, bool> check, CancellationToken token)
    {
        var report = Path.Combine(directory, "chatgpt-handshake.jsonl");
        var handshakeDom = Path.Combine(directory, "chatgpt-handshake-dom.jsonl");
        var replyDom = Path.Combine(directory, "chatgpt-reply-dom.jsonl");
        var core = host.BrowserControl.CoreWebView2;
        const string privateMarker = "PRIVATE_SYNTHETIC_REPLY";
        const string outgoingId = "private-synthetic-message-id";
        var request = new ServiceRequest(Guid.NewGuid().ToString("N"), "connection", "connection", "Synthetic handshake prompt", chat);
        string valid = $"HOODWIN_OK {request.Id}\nHOODWIN_NAME \"{privateMarker}\"";
        string invalid = $"HOODWIN_OK incorrect\nHOODWIN_NAME \"{privateMarker}\"";

        Task<string> Script(string js) => core.ExecuteScriptAsync(js).WaitAsync(token);
        Task ResetPage() => Script($$"""
            history.replaceState(null, '', '/c/{{chat}}');
            document.body.innerHTML = `<main><article><div data-message-author-role="user" data-message-id="before">Earlier question</div></article></main>
              <form><div id="prompt-textarea" contenteditable="true"></div><button type="button" data-testid="send-button">Send</button></form>`;
            document.querySelector('[data-testid="send-button"]').onclick = () => {
              const editor = document.querySelector('#prompt-textarea');
              const text = editor.innerText;
              editor.replaceChildren();
              document.querySelector('main').insertAdjacentHTML('beforeend', `<article data-turn-key="owned"><div data-message-author-role="user" data-message-id="{{outgoingId}}"></div></article>`);
              document.querySelector('[data-turn-key="owned"] > div').innerText = text;
            };
            """);
        Task Reply(string text, bool finished = false, bool generating = false) => Script($$"""
            (() => {
              const turn = document.querySelector('[data-turn-key="owned"]');
              turn.insertAdjacentHTML('beforeend', '<div data-message-author-role="assistant"><div class="markdown"></div></div>');
              turn.querySelector('.markdown').innerText = {{JsonSerializer.Serialize(text)}};
              if ({{(finished ? "true" : "false")}}) turn.insertAdjacentHTML('beforeend', '<button data-testid="copy-turn-action-button">Copy</button>');
              if ({{(generating ? "true" : "false")}}) turn.insertAdjacentHTML('beforeend', '<button data-testid="stop-button">Stop</button>');
            })();
            """);
        Task<ServiceReceipt> Connect(CancellationToken cancellation) => host.ExchangeAsync(request, _ => { }, cancellation);
        async Task WaitFor(Func<Task<bool>> condition)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            while (!await condition()) await Task.Delay(20, timeout.Token);
        }
        Task WaitForTurn() => WaitFor(async () => await Script("!!document.querySelector('[data-turn-key=owned]')") == "true");
        JsonElement[] ReadReport() => File.ReadAllLines(report).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        JsonElement[] ReadDom(string path) => File.ReadAllLines(path).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Task WaitForDom(string path, Func<JsonElement, bool> match) => WaitFor(() => Task.FromResult(File.Exists(path) &&
            ReadDom(path).Any(row => row.Field("eventType") == "snapshot" && match(row.Member("snapshot")))));
        static IEnumerable<JsonElement> Nodes(JsonElement snapshot) => snapshot.Member("nodes").EnumerateArray().ToArray();
        Task WaitForObservation(Func<JsonElement, bool> match) => WaitFor(() => Task.FromResult(File.Exists(report) &&
            ReadReport().Any(row => row.Field("eventType") == "observation" && match(row.Member("observation")))));
        bool Waiting(JsonElement o) => o.Field("state") == "waiting" && o.Flag("outgoingTurnFound");

        await ResetPage();
        var connect = Connect(token);
        await WaitForTurn();
        await Reply(valid, finished: true);
        var receipt = await connect;
        check("Handshake tracing starts disabled and a successful connection creates no report",
            receipt.AgentName == privateMarker && !File.Exists(report) && !File.Exists(handshakeDom));

        trace.SetEnabled(true, directory);
        try
        {
            await ResetPage();
            connect = Connect(token);
            await WaitForObservation(o => Waiting(o) && o.Member("assistantTurnFound").ValueKind == JsonValueKind.False);
            await Reply(valid);
            await WaitForObservation(o => Waiting(o) && o.Flag("assistantTurnFound") && o.Flag("textDetected") &&
                o.Flag("acknowledgementMatches") && o.Flag("agentNameValid") && !o.Flag("completionControlsFound"));
            check("The handshake report identifies an observed reply with matching acknowledgement and missing final controls", !connect.IsCompleted);
            var before = File.ReadAllText(report);
            await Task.Delay(650, token);
            check("Identical polls are omitted from the handshake report", File.ReadAllText(report) == before);
            await Script("document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
            await WaitForObservation(o => Waiting(o) && !o.Flag("completionControlsFound") && o.Flag("generationActive"));
            await Task.Delay(TimeSpan.FromMilliseconds(2250), token);
            check("Active generation blocks the handshake fallback even while a valid acknowledgement is visible", !connect.IsCompleted);
            await Script("document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>')");
            await WaitForObservation(o => Waiting(o) && o.Flag("completionControlsFound") && o.Flag("generationActive"));
            check("The handshake report distinguishes active generation after final controls appear", !connect.IsCompleted);
            await Script("document.querySelector('[data-testid=stop-button]').remove()");
            receipt = await connect;
            var complete = ReadReport().Last();
            check("A valid handshake completes and leaves a shareable report of the latest attempt",
                receipt.AgentName == privateMarker && complete.Field("outcome") == "verified" &&
                complete.Member("lastObservation").Flag("acknowledgementMatches") && complete.Member("lastObservation").Flag("completionControlsFound") &&
                !complete.Member("lastObservation").Flag("generationActive") &&
                new[] { privateMarker, outgoingId, chat, request.Id, request.Text, "chatgpt.com" }.All(value => !File.ReadAllText(report).Contains(value, StringComparison.Ordinal)));

            trace.Dom.SetEnabled(true, directory);
            await ResetPage();
            connect = Connect(token);
            await WaitForTurn();
            await Reply(valid.Replace("\n", "\n\n", StringComparison.Ordinal));
            await Script($$"""
                document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend',
                    '<div role="toolbar"><button data-testid="copy-response-privatevalue" aria-label="Copy response">{{privateMarker}}</button>' +
                    '<button disabled data-testid="privatevalue" aria-label="PRIVATE_LABEL" title="PRIVATE_TITLE" data-secret="PRIVATE_DATA">Action</button></div>');
                document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('afterend',
                    '<div><button data-testid="share-response" aria-label="Share">Share</button></div>');
                document.querySelector('main article').insertAdjacentHTML('beforeend','<button data-testid="retry" aria-label="Regenerate">Earlier</button>');
                """);
            receipt = await connect.WaitAsync(TimeSpan.FromSeconds(8), token);
            check("An exact stable handshake settles without recognized Copy controls and identifies the completion route",
                receipt.AgentName == privateMarker && ReadReport().Last().Field("completion") == "stable_acknowledgement");
            var dom = ReadDom(handshakeDom).Select(row => row.Member("snapshot")).Where(row => row.ValueKind == JsonValueKind.Object).ToArray();
            check("The structural report distinguishes unknown controls in the reply from adjacent controls outside the checked scope",
                dom.Any(row => !row.Flag("completionControlsFound") && Nodes(row).Any(node => node.Field("testId") == "copy-response-other" &&
                    node.Flag("hasAriaLabel") && node.Flag("inAnswer")) &&
                    Nodes(row).Any(node => node.Field("scope") == "adjacent" && node.Field("testId") == "share-response" && !node.Flag("inAnswer"))) &&
                dom.All(row => !Nodes(row).Any(node => node.Field("testId") == "retry")));
            var domLog = File.ReadAllText(handshakeDom);
            check("The structural file lists tested selectors without private attributes, text or identifiers",
                domLog.Contains("copy-turn-action-button") && domLog.Contains("stop-button") &&
                new[] { privateMarker, outgoingId, chat, request.Id, "privatevalue", "PRIVATE_LABEL", "PRIVATE_TITLE", "PRIVATE_DATA" }
                    .All(value => !domLog.Contains(value, StringComparison.Ordinal)));

            await ResetPage();
            connect = Connect(token);
            await WaitForTurn();
            await Reply(invalid, finished: true);
            try { await connect; } catch (ServiceResponseException) { }
            var failure = ReadReport().Last();
            check("The latest report distinguishes a mismatched acknowledgement from a missing final control",
                failure.Field("failure") == "acknowledgement_missing" && failure.Member("lastObservation").Flag("completionControlsFound") &&
                failure.Member("lastObservation").Member("acknowledgementMatches").ValueKind == JsonValueKind.False &&
                ReadReport().Count(row => row.Field("eventType") == "started") == 1);

            await ResetPage();
            using (var foreignCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connect = Connect(foreignCancellation.Token);
                await WaitForObservation(Waiting);
                await Reply(valid);
                await Script("document.querySelector('main').insertAdjacentHTML('beforeend','<article><div data-message-author-role=user data-message-id=foreign>Other user message</div></article>')");
                await Task.Delay(TimeSpan.FromMilliseconds(2350), token);
                check("The handshake fallback cannot accept an answer superseded by a later turn", !connect.IsCompleted);
                foreignCancellation.Cancel();
                try { await connect; } catch (OperationCanceledException) { }
            }

            await ResetPage();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            connect = Connect(cancellation.Token);
            await WaitForObservation(Waiting);
            cancellation.Cancel();
            try { await connect; } catch (OperationCanceledException) { }
            var cancelled = ReadReport().Last();
            check("Cancel closes the handshake trace with its last observed state",
                cancelled.Field("outcome") == "cancelled" && cancelled.Field("phase") == "WaitingForResponse" &&
                Waiting(cancelled.Member("lastObservation")));

            string retainedHandshakeDom = File.ReadAllText(handshakeDom);
            await ResetPage();
            var ordinary = host.SendUserAsync(request with { Id = Guid.NewGuid().ToString("N"), Kind = "user", Text = "Ordinary synthetic prompt" },
                _ => { }, _ => { }, token);
            await WaitForTurn();
            await Reply(privateMarker);
            await Script("document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend','<button data-testid=copy-response aria-label=\"Copy response\">Copy</button>')");
            await WaitForDom(replyDom, row => Nodes(row).Any(node => node.Field("testId") == "copy-response"));
            await Task.Delay(TimeSpan.FromMilliseconds(2250), token);
            check("Ordinary text keeps waiting for site completion and writes a separate structural report", !ordinary.IsCompleted &&
                File.ReadAllText(handshakeDom) == retainedHandshakeDom && !File.ReadAllText(replyDom).Contains(privateMarker));
            await Script("document.querySelector('[data-turn-key=owned]').insertAdjacentHTML('beforeend','<div class=turn-action-controls><button aria-label=نسخ>+</button></div>')");
            await ordinary;
            check("The ordinary structural report records recognized completion controls before finishing",
                ReadDom(replyDom).Last().Member("lastSnapshot").Flag("completionControlsFound"));
        }
        finally { trace.SetEnabled(false, directory); trace.Dom.SetEnabled(false, directory); }
        var retained = File.ReadAllText(report);
        await ResetPage();
        connect = Connect(token);
        await WaitForTurn();
        await Reply(valid, finished: true);
        await connect;
        check("Turning diagnostics off preserves the previous report without recording the next attempt", File.ReadAllText(report) == retained);
    }
}
