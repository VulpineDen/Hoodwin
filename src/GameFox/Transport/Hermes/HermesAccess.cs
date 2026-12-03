using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class HermesSignInRequired(string? mediaReason = null) : IOException("Sign in to this Hermes Webapp.")
{
    internal string? MediaReason { get; } = mediaReason;
}
internal sealed class HermesMediaFailure(string message) : IOException(message)
{
    internal const string TooLarge = "This image exceeds GameFox’s download limit.";

}
internal sealed class HermesAccess(string directory, HttpMessageHandler? handler = null) : IDisposable
{
    internal const string Protocol = "hermes-gateway-v1";
    internal const string AddressGuidance = "Enter a loopback HTTP or HTTPS Webapp URL. Remote connections require HTTPS.";
    const int JsonEnvelopeAllowanceBytes = 1024;
    const int MaxWebappJsonBytes = ResponseMedia.MaxBase64Characters + JsonEnvelopeAllowanceBytes;
    const int MaxMediaErrorBytes = 4096;
    readonly HttpClient http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static Uri? Endpoint(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.Scheme != "https" &&
            !(uri.Scheme == "http" && (uri.Host == "localhost" ||
              IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address)))) return null;
        return new(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    string Folder(Uri endpoint) => Path.Combine(directory, "hermes", Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri))));
    string GrantPath(Uri endpoint) => Path.Combine(Folder(endpoint), "webapp-grant");
    string SignedOutPath(Uri endpoint) => Path.Combine(Folder(endpoint), "signed-out");
    static HttpRequestMessage Request(Uri endpoint, HttpMethod method, string route)
    {
        var message = new HttpRequestMessage(method, new Uri(endpoint, route));
        message.Headers.Add("Origin", endpoint.GetLeftPart(UriPartial.Authority));
        return message;
    }

    string BrowserFolder(Uri endpoint) => Path.Combine(Folder(endpoint), "signin-profile");
    WebView2 NewBrowser(Uri endpoint) => new() { Dock = DockStyle.Fill,
        CreationProperties = new() { UserDataFolder = BrowserFolder(endpoint) } };

    async Task<JsonElement> ReadAsync(Uri endpoint, HttpMethod method, string route, CancellationToken token, bool media = false)
    {
        using var message = Request(endpoint, method, route);
        var grantFile = GrantPath(endpoint);
        var browserLogin = Directory.Exists(BrowserFolder(endpoint));
        if (File.Exists(grantFile))
        {
            try
            {
                var encrypted = await File.ReadAllBytesAsync(grantFile, token);
                var grant = ProtectedData.Unprotect(encrypted, Encoding.UTF8.GetBytes(endpoint.AbsoluteUri), DataProtectionScope.CurrentUser);
                message.Headers.Add("X-Hermes-Session-Token", Encoding.UTF8.GetString(grant));
                return await ReadResponseAsync(message, token, media);
            }
            catch (CryptographicException) when (browserLogin) { }
            catch (HermesSignInRequired) when (browserLogin) { }
            catch (CryptographicException) { throw new HermesSignInRequired(); }
        }
        if (browserLogin) return await BrowserRequestAsync(endpoint, method, message.RequestUri!, token, media);
        return await ReadResponseAsync(message, token, media);
    }

    // Chromium applies and rotates the Webapp's HttpOnly cookies. Only the API response enters the connector.
    async Task<JsonElement> BrowserRequestAsync(Uri endpoint, HttpMethod method, Uri url, CancellationToken token, bool media)
    {
        using var view = NewBrowser(endpoint);
        _ = view.Handle;
        await view.EnsureCoreWebView2Async().WaitAsync(token);
        var core = view.CoreWebView2;
        var context = new Uri(endpoint, "gamefox-auth-context");
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.AddWebResourceRequestedFilter(context.AbsoluteUri, CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (_, args) =>
        {
            // Supply the document locally; no Hermes transcript or application code runs in this view.
            args.Response = core.Environment.CreateWebResourceResponse(new MemoryStream("<!doctype html><title>GameFox</title>"u8.ToArray()),
                (int)HttpStatusCode.OK, "OK", "Content-Type: text/html\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; connect-src 'self'");
        };
        core.NavigationStarting += (_, args) => args.Cancel = args.Uri != context.AbsoluteUri;
        core.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess) loaded.TrySetResult();
            else loaded.TrySetException(new IOException("Could not open the Hermes sign-in context."));
        };
        core.WebMessageReceived += (_, args) =>
        {
            if (args.Source != context.AbsoluteUri) return;
            try { result.TrySetResult(JsonSerializer.Deserialize<JsonElement>(args.WebMessageAsJson)); }
            catch (JsonException ex) { result.TrySetException(ex); }
        };
        core.Navigate(context.AbsoluteUri);
        await loaded.Task.WaitAsync(token);
        var script = $$"""
            void (async () => {
              try {
                const response = await fetch({{JsonSerializer.Serialize(url.AbsoluteUri)}}, {
                  method: {{JsonSerializer.Serialize(method.Method)}}, credentials: "same-origin", redirect: "manual", cache: "no-store"
                });
                async function readBody(maxBytes) {
                  if (Number(response.headers.get("content-length")) > maxBytes) throw new RangeError();
                  const reader = response.body.getReader();
                  const chunks = [];
                  let size = 0;
                  for (;;) {
                    const {done, value} = await reader.read();
                    if (done) break;
                    size += value.byteLength;
                    if (size > maxBytes) { await reader.cancel(); throw new RangeError(); }
                    chunks.push(value);
                  }
                  return JSON.parse(await new Blob(chunks).text());
                }
                let body = null;
                if (response.ok) body = await readBody({{MaxWebappJsonBytes}});
                else if ({{JsonSerializer.Serialize(media)}} && response.status >= {{(int)HttpStatusCode.BadRequest}})
                  body = await readBody({{MaxMediaErrorBytes}}).catch(() => null);
                chrome.webview.postMessage({ status: response.status, redirect: response.type === "opaqueredirect", body });
              } catch (error) { chrome.webview.postMessage({ failed: true, tooLarge: error instanceof RangeError }); }
            })()
            """;
        await core.ExecuteScriptAsync(script).WaitAsync(token);
        var reply = await result.Task.WaitAsync(token);
        if (reply.Flag("redirect")) throw new HermesSignInRequired("Hermes redirected the image request.");
        if (media && reply.Flag("tooLarge")) throw new HermesMediaFailure(HermesMediaFailure.TooLarge);
        if (reply.Number("status") is not long status || reply.Flag("failed")) throw new IOException("Could not read the Hermes Webapp response. Check the URL and certificate.");
        CheckStatus((HttpStatusCode)status, media, reply.Member("body"));
        return reply.GetProperty("body");
    }

    static void CheckStatus(HttpStatusCode status, bool media, JsonElement error = default)
    {
        if (status is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices) return;
        var detail = error.Field("detail") ?? error.Field("message");
        var reason = media ? GatewayResponseImages.DescribeFailure("Hermes", status, detail) : null;
        if (media && status == HttpStatusCode.Forbidden && detail == "Path outside media roots")
            throw new HermesMediaFailure(reason!);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest)
            throw new HermesSignInRequired(reason);
        if (reason != null) throw new HermesMediaFailure(reason);
        throw new IOException($"Hermes Webapp returned HTTP {(int)status}. Check the URL and Webapp version.");
    }

    async Task<JsonElement> ReadResponseAsync(HttpRequestMessage message, CancellationToken token, bool media = false)
    {
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
        JsonElement error = default;
        if (media && response.StatusCode >= HttpStatusCode.BadRequest)
        {
            try
            {
                await response.Content.LoadIntoBufferAsync(MaxMediaErrorBytes, token);
                using var detail = await response.Content.ReadAsStreamAsync(token);
                error = await ReadJsonAsync(detail, token);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { }
        }
        CheckStatus(response.StatusCode, media, error);
        try { await response.Content.LoadIntoBufferAsync(MaxWebappJsonBytes, token); }
        catch (HttpRequestException ex) when (media && ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        { throw new HermesMediaFailure(HermesMediaFailure.TooLarge); }
        using var content = await response.Content.ReadAsStreamAsync(token);
        return await ReadJsonAsync(content, token);
    }

    internal Task<JsonElement> MediaAsync(Uri endpoint, string path, CancellationToken token) =>
        ReadAsync(endpoint, HttpMethod.Get, "api/media?path=" + Uri.EscapeDataString(path), token, media: true);

    static async Task<JsonElement> ReadJsonAsync(Stream content, CancellationToken token)
    {
        try { return await JsonSerializer.DeserializeAsync<JsonElement>(content, cancellationToken: token); }
        catch (JsonException) { throw new IOException("This address did not return the expected Hermes Gateway Webapp response."); }
    }

    internal async Task<JsonElement> ProfileModelAsync(Uri endpoint, string profile, CancellationToken token)
    {
        // Hermes publishes model capabilities even on dashboards that require sign-in.
        var route = "api/model/info?profile=" + Uri.EscapeDataString(profile);
        using var request = Request(endpoint, HttpMethod.Get, route);
        try { return await ReadResponseAsync(request, token); }
        catch (HermesSignInRequired) when (File.Exists(GrantPath(endpoint)) || Directory.Exists(BrowserFolder(endpoint)))
        {
            return await ReadAsync(endpoint, HttpMethod.Get, route, token);
        }
    }

    internal async Task<ClientWebSocket> DialAsync(Uri endpoint, CancellationToken token, bool explicitSignIn = false)
    {
        var reply = await ReadAsync(endpoint, HttpMethod.Post, "api/webapp/socket-ticket?socket=gateway", token);
        if (reply.Field("ticket") is not { Length: > 0 } ticket || !ticket.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new IOException("Hermes did not issue a Webapp socket ticket.");
        if (!explicitSignIn && File.Exists(SignedOutPath(endpoint))) throw new HermesSignInRequired();
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.AddSubProtocol(Protocol);
            socket.Options.AddSubProtocol("hermes-gateway-ticket." + ticket);
            socket.Options.SetRequestHeader("Origin", endpoint.GetLeftPart(UriPartial.Authority));
            var url = new UriBuilder(new Uri(endpoint, "api/ws?native_dial=browser")) { Scheme = endpoint.Scheme == "https" ? "wss" : "ws", Port = endpoint.Port };
            await socket.ConnectAsync(url.Uri, http, token);
            if (socket.SubProtocol != Protocol) throw new IOException("The endpoint did not negotiate the Hermes Gateway protocol.");
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    internal async Task RedeemAsync(Uri endpoint, string link, CancellationToken token)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var launch) || !endpoint.IsLoopback ||
            launch.GetLeftPart(UriPartial.Path) != new Uri(endpoint, "webapp/launch").AbsoluteUri ||
            launch.Query.Length != 0) throw new IOException("Paste a fresh launch link for the selected loopback Webapp.");
        var ticket = System.Web.HttpUtility.ParseQueryString(launch.Fragment.TrimStart('#'))["ticket"];
        const int LaunchTicketCharacters = 43;
        if (ticket?.Length != LaunchTicketCharacters || !ticket.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new IOException("The Hermes launch link is incomplete.");
        using var message = Request(endpoint, HttpMethod.Post, "webapp/window-session");
        message.Headers.Add("X-Hermes-Window-Ticket", ticket);
        var reply = await ReadResponseAsync(message, token);
        if (reply.Field("token") is not { Length: LaunchTicketCharacters } grant || !grant.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new IOException("Hermes did not confirm the launch link.");
        Directory.CreateDirectory(Folder(endpoint));
        var file = GrantPath(endpoint);
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(grant), Encoding.UTF8.GetBytes(endpoint.AbsoluteUri), DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(file + ".tmp", encrypted, token);
        WindowsFileReplacement.Commit(file);
        File.Delete(SignedOutPath(endpoint));
    }

    internal async Task ForgetSignInAsync(Uri endpoint)
    {
        if (Directory.Exists(BrowserFolder(endpoint)))
        {
            using var view = NewBrowser(endpoint);
            _ = view.Handle;
            await view.EnsureCoreWebView2Async();
            await view.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite);
        }
        var path = GrantPath(endpoint);
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        Directory.CreateDirectory(Folder(endpoint));
        File.WriteAllText(SignedOutPath(endpoint), "");
    }

    internal async Task<bool> SignInAsync(Uri endpoint, bool modal = false, CancellationToken token = default)
    {
        if (!modal && File.Exists(SignedOutPath(endpoint)))
        {
            try
            {
                using var socket = await DialAsync(endpoint, token, explicitSignIn: true);
                File.Delete(SignedOutPath(endpoint));
                return true;
            }
            catch (HermesSignInRequired) { /* Continue with the Webapp login. */ }
        }
        using var window = new GameFoxForm { Text = "Sign in to Hermes · " + endpoint.Authority, StartPosition = FormStartPosition.CenterParent };
        const int SignInWidth = 860, SignInHeight = 620;
        window.ClientSize = new(SignInWidth, SignInHeight);
        using var lifetime = new CancellationTokenSource();
        var instructions = new Label { AutoSize = true, Text = "Paste the one-use link from hermes webapp --no-open for this address." };
        var link = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, AccessibleName = "Hermes launch link" };
        var redeem = new Button { Text = "Use launch link", AutoSize = true };
        var web = new Button { Text = "Open Webapp sign-in", AutoSize = true };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
        const int LaunchFieldWidth = 600;
        link.Width = LaunchFieldWidth;
        if (endpoint.IsLoopback) panel.Controls.AddRange([instructions, link, redeem]);
        panel.Controls.Add(new Label { AutoSize = true, Text = "Use Webapp sign-in if this Gateway requires a dashboard login." });
        panel.Controls.Add(web);
        window.Controls.Add(panel);
        WebView2? view = null;
        string? failure = null;
        bool finishing = false;
        var finish = new Uri(endpoint, "gamefox-signin-complete");
        void CompleteSignIn(string? error = null)
        {
            if (lifetime.IsCancellationRequested || finishing) return;
            finishing = true;
            failure = error;
            window.BeginInvoke(() => { if (!window.IsDisposed) window.Close(); });
        }
        void Navigating(object? sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
            if (uri.GetLeftPart(UriPartial.Authority) == endpoint.GetLeftPart(UriPartial.Authority) &&
                System.Web.HttpUtility.ParseQueryString(uri.Query)["error"] is { Length: > 0 })
            {
                args.Cancel = true;
                CompleteSignIn("Hermes Webapp reported a sign-in error. Choose Sign in to try again.");
                return;
            }
            if (uri.GetLeftPart(UriPartial.Path).TrimEnd('/') == finish.AbsoluteUri ||
                uri.GetLeftPart(UriPartial.Path).TrimEnd('/') == endpoint.AbsoluteUri.TrimEnd('/'))
            {
                args.Cancel = true;
                CompleteSignIn();
            }
        }
        web.Click += async (_, _) =>
        {
            web.Enabled = false;
            try
            {
                view = NewBrowser(endpoint);
                window.Controls.Add(view);
                view.BringToFront();
                await view.EnsureCoreWebView2Async();
                if (lifetime.IsCancellationRequested) return;
                view.CoreWebView2.NavigationStarting += Navigating;
                view.CoreWebView2.NavigationCompleted += (_, args) =>
                {
                    if (!args.IsSuccess || args.HttpStatusCode >= (int)HttpStatusCode.BadRequest)
                        CompleteSignIn(args.HttpStatusCode >= (int)HttpStatusCode.BadRequest
                            ? $"Hermes Webapp sign-in returned HTTP {args.HttpStatusCode}."
                            : "Could not load the Hermes sign-in page. " + args.WebErrorStatus);
                };
                var authApi = new Uri(endpoint, "api/auth/");
                var authPage = new Uri(endpoint, "auth/");
                view.CoreWebView2.WebResourceResponseReceived += (_, args) =>
                {
                    if (args.Response.StatusCode >= (int)HttpStatusCode.BadRequest && args.Request.Method == "POST" &&
                        Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) && (authApi.IsBaseOf(uri) || authPage.IsBaseOf(uri)))
                        CompleteSignIn($"Hermes Webapp sign-in returned HTTP {args.Response.StatusCode}.");
                };
                view.CoreWebView2.Navigate(new Uri(endpoint, "login?next=" + Uri.EscapeDataString(finish.AbsolutePath)).AbsoluteUri);
            }
            catch (Exception) when (lifetime.IsCancellationRequested) { }
            catch (Exception) { CompleteSignIn("Could not open the Hermes sign-in window."); }
        };
        redeem.Click += async (_, _) =>
        {
            redeem.Enabled = false;
            try { await RedeemAsync(endpoint, link.Text.Trim(), lifetime.Token); CompleteSignIn(); }
            catch (Exception) when (lifetime.IsCancellationRequested) { }
            catch (Exception) { CompleteSignIn("Could not redeem the link. Request a fresh one for this Webapp."); }
        };
        window.FormClosing += (_, _) =>
        {
            lifetime.Cancel();
            if (view?.CoreWebView2 != null) view.CoreWebView2.NavigationStarting -= Navigating;
        };
        if (modal) window.ShowDialog();
        else
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.FormClosed += (_, _) => closed.TrySetResult();
            window.Show(Form.ActiveForm);
            using var registration = token.Register(window.Close);
            await closed.Task;
        }
        if (failure != null) throw new IOException(failure);
        if (finishing && File.Exists(SignedOutPath(endpoint))) File.Delete(SignedOutPath(endpoint));
        return finishing;
    }

    public void Dispose() => http.Dispose();
}
