using System.Net;

internal static class GatewayResponseImages
{
    static readonly TimeSpan DownloadBudget = TimeSpan.FromSeconds(30);

    internal static string DescribeFailure(string provider, HttpStatusCode status, string? detail)
    {
        const int MaxDetailCharacters = 240;
        var summary = $"Image unavailable · {provider} HTTP {(int)status}";
        var line = string.Join(" ", (detail ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length > MaxDetailCharacters)
        {
            int end = char.IsHighSurrogate(line[MaxDetailCharacters - 1]) ? MaxDetailCharacters - 1 : MaxDetailCharacters;
            line = line[..end] + "…";
        }
        return line.Length == 0 ? summary : summary + " · " + line;
    }

    internal static async Task PublishAsync(string caption, int count, string provider, Action<ResponseContent> update,
        Func<int, string, long, CancellationToken, Task<ReceivedImage>> download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var images = Enumerable.Range(0, Math.Min(count, ResponseContent.MaxImageEntries))
            .Select(index => new ReceivedImage($"{provider}-image-{index}", "loading")).ToArray();
        if (images.Length > ResponseContent.MaxRenderedImages)
            images[^1] = new("image-limit", "unavailable", UnavailableReason: $"GameFox displays up to {ResponseContent.MaxRenderedImages} images per reply.");
        if (images.Length > 0)
        {
            update(new(caption, [.. images], Markdown: true));
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(DownloadBudget);
            long used = 0;
            for (int index = 0; index < Math.Min(images.Length, ResponseContent.MaxRenderedImages); index++)
            {
                images[index] = await download(index, images[index].Id, used, budget.Token);
                used += images[index].Bytes?.Length ?? 0;
                if (index + 1 < images.Length && !token.IsCancellationRequested) update(new(caption, [.. images], Markdown: true));
            }
        }
        update(new(caption, images, GenerationComplete: true, Markdown: true));
        token.ThrowIfCancellationRequested();
    }
}
