using System.Buffers.Text;
using System.Net.Http;

internal static class HermesResponseImages
{
    static readonly ImageNotice InvalidImage = new("HermesImageDecode");
    internal static async Task PublishAsync(string answer, HermesAccess access, Uri endpoint,
        Action<ResponseContent> update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var paths = new List<string>();
        var offsets = new List<int>();
        var caption = GatewayImageDirectives.Extract(answer, paths, offsets);
        await GatewayResponseImages.PublishAsync(caption, offsets, "hermes", update,
            (index, id, budget) => DownloadAsync(id, paths[index], endpoint, access, budget, token), token);
    }

    static ReceivedImage Unavailable(string id, ImageNotice reason) => reason.Missing(id);

    static async Task<ReceivedImage> DownloadAsync(string id, string path, Uri endpoint, HermesAccess access,
        CancellationToken budget, CancellationToken caller)
    {
        try
        {
            budget.ThrowIfCancellationRequested();
            // The path is opaque input to the media API of the Gateway that owns this turn.
            var reply = await access.MediaAsync(endpoint, path, budget);
            return await Task.Run(() => Decode(id, reply.Field("data_url")), budget);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { return Unavailable(id, new(caller.IsCancellationRequested ? "ImageCancelled" : "HermesImageTimeout")); }
        catch (HermesMediaFailure ex) { return Unavailable(id, ex.Notice); }
        catch (HermesSignInRequired ex)
        { return Unavailable(id, ex.MediaReason ?? new("ImageSignIn")); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or NotSupportedException or ArgumentException
            or System.Runtime.InteropServices.COMException)
        { return Unavailable(id, InvalidImage); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException)
        { return Unavailable(id, new("HermesImageRead")); }
    }

    static ReceivedImage Decode(string id, string? dataUrl)
    {
        int comma = dataUrl?.IndexOf(',') ?? -1;
        if (comma < 0) return Unavailable(id, InvalidImage);
        if (dataUrl![..comma] is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64"
            or "data:image/webp;base64" or "data:image/bmp;base64" or "data:image/x-icon;base64"))
            return Unavailable(id, new("HermesFormatFail"));
        var remaining = ImageSelection.MaxBytes;
        if (dataUrl.Length - comma - 1 > Base64.GetMaxEncodedToUtf8Length(remaining)) return Unavailable(id, HermesMediaFailure.TooLarge);
        var decoded = ReceivedImage.FromBytes(id, Convert.FromBase64String(dataUrl[(comma + 1)..]));
        return decoded.State == "ready" ? decoded : Unavailable(id, HermesMediaFailure.TooLarge);
    }

}
