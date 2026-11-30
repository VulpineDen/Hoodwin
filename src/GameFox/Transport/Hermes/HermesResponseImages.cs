using System.Buffers.Text;
using System.Net.Http;

internal static class HermesResponseImages
{
    const string InvalidImage = "GameFox could not decode the image returned by Hermes.";
    internal static async Task PublishAsync(string answer, HermesAccess access, Uri endpoint,
        Action<ResponseContent> update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var paths = new List<string>();
        var caption = GatewayImageDirectives.Extract(answer, paths);
        await GatewayResponseImages.PublishAsync(caption, paths.Count, "hermes", update,
            (index, id, used, budget) => DownloadAsync(id, paths[index], endpoint, access, used, budget, token), token);
    }

    static ReceivedImage Unavailable(string id, string reason) => new(id, "unavailable", UnavailableReason: reason);

    static async Task<ReceivedImage> DownloadAsync(string id, string path, Uri endpoint, HermesAccess access, long used,
        CancellationToken budget, CancellationToken caller)
    {
        try
        {
            budget.ThrowIfCancellationRequested();
            if (used >= ResponseMedia.MaxResponseImageBytes) return Unavailable(id, HermesMediaFailure.TooLarge);
            // The path is opaque input to the media API of the Gateway that owns this turn.
            var reply = await access.MediaAsync(endpoint, path, budget);
            return await Task.Run(() => Decode(id, reply.Field("data_url"), used), budget);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { return Unavailable(id, caller.IsCancellationRequested ? "Image download cancelled." : "The Hermes image download timed out."); }
        catch (HermesMediaFailure ex) { return Unavailable(id, ex.Message); }
        catch (HermesSignInRequired ex)
        { return Unavailable(id, ex.MediaReason ?? "Hermes sign-in is unavailable for this image request."); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or NotSupportedException or ArgumentException
            or System.Runtime.InteropServices.COMException)
        { return Unavailable(id, InvalidImage); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException)
        { return Unavailable(id, "GameFox could not read the image response from Hermes."); }
    }

    static ReceivedImage Decode(string id, string? dataUrl, long used)
    {
        int comma = dataUrl?.IndexOf(',') ?? -1;
        if (comma < 0) return Unavailable(id, InvalidImage);
        if (dataUrl![..comma] is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64"
            or "data:image/webp;base64" or "data:image/bmp;base64" or "data:image/x-icon;base64"))
            return Unavailable(id, "GameFox cannot display the image format returned by Hermes.");
        var remaining = (int)Math.Min(ImageSelection.MaxBytes, ResponseMedia.MaxResponseImageBytes - used);
        if (dataUrl.Length - comma - 1 > Base64.GetMaxEncodedToUtf8Length(remaining)) return Unavailable(id, HermesMediaFailure.TooLarge);
        var decoded = ResponseMedia.Decode(id, Convert.FromBase64String(dataUrl[(comma + 1)..]), used);
        return decoded.State == "ready" ? decoded : Unavailable(id, HermesMediaFailure.TooLarge);
    }

}
