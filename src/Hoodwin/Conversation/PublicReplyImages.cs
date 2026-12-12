using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;

// The ordinary conversation owns URL resolution. Transports can also supply their own
// decoded fallback for an embedded browser image that cannot be fetched anonymously.
internal static class PublicReplyImages
{
    const int MaxConcurrentDownloads = 3, MaxRedirects = 5, ReadBufferBytes = 64 * 1024;
    static readonly TimeSpan ImageTimeout = TimeSpan.FromSeconds(12);
    static readonly ProductInfoHeaderValue Product = new("Hoodwin", typeof(PublicReplyImages).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    static readonly ProductInfoHeaderValue ProductContact = new($"({ProjectLinks.GitHubPage.AbsoluteUri})");
    static readonly HttpClient Client = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectCallback = ConnectPublicAsync
    });

    internal static Uri? Address(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.UserInfo.Length == 0 && !url.IsLoopback && url.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? url : null;

    // Connect to the validated IP itself, including after redirects and DNS changes.
    static readonly IPNetwork[] NonPublicV4 = [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"), IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("240.0.0.0/4")
    ];
    static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    static readonly IPNetwork[] NonPublicV6 = [IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"), IPNetwork.Parse("3fff::/20")];
    static bool IsPublic(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork
        ? !NonPublicV4.Any(range => range.Contains(ip))
        : GlobalV6.Contains(ip) && !NonPublicV6.Any(range => range.Contains(ip));

    static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token);
        var allowed = addresses.Where(IsPublic).ToArray();
        if (allowed.Length == 0) throw UiMessage.Resource("ImageNonPublic").AsException(text => new HttpRequestException(text));
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try {
            await socket.ConnectAsync(allowed, endpoint.Port, token);
            return new NetworkStream(socket, ownsSocket: true);
        } catch { socket.Dispose(); throw; }
    }

    internal static async Task ResolveAsync(ResponseContent response, ProviderScope scope, Action<ResponseContent> publish,
        CancellationToken token, HttpClient? client = null)
    {
        bool hasMarkdownImages = response.Markdown && response.Text.Contains("![", StringComparison.Ordinal);
        if (!hasMarkdownImages && !response.Images.Any(image => image.PublicSource != null)) return;
        var slots = response.Images.ToList();
        var references = slots.Where(image => image.PublicSource != null).Select(image => image.PublicSource!.AbsoluteUri)
            .ToHashSet(StringComparer.Ordinal);
        if (hasMarkdownImages)
        {
            var links = await Task.Run(() => MarkdownPresentation.ImageReferences(response.Text).ToArray(), token);
            var ids = slots.Select(image => image.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var link in links)
            {
                var url = Address(link.Url);
                if (url != null && !references.Add(url.AbsoluteUri)) continue;
                // A Codex file reference without a generated output has always had an unavailable slot.
                if (url == null && (scope.ProviderId != CodexProvider.Id || response.Images.Length != 0)) continue;
                string id = "web-markdown-" + link.Span.Start;
                while (!ids.Add(id)) id += "-";
                slots.Add(new ReceivedImage(id, url == null ? "unavailable" : "loading") {
                    PublicSource = url, TextOffset = link.Span.Start });
            }
        }
        var images = slots.OrderBy(image => image.TextOffset).ToArray();
        var downloads = images.Select((image, index) => (image, index)).Where(x => x.image.PublicSource != null).ToArray();
        if (downloads.Length == 0 && slots.Count == response.Images.Length) return;
        void Publish() => publish(response with { Images = [.. images] });
        foreach (var (image, index) in downloads) images[index] = new(image.Id, "loading");
        Publish();
        // Batch size limits outstanding buffers, never the number of images in a reply.
        foreach (var batch in downloads.Chunk(MaxConcurrentDownloads))
        {
            token.ThrowIfCancellationRequested();
            var pending = batch.Select(slot => ResolveSlotAsync(slot.image, slot.index)).ToList();
            while (pending.Count != 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                var (index, image) = await done;
                token.ThrowIfCancellationRequested();
                images[index] = image;
                Publish();
            }
        }
        async Task<(int, ReceivedImage)> ResolveSlotAsync(ReceivedImage image, int index)
        {
            var result = await ReadAsync(image, client ?? Client, token);
            if (result.State == "ready" || response.ReadRenderedImage == null) return (index, result);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(ImageTimeout);
            try { result = await response.ReadRenderedImage(image, deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException
                or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException
                or System.Runtime.InteropServices.COMException) { }
            return (index, result);
        }
    }

    static async Task<ReceivedImage> ReadAsync(ReceivedImage source, HttpClient client, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ImageTimeout);
        try
        {
            var url = source.PublicSource!;
            for (int redirects = 0; redirects <= MaxRedirects; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("image/*");
                request.Headers.UserAgent.Add(Product);
                request.Headers.UserAgent.Add(ProductContact);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (response.Headers.Location is not { } next || !Uri.TryCreate(url, next, out var target) ||
                        Address(target.AbsoluteUri) == null) break;
                    url = target;
                    continue;
                }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > ImageSelection.MaxBytes) break;
                using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                using var output = new MemoryStream();
                var buffer = new byte[ReadBufferBytes];
                int n;
                while ((n = await stream.ReadAsync(buffer, deadline.Token)) > 0)
                {
                    if (output.Length + n > ImageSelection.MaxBytes) throw UiMessage.Resource("BigReplyImage").AsException(text => new InvalidDataException(text));
                    output.Write(buffer, 0, n);
                }
                return await Task.Run(() => ReceivedImage.FromBytes(source.Id, output.ToArray()), deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or FormatException
            or ArgumentException or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        token.ThrowIfCancellationRequested();
        return new(source.Id, "unavailable");
    }
}
