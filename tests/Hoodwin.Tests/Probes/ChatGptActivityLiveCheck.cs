using System.Diagnostics;
using System.Text.Json;

namespace Hoodwin.Tests;

// Inspect only the visible page for one explicitly requested ordinary send. Record UI
// markers and content counts, without storing answer bodies, URLs or reasoning text.
internal static class ChatGptActivityLiveCheck
{
    const string Inspect = """
        (id => {
          if (!id || location.origin !== 'https://chatgpt.com') return {scope:'waiting'};
          const users = [...document.querySelectorAll('[data-message-author-role=user],[data-chatgpt-search-unit-key$=":user"]')];
          const key = e => e.getAttribute('data-chatgpt-search-message-ids') || e.getAttribute('data-message-id');
          const own = users.find(e => key(e) === id);
          if (!own) return {scope:'unbound'};
          const follows = (a,b) => !!(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
          const next = users.find(e => !own.contains(e) && follows(own,e));
          const turn = own.closest('[data-turn-key]');
          const root = turn || own.closest('main') || document.body;
          const visible = e => e.getClientRects().length && getComputedStyle(e).visibility !== 'hidden';
          const marks = new Set(), labels = new Set(), attrs = new Set(), surfaces = new Set();
          const marker = /think|reason|thought|search|brows|citation|source|imagegen|image-gen|generated-image|generating|progress|shimmer|streaming|tool-call|status|loading|preamble|activity/i;
          const statusText = /^(thinking(?:\s+(?:longer|harder))?|thought for|reasoning|searching(?: the web)?|searched(?: the web)?|web search|browsing|reading sources?|sources|creating (?:an |your )?image|generating (?:an |your )?image|image created|analyzing|working|researching|думаю|думал[аи]?|размышляю|поиск в (?:интернете|сети)|ищу|поиск|источники|создаю изображение|создание изображения|генерирую изображение|анализирую)(?=[\s.…,:0-9]|$)/i;
          function shape(e) {
            const chain = [];
            for (let n=e; n && n !== root && chain.length < 6; n=n.parentElement) {
              const keys = [...n.attributes].map(a=>a.name).filter(k=>k.startsWith('data-')||k.startsWith('aria-'));
              const classes = (n.getAttribute('class') || '').split(/\s+/).filter(s=>/^[a-zA-Z][\w-]{0,60}$/.test(s)).slice(0,5);
              chain.push(n.tagName.toLowerCase() + (keys.length ? '[' + keys.join(',') + ']' : '') + (classes.length ? '.' + classes.join('.') : ''));
            }
            return chain.join(' < ');
          }
          const otherPhase = /^(creating|generating|drawing|starting|rendering|refining|adding details|adding finishing touches|taking a little longer|processing|preparing|making|image generation|images? (?:created|ready)|running (?:code|python|analysis)|analy[sz](?:ed|ing) data|analy[sz]ed|analysis|using python|writing code|executing code|finished thinking|готовлю|рисую|генерирую|создаю|выполняю код)(?=[\s.…,:0-9]|$)/i;
          let answer = false, gallery = false, pixels = false, links = false;
          for (const e of root.querySelectorAll('*')) {
            if (own.contains(e) || !follows(own,e) || (next && !follows(e,next)) ||
                (turn && e.closest('[data-turn-key]') !== turn) ||
                e.closest('form,nav,aside,[data-message-author-role=user]') || !visible(e)) continue;
            const testId = e.getAttribute('data-testid') || '';
            if (testId === 'generated-image-gallery') gallery = true;
            if (e.tagName === 'IMG' && e.closest('[data-testid="generated-image-gallery"]') && e.naturalWidth) pixels = true;
            if (e.matches('.markdown,[class*="MarkdownRoot"]') && e.textContent.trim()) answer = true;
            if (e.matches('a[href^="https://"]')) links = true;
            if (testId && !/[a-f0-9]{16}/i.test(testId)) marks.add('testid=' + testId.slice(0,90));
            const cls = (e.getAttribute('class') || '').split(/\s+/).filter(s => marker.test(s) && /^[\w-]{2,80}$/.test(s));
            for (const c of cls) marks.add('class=' + c);
            for (const a of e.attributes) {
              if (!a.name.startsWith('data-') || !marker.test(a.name)) continue;
              if (/message-ids|search-unit-key|search-message/.test(a.name)) continue;
              attrs.add(a.name + (/^(true|false|active|running|pending|completed|streaming|thinking|searching|done|loading|idle)$/.test(a.value) ? '=' + a.value : ''));
            }
            if (e.closest('.markdown,[class*="MarkdownRoot"],[data-d-text-flow],pre,code')) continue;
            const control = e.closest('button,[role=button],[role=status],[aria-live],summary');
            const text = (e.getAttribute('aria-label') || (!e.childElementCount ? e.textContent : '') || '').trim();
            const matched = otherPhase.exec(text) || statusText.exec(text);
            if (matched) labels.add(matched[1] + ' @' + (control?.tagName || e.tagName) +
              (control?.getAttribute('data-testid') ? '/' + control.getAttribute('data-testid') : ''));
            if (matched || /image|shimmer|thinking|reasoning/i.test(testId)) surfaces.add(shape(e));
          }
          return {scope:turn?'keyed-turn':'between-user-messages', stop:[...document.querySelectorAll('[data-testid="stop-button"],button[aria-label="Stop generating"]')].some(visible),
            marks:[...marks].sort(), attrs:[...attrs].sort(), labels:[...labels].sort(), surfaces:[...surfaces].sort(), answer,gallery,pixels,links};
        })
        """;

    internal static async Task RunAsync(string directory, string kind, Action<string, bool> check)
    {
        var prompt = kind switch {
            "thinking" => "Solve this combinatorics problem carefully. How many length-12 strings on {A,B,C} use each letter exactly four times, have no equal adjacent letters, and start and end with different letters? Give the count and a short verification.",
            "search" => "Please use web search now. Look up the exact launch date of NASA's Lucy mission and the date of its Dinkinesh flyby on NASA's official website. Answer in one sentence with the source links.",
            "image" => "Please use the image generation tool to create and return one small illustration of an orange fox sitting beside a blue teacup on a plain white background, without text.",
            "analysis" => "Look up the launch year of Voyager 1 on NASA's official website using web search. Then use your Python data analysis tool to calculate the SHA-256 of bytes(range(256)) repeated that many times. Return the year, the hex digest and the NASA source.",
            _ => throw new ArgumentException("Choose thinking, search, image or analysis.")
        };
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var settings = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (settings.Scope != ChatGptProvider.SignedInAccount || settings.ConversationId is not { } chat)
            throw new InvalidOperationException("The selected conversation must use ChatGPT.");
        var pending = Path.Combine(profile, "user-journal.json");
        if (File.Exists(pending) && File.ReadAllText(pending).Trim() is not ("" or "null"))
            throw new IOException("An ordinary request is already in progress.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        using var host = new SetupBrowser(Path.Combine(profile, "browser-profile"));
        await host.InitializeAsync(token);
        await host.NavigateAsync("https://chatgpt.com/c/" + chat, token);
        var page = await host.ReadAsync(token);
        for (int i = 0; i < 80 && (page.State == "loading" || page.WaitingForThread); i++) {
            await Task.Delay(250, token);
            page = await host.ReadAsync(token);
        }
        check("Saved Hoodwin session and selected chat ready with an empty composer (" + page.State + ")",
            page.State == "signedIn" && !page.Draft && page.Path.TrimEnd('/') == "/c/" + chat);
        Console.WriteLine("Activity evidence: " + directory);
        var path = Path.Combine(directory, kind + "-activity.jsonl");
        var clock = Stopwatch.StartNew();
        void Record(object data) => File.AppendAllText(path, JsonSerializer.Serialize(new { ms = clock.ElapsedMilliseconds, data }) + Environment.NewLine);
        string? anchor = null, previous = null;
        bool submitted = false;
        bool digestMatches = false;
        string? expectedDigest = null;
        if (kind == "analysis") {
            var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            expectedDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Enumerable.Repeat(bytes, 1977).SelectMany(block => block).ToArray()));
        }
        (bool Text, string Media, bool Complete)? priorReceipt = null;
        var request = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "activity", prompt, chat);
        var send = host.SendUserAsync(request, update => {
            if (update.MayHaveSent && !submitted) { submitted = true; Record(new { submitted }); }
            if (update.MessageId != null && anchor == null) { anchor = update.MessageId; Record(new { anchored = true }); }
        }, reply => {
            if (expectedDigest != null) digestMatches = reply.Text.Contains(expectedDigest, StringComparison.OrdinalIgnoreCase);
            var state = (!string.IsNullOrWhiteSpace(reply.Text), string.Join(",", reply.Images.Select(i => i.State)), reply.GenerationComplete);
            if (priorReceipt != state) { priorReceipt = state; Record(new { textReceived = state.Item1, media = state.Item2, complete = state.Item3 }); }
        }, token);
        async Task Sample()
        {
            if (anchor == null) return;
            var json = await host.BrowserControl.CoreWebView2.ExecuteScriptAsync(Inspect + "(" + JsonSerializer.Serialize(anchor) + ")").WaitAsync(token);
            if (previous != json) { previous = json; Record(JsonSerializer.Deserialize<JsonElement>(json)); }
        }
        while (!send.IsCompleted) { await Sample(); await Task.Delay(180, token); }
        await send;
        await Sample();
        check("The owned ordinary turn finished", anchor != null && priorReceipt?.Complete == true);
        if (expectedDigest != null) check("The returned digest matches the local computation", digestMatches);
    }
}
