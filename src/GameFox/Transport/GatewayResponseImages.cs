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

    internal static async Task PublishAsync(string caption, IReadOnlyList<int> offsets, string provider, Action<ResponseContent> update,
        Func<int, string, CancellationToken, Task<ReceivedImage>> download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var images = Enumerable.Range(0, offsets.Count)
            .Select(index => new ReceivedImage($"{provider}-image-{index}", "loading") { TextOffset = offsets[index] }).ToArray();
        if (images.Length > 0)
        {
            // The owned terminal reply is already confirmed; only media delivery remains.
            update(new(caption, [.. images], GenerationComplete: true, Markdown: true));
            for (int index = 0; index < images.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(DownloadBudget);
                images[index] = (await download(index, images[index].Id, budget.Token)) with { TextOffset = offsets[index] };
                if (index + 1 < images.Length && !token.IsCancellationRequested)
                    update(new(caption, [.. images], GenerationComplete: true, Markdown: true));
            }
        }
        update(new(caption, images, GenerationComplete: true, Markdown: true));
        token.ThrowIfCancellationRequested();
    }
}
