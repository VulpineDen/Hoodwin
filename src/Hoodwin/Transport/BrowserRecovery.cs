internal interface IRecoverableBrowser
{
    bool NeedsRecovery { get; }
    event Action? Failed;
    Task RecreateAsync(CancellationToken token);
}

internal sealed class BrowserFailureException(string message) : IOException(message);

internal interface IIdleBrowser
{
    Task ReleaseAsync(CancellationToken token);
}
