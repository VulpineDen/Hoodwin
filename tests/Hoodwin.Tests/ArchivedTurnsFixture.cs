internal static class ArchivedTurnsFixture
{
    internal static async Task<HistoryBuffer> LoadAsync(DurableHistory archive, int maximumTurns)
    {
        var buffer = new HistoryBuffer(Path.Combine(Path.GetTempPath(), "Hoodwin.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var turns = await archive.RestoreAsync(maximumTurns, HistoryLimits.DefaultPreload);
            foreach (var turn in turns.AsEnumerable().Reverse()) buffer.PrependArchived(turn);
            foreach (var turn in turns)
                if (!turn.TextResident) await buffer.LoadTextAsync(turn, CancellationToken.None);
            return buffer;
        }
        catch
        {
            await buffer.CloseAsync();
            throw;
        }
    }
}
