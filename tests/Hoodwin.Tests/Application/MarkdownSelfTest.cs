using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using W = System.Windows;
using D = System.Windows.Documents;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using I = System.Windows.Input;

internal static class MarkdownSelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    internal const string Sample = "# Combat advice\n\nUse **cover** and *flanking*. Keep `a * b` literal.\n\n1. Move to cover\n2. Check ammunition\n   - Reload safely\n\n| Weapon | Damage | Use |\n| --- | --- | --- |\n| **Rifle** | 30 | Medium range |\n| Pistol | 12 | Close range |\n\n[Guide](https://example.com/guide)\n\n---\n\nLast paragraph.\nSecond line.";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("markdown: " + name, pass);
        var model = MarkdownPresentation.Parse(Sample, true);
        Check("parser keeps emphasis, code and ordered/nested list markers", model.Blocks.Any(b => b.Spans.Any(s => s.Bold && s.Text == "cover")) &&
            model.Blocks.Any(b => b.Spans.Any(s => s.Italic && s.Text == "flanking")) && model.Blocks.Any(b => b.Text.Contains("a * b")) &&
            model.Blocks.Any(b => b.Text.StartsWith("2. ")) && model.Blocks.Any(b => b.Text.Contains("• Reload")));
        Check("pipe tables preserve cells and header relationships", model.Blocks.Single(b => b.Kind == "table").Rows is { Length: 3 } rows && rows[0].Length == 3 && rows[1][1].Single().Text == "30");
        Check("link URLs remain visible text", model.Blocks.Any(b => b.Text.Contains("Guide (https://example.com/guide)")));
        var light = MarkdownPresentation.Parse(Sample, true, true);
        Check("light notification keeps emphasis and lists but explicitly defers tables", light.Blocks.All(b => b.Kind != "table") && light.Blocks.Any(b => b.Text.Contains("Table · open full chat")) && light.Blocks.Any(b => b.Spans.Any(s => s.Bold)));
        Check("incomplete Markdown never hides the unfinished content", MarkdownPresentation.Parse("**unfinished", true).Blocks.Any(b => b.Text.Contains("unfinished")));
        Check("combined emphasis retains both styles", MarkdownPresentation.Parse("***both***", true).Blocks.Single().Spans.Any(s => s.Bold && s.Italic));
        var deeplyNested = string.Concat(Enumerable.Repeat("> ", 200)) + "Still visible";
        var deep = MarkdownPresentation.Parse(deeplyNested, true);
        Check("deep input falls back without losing text or crashing", deep.Blocks.Any(b => b.Text.Contains("Still visible")));
        Check("HTML and image syntax cannot create active elements", MarkdownPresentation.Parse("<script>alert(1)</script> ![image](https://example.com/x.png)", true).Blocks.All(b => b.Kind != "image"));
        var oversized = new string('x', MarkdownPresentation.MaxSource + 1);
        Check("oversized source has an explicit lossless fallback", MarkdownPresentation.Parse(oversized, true) is { Fallback: true } large && large.Blocks.Last().Text == oversized);
        string? copied = null;
        var text = new RichResponseText(copy: value => copied = value);
        var window = new W.Window { Title = "Hoodwin local Markdown fixture", Width = 620, Height = 660,
            Left = -2000, ShowActivated = false, ShowInTaskbar = false,
            Background = new M.SolidColorBrush(M.Color.FromRgb(17, 23, 34)), Content = new C.ScrollViewer { Content = text, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto } };
        try {
            window.Show(); text.UpdateText(Sample, true); await Ready(text); window.UpdateLayout();
            Check("WPF document uses a table and styled runs", text.Document.Blocks.OfType<D.Table>().Count() == 1 &&
                Runs(text.Document).Any(r => r.Text == "cover" && r.FontWeight == W.FontWeights.Bold));
            Check("no hyperlink objects or embedded image controls are created", !Elements(text.Document).OfType<D.Hyperlink>().Any() && !Elements(text.Document).OfType<D.BlockUIContainer>().Any());
            text.SelectAll(); I.ApplicationCommands.Copy.Execute(null, text);
            Check("copy preserves paragraphs lists and table cells without Markdown markup", copied != null && copied.Contains("1. Move") && copied.Contains("• Reload") && copied.Contains("Rifle") && copied.Contains("30") && copied.Contains('\t') && copied.Contains("\r\n") && !copied.Contains("**") && !copied.Contains("| ---"));
            var selection = text.Selection.Text;
            text.UpdateText(Sample + "\n\nStreaming **tail**", true); await Task.Delay(150);
            Check("streaming holds selected contents stable", text.Selection.Text == selection && !text.Text.Contains("Streaming"));
            text.Selection.Select(text.Document.ContentStart, text.Document.ContentStart); await Ready(text);
            Check("clearing selection applies latest streamed formatting", text.Text.Contains("Streaming tail") && Runs(text.Document).Any(r => r.Text == "tail" && r.FontWeight == W.FontWeights.Bold));
            var leading = text.Document.Blocks.FirstBlock;
            text.UpdateText(Sample + "\n\nStreaming **tail** grows", true); await Ready(text);
            Check("unchanged leading document blocks retain identity", ReferenceEquals(leading, text.Document.Blocks.FirstBlock));
            text.ContextMenu.IsOpen = true; await Task.Delay(30);
            var before = text.Text; text.UpdateText(Sample + "\n\nMenu change", true); await Task.Delay(120);
            Check("the Copy-only menu freezes the displayed snapshot", text.ContextMenu.Items.Count == 1 && text.Text == before);
            text.ContextMenu.IsOpen = false; await Ready(text);
            var table = text.Document.Blocks.OfType<D.Table>().Single();
            window.Width = 340; window.UpdateLayout(); await Task.Delay(40); window.UpdateLayout();
            Check("narrow table retains columns and offers horizontal range", table.Columns.Count == 3 && text.ExtentWidth > text.ViewportWidth + 30);
            Render(window, Path.Combine(directory, "markdown-narrow.png"));
            window.Width = 780; window.UpdateLayout(); await Task.Delay(40); window.UpdateLayout();
            Check("wide layout retains the same table cells", table.RowGroups[0].Rows.Count == 3 && text.ExtentWidth <= text.ViewportWidth + 5);
            Render(window, Path.Combine(directory, "markdown-wide.png"));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            text.UpdateText(string.Join("\n\n", Enumerable.Repeat("Paragraph with **bold** and *italic* text.", 250)), true); await Ready(text); window.UpdateLayout(); timer.Stop();
            Check("250 paragraphs parse and lay out within the local 2 second budget", timer.Elapsed < TimeSpan.FromSeconds(2));
            File.WriteAllText(Path.Combine(directory, "markdown-timing.json"), JsonSerializer.Serialize(new { paragraphs = 250, elapsedMs = timer.Elapsed.TotalMilliseconds }));
            text.UpdateText(Sample, true); text.ReleaseText(); await Task.Delay(180);
            Check("recycling cancels stale parse results and releases document content", text.Text == "" && text.Document.Blocks.Count == 0);
            text.UpdateText(oversized + "LAST_PAGE", true); await Ready(text); window.UpdateLayout();
            Check("oversized fallback bounds realized text instead of laying out the whole source", text.Text.Length < 17000 && text.Text.Contains("Large response"));
            for (int i = 0; i < 17; i++) {
                var next = Elements(text.Document).OfType<C.Button>().First(b => Equals(b.Content, "Next part"));
                if (!next.IsEnabled) break;
                next.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
            }
            Check("all oversized source remains reachable by explicit paging", text.Text.Contains("LAST_PAGE"));
        } finally { text.ReleaseText(); window.Close(); }
        using var popupBuffer = new HistoryBuffer(Path.Combine(directory, "popup-buffer"));
        var toast = new ResponseToast();
        try {
            var turn = new ChatTurn("rich-toast", Chat, "Question") { Response = Sample, ResponseMarkdown = true };
            popupBuffer.Add(turn);
            toast.Show(); toast.Present(turn, true, "Ctrl+Alt+F9", 1920, 1080, AgentIdentity.Fallback, popupBuffer);
            var body = MemorySelfTest.Visuals(toast).OfType<RichResponseText>().Single(); await Ready(body); await Task.Delay(80); toast.UpdateLayout();
            Check("real toast renders light emphasis and an explicit table placeholder", Runs(body.Document).Any(r => r.FontWeight == W.FontWeights.Bold) &&
                body.Text.Contains("Table · open full chat") && !body.Document.Blocks.OfType<D.Table>().Any() && !toast.IsHitTestVisible && toast.Height > 160);
            turn.Response = "**Use cover** and *flank*.\n\n- Reload safely\n- Check ammunition";
            toast.Present(turn, true, "Ctrl+Alt+F9", 1920, 1080, AgentIdentity.Fallback, popupBuffer); await Ready(body); await Task.Delay(80); toast.UpdateLayout();
            Render(toast, Path.Combine(directory, "markdown-toast.png"));
            turn.Response += "\n\n" + string.Join("\n\n", Enumerable.Repeat("**More** *streamed* text", 50));
            toast.Present(turn, true, "Ctrl+Alt+F9", 640, 480, AgentIdentity.Fallback, popupBuffer); await Ready(body); await Task.Delay(80); toast.UpdateLayout();
            Check("formatted toast grows within bounds and follows its streamed tail", toast.Height <= 264 && toast.ShowingTail);
        } finally { toast.Close(); }
        await Storage(directory, Check);
        await Dom(directory, Check);
    }
    internal static async Task Ready(RichResponseText view)
    {
        for (int i = 0; i < 400 && view.HasPendingUpdate; i++) await Task.Delay(10);
        if (view.HasPendingUpdate) throw new TimeoutException("Markdown view did not settle");
    }
    static IEnumerable<W.DependencyObject> Elements(W.DependencyObject node)
    {
        yield return node;
        foreach (var child in W.LogicalTreeHelper.GetChildren(node).OfType<W.DependencyObject>()) foreach (var item in Elements(child)) yield return item;
    }
    static IEnumerable<D.Run> Runs(W.DependencyObject node) => Elements(node).OfType<D.Run>();
    static void Render(W.Window window, string file)
    {
        var bitmap = new M.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(file); encoder.Save(stream);
    }
    static async Task Storage(string directory, Action<string, bool> check)
    {
        using var buffer = new HistoryBuffer(Path.Combine(directory, "rich-session"), new(1500, 100000));
        var first = new ChatTurn("rich", Chat, "Question") { Response = Sample, ResponseMarkdown = true, Complete = true };
        buffer.Add(first); buffer.Add(new("latest", Chat, "Latest")); await buffer.TrimAsync();
        check("text spill keeps the formatting discriminator", !first.TextResident && first.ResponseMarkdown);
        await buffer.LoadTextAsync(first, CancellationToken.None);
        check("paged-in source preserves exact Markdown and format", first.Response == Sample && first.ResponseMarkdown);
        var archive = new DurableHistory(Path.Combine(directory, "rich-archive")); await archive.SaveAsync(buffer, [first]);
        using var restoredBuffer = await ArchivedTurnsFixture.LoadAsync(archive, 10);
        var restored = restoredBuffer.Turns.Single();
        check("durable restore preserves new formatted content without image loading", restored.Response == Sample && restored.ResponseMarkdown && restored.ResponseImages.Length == 0);
    }
    static async Task Dom(string directory, Action<string, bool> check)
    {
        const string html = "<!doctype html><main></main><form data-composer-placement='thread'><div id='prompt-textarea' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>";
        using var browser = new SetupBrowser(Path.Combine(directory, "rich-profile"), configure: core => {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html");
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await browser.InitializeAsync(timeout.Token); await browser.NavigateAsync("https://chatgpt.com/c/" + Chat, timeout.Token);
        string adapter = BrowserScripts.Service;
        string answer = "<h2>Advice</h2><p>Use <strong>cover</strong> and <em>flank</em>.<br>Next line.</p><ol start='3'><li>Move<ul><li>Quietly</li></ul></li><li>Fire</li></ol><table><tr><th>Weapon</th><th>Damage</th></tr><tr><td>Rifle</td><td>30</td></tr></table><p><a href='https://example.com/guide'>Guide</a></p><pre><code>a * b\n| literal |</code><button>Copy code</button></pre>";
        async Task<JsonElement> Read(string wrapper, string body, string id = "u1", string kind = "user") {
            string Turn(string messageId, string responseWrapper, string response) =>
                "<article data-turn-key='" + messageId + "'><div data-message-author-role='user' data-message-id='" + messageId + "'>Question</div><div data-message-author-role='assistant'><h4 class='sr-only'>ChatGPT said:</h4><div class='" + responseWrapper + "'>" + response + "</div></div><button data-testid='copy-turn-action-button'>Copy</button></article>";
            var initial = id == "u2" ? Turn("u1", wrapper, body) : Turn("baseline-user", "markdown", "<p>Previous reply</p>");
            var submitted = id == "u2" ? Turn("u2", "markdown", "<p>Other **literal**</p>") : Turn(id, wrapper, body);
            var core = browser.BrowserControl.CoreWebView2;
            await core.ExecuteScriptAsync("delete window.__hoodwinActiveExchange;document.querySelector('main').innerHTML=" + JsonSerializer.Serialize(initial) +
                ";document.querySelector('#prompt-textarea').replaceChildren();window.markdownSends=0;document.querySelector('[data-testid=send-button]').onclick=()=>{window.markdownSends++;document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(submitted) + ")}");
            var operationId = Guid.NewGuid().ToString("N");
            async Task<JsonElement> Call(string action, bool mayHaveSent = false, string? messageId = null) {
                var payload = JsonSerializer.Serialize(new { action, operationId, mayHaveSent, id = "fixture", text = "Question", conversationId = Chat, messageId, kind });
                return JsonSerializer.Deserialize<JsonElement>(await core.ExecuteScriptAsync(adapter + "(" + payload + ")"));
            }
            var baseline = await Call("inspect");
            if (baseline.GetProperty("state").GetString() != "baseline") throw new IOException("Markdown fixture did not establish an active baseline.");
            if ((await Call("prepare")).GetProperty("state").GetString() != "prepared") throw new IOException("Markdown fixture did not prepare its current send.");
            if ((await Call("send")).GetProperty("state").GetString() != "clicked") throw new IOException("Markdown fixture did not click its current Send.");
            var anchored = await Call("inspect", mayHaveSent: true);
            if (!anchored.TryGetProperty("messageId", out var owned) || owned.GetString() != id)
                throw new IOException("Markdown fixture did not anchor its newly submitted turn.");
            if (id == "u1") {
                // Once this current operation owns its turn, a later adjacent
                // message must not contribute text to the associated rich answer.
                await core.ExecuteScriptAsync("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(Turn("u2", "markdown", "<p>Other **literal**</p>")) + ")");
            }
            var result = await Call("inspect", mayHaveSent: true, messageId: id);
            if (await core.ExecuteScriptAsync("window.markdownSends") != "1") throw new IOException("Markdown fixture dispatched an unexpected number of sends.");
            return result;
        }
        foreach (var wrapper in new[] { "markdown", "MarkdownRoot-fixture" }) {
            var result = await Read(wrapper, answer); var source = result.GetProperty("text").GetString()!;
            var parsed = MarkdownPresentation.Parse(source, true);
            check("DOM " + wrapper + " preserves emphasis tables and list numbering", result.GetProperty("contentFormat").GetString() == "markdown" &&
                parsed.Blocks.Any(b => b.Kind == "table") && parsed.Blocks.Any(b => b.Spans.Any(s => s.Bold && s.Text == "cover")) && parsed.Blocks.Any(b => b.Text.StartsWith("3. ")));
            check("DOM " + wrapper + " excludes speaker and code controls without losing literals", !source.Contains("ChatGPT said") && !source.Contains("Copy code") && parsed.Blocks.Any(b => b.Text.Contains("a * b")));
        }
        var second = await Read("markdown", answer, "u2");
        check("repeated user messages cannot mix adjacent rich answers", second.GetProperty("messageId").GetString() == "u2" && !second.GetProperty("text").GetString()!.Contains("Rifle"));
        var dil = await Read("MarkdownRoot-fixture", "<p><span data-d-default-strong>Bold</span> and <span data-d-font-style='italic'>Italic</span> <span data-d-weight='semibold' data-d-font-style='italic'>Both</span></p>");
        var dilModel = MarkdownPresentation.Parse(dil.GetProperty("text").GetString()!, true);
        check("live DIL semantic attributes preserve bold italic and combined styles", dilModel.Blocks.Any(b => b.Spans.Any(s => s.Text == "Bold" && s.Bold)) &&
            dilModel.Blocks.Any(b => b.Spans.Any(s => s.Text == "Italic" && s.Italic)) && dilModel.Blocks.Any(b => b.Spans.Any(s => s.Text == "Both" && s.Bold && s.Italic)));
        var specialTable = await Read("markdown", "<table><tr><th>A</th><th>B</th></tr><tr><td><code>a | b</code></td><td>One<br>Two</td></tr></table>");
        var specialRows = MarkdownPresentation.Parse(specialTable.GetProperty("text").GetString()!, true).Blocks.Single(b => b.Kind == "table").Rows!;
        File.WriteAllText(Path.Combine(directory, "markdown-cell-fixture.json"), JsonSerializer.Serialize(new { source = specialTable.GetProperty("text").GetString(), rows = specialRows }));
        check("code pipes and multiline cells do not create spurious columns", specialRows[1].Length == 2 && string.Concat(specialRows[1][0].Select(s => s.Text)).Contains("a | b") && string.Concat(specialRows[1][1].Select(s => s.Text)).Contains("\n"));
        var service = await Read("markdown", "<p>HOODWIN_OK fixture</p><p>HOODWIN_NAME &quot;Nova&quot;</p>", kind: "connection");
        check("service acknowledgements stay plain and complete", service.GetProperty("text").GetString()!.Contains("HOODWIN_OK fixture") && !service.TryGetProperty("contentFormat", out _));
        var fallback = await Read("missing-root", "Plain *literal* text");
        check("missing Markdown root falls back visibly without interpreting plain markers", fallback.GetProperty("contentFormat").GetString() == "plain" && fallback.GetProperty("text").GetString()!.Contains("*literal*"));
    }
}
