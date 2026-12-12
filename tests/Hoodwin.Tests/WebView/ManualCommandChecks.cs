#if HOODWIN_SHARED_PROFILE && HOODWIN_LOCALIZATION
using Hoodwin.Localization;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class ManualCommandChecks
{
    const string Page = """
        <main></main><form><div id="prompt-textarea" contenteditable="true"></div>
        <button type="button" data-testid="send-button">Send</button></form>
        <script>
        history.replaceState({}, '', '/c/12345678-1234-1234-1234-123456789abc');
        window.clicks = 0;
        document.querySelector('button').onclick = () => {
          const n = ++window.clicks, editor = document.querySelector('#prompt-textarea');
          const turn = document.createElement('article');
          turn.dataset.turnKey = n;
          turn.innerHTML = '<div data-message-author-role="user"></div><div data-message-author-role="assistant"></div>';
          turn.firstChild.dataset.messageId = 'user-' + n;
          turn.firstChild.textContent = editor.innerText;
          turn.lastChild.dataset.messageId = 'answer-' + n;
          turn.lastChild.textContent = 'Reply ' + n;
          editor.replaceChildren();
          document.querySelector('main').append(turn);
        };
        </script>
        """;

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var profile = new HoodwinProfile(Path.Combine(directory, "manual-command-fixture"));
        using var form = new NovaForm(profile, minimized: false) { Opacity = 0, ShowInTaskbar = false };
        var controls = Descendants(form).ToArray();
        var browser = controls.OfType<WebView2>().Single();
        browser.CoreWebView2InitializationCompleted += (_, e) => {
            if (!e.IsSuccess) return;
            var core = browser.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, request) => {
                string html = request.Request.Uri == "https://chatgpt.com/" ? Page : "";
                request.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    html.Length > 0 ? 200 : 404, "Offline fixture", "Content-Type: text/html; charset=utf-8");
            };
        };
        form.StartTransport();
        form.Show();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        async Task Until(Func<Task<bool>> condition)
        {
            while (!await condition()) await Task.Delay(50, timeout.Token);
        }
        await Until(() => Task.FromResult(browser.Source?.AbsolutePath.StartsWith("/c/") == true));
        var core = browser.CoreWebView2;
        string commands = Path.Combine(profile.ManualTransport, "commands");
        string finished = Path.Combine(profile.ManualTransport, "transport-evidence", "last-result.json");
        async Task<JsonElement> Command(string op, string comment = "")
        {
            var response = Path.Combine(commands, "response.json");
            File.Delete(response);
            File.WriteAllText(Path.Combine(commands, "request.json"), JsonSerializer.Serialize(new { op, comment }));
            await Until(() => Task.FromResult(File.Exists(response)));
            return JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(response));
        }
        async Task Complete(int n)
        {
            await Until(async () => await core.ExecuteScriptAsync("window.clicks") == n.ToString());
            await core.ExecuteScriptAsync($"document.querySelector('[data-turn-key=\"{n}\"]').insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>')");
            await Until(() => Task.FromResult(File.Exists(finished) &&
                JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(finished)).GetProperty("anchorMessageId").GetString() == "user-" + n));
        }
        Button ButtonFor(string key) => controls.OfType<Button>().Single(b => b.Text == UiLanguage.Get(key));
        ButtonFor("UseOpenChat").PerformClick();
        controls.OfType<TextBox>().Single(box => !box.ReadOnly).Text = "First synthetic question";
        ButtonFor("Send").PerformClick();
        ButtonFor("Send").PerformClick();
        await Until(async () => await core.ExecuteScriptAsync("window.clicks") == "1");
        var duplicate = await Command("send", "Rejected synthetic question");
        var clear = await Command("clear_image");
        var panel = await Command("panel");
        check("manual overlapping Send and Clear leave the original observer and anchor active",
            !duplicate.GetProperty("ok").GetBoolean() && !clear.GetProperty("ok").GetBoolean() &&
            panel.GetProperty("busy").GetBoolean() && panel.GetProperty("anchorMessageId").GetString() == "user-1" &&
            await core.ExecuteScriptAsync("window.clicks") == "1");
        await Complete(1);
        var first = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(finished));
        var next = await Command("send", "Second synthetic question");
        await Complete(2);
        var second = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(finished));
        check("manual sends finish with distinct receipts and only two native clicks",
            first.GetProperty("result").GetString() == "complete" && second.GetProperty("result").GetString() == "complete" &&
            next.GetProperty("testId").GetString() == second.GetProperty("testId").GetString() &&
            first.GetProperty("testId").GetString() != second.GetProperty("testId").GetString() &&
            File.ReadAllText(Path.Combine(profile.ManualTransport, "last-reply.txt")) == "Reply 2" &&
            await core.ExecuteScriptAsync("window.clicks") == "2");
    }

    static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
}
#endif
