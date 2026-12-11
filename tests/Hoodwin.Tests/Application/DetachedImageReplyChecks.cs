using System.Text.Json;

internal static partial class LifecycleSelfTest
{
    enum DetachedReplyAction { Complete, Retry, Clear }

    static async Task CheckDetachedImageReplyAsync(string directory, DetachedReplyAction action, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check($"detached image reply ({action}): {name}", pass);
        const string question = "Which route leads past the bridge?";
        const string answer = "Follow the marked path beyond the bridge.";
        string[] ids = ["bridge", "marker", "path"];
        byte[][] expected = [MemorySelfTest.Png(2, 3), MemorySelfTest.Png(3, 5), MemorySelfTest.Png(5, 7)];
        string folder, pendingId, previousId, originalGame;

        using (var f = new Fixture(directory))
        {
            folder = f.Folder;
            var history = f.Conversation;
            var user = f.Gameplay.User;
            var cache = history.Buffer.Images;
            var spillRoot = TestProfile.Create(folder).HistorySpill;
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            originalGame = f.Processes.Process.Executable;
            await f.Controller.SetSaveHistoryAsync(true);
            await cache.SetLimitAsync(1);
            user.FinalResponse = new("Previous reply", [ReceivedImage.FromBytes("previous", MemorySelfTest.Png(4, 4))], true);
            await f.Controller.SendTextAsync("An earlier exchange");
            await cache.TrimAsync();
            previousId = history.History.Single().Id;
            var previousSpills = SpillFiles(spillRoot);
            Check("the previous completed exchange owns a temporary image and a saved turn",
                previousSpills.Length == 1 && history.History.Single().Saved);

            user.Pause = true;
            var receiving = f.Controller.SendTextAsync(question);
            try
            {
                await Wait(() => history.Pending?.MessageId != null && history.History.Last().Response == "First increment");
                pendingId = history.Pending!.Id;
                var active = history.History.Last();
                var images = ids.Select((id, i) => ReceivedImage.FromBytes(id, expected[i])).ToArray();
                user.LastProgress!(new("The first two images have arrived", images[..2]));
                await cache.TrimAsync();
                Check("two different images have left both the provider and memory before detachment",
                    active.Id == pendingId && !active.Complete && !receiving.IsCompleted &&
                    images.Take(2).All(image => image.Bytes == null) &&
                    active.ResponseImages.Select(image => image.Id).SequenceEqual(ids.Take(2)) &&
                    active.ResponseImages.All(image => image.Bytes == null) && SpillFiles(spillRoot).Length == 3);

                if (action == DetachedReplyAction.Retry)
                {
                    var other = f.Processes.Other = new GameProcess(101, 2, "second-fixture-game");
                    bool attached = await f.Controller.AttachAsync(other, replacingWindow: true);
                    Check("switching to a second live game preserves the acknowledged reply and its spilled images",
                        attached && f.Controller.Games?.Current?.Name == other.Executable && history.Pending?.Id == pendingId &&
                        active.Origin?.Game == originalGame && !receiving.IsCompleted && f.Gameplay.Releases == 0 &&
                        await SameImagesAsync(cache, active.ResponseImages, expected[..2]));
                }

                f.Processes.Alive = false;
                await f.Controller.MonitorAsync();
                Check("game exit keeps the receipt, releases the older spill and leaves both response images readable",
                    f.Controller.Games?.Current == null && history.Pending?.Id == pendingId && !receiving.IsCompleted &&
                    history.History.Count == 1 && history.History[0] == active && previousSpills.All(file => !File.Exists(file)) &&
                    await SameImagesAsync(cache, active.ResponseImages, expected[..2]));
                if (action == DetachedReplyAction.Clear)
                {
                    await history.ClearSavedHistoryAsync();
                    user.LastProgress!(new("A later fragment after Clear", [images[2]]));
                    user.FinalResponse = new(answer, [images[2]], true);
                    Check("Clear excludes the original receipt while observing later progress",
                        history.Pending is { ExcludeFromHistory: true } pending && pending.Id == pendingId && !receiving.IsCompleted &&
                        active.Response == "A later fragment after Clear" && (await history.Archive.RestoreAsync(5, 0)).Count == 0);
                }
                else
                {
                    user.LastProgress!(new("The third image arrived after game exit", images));
                    await cache.TrimAsync();
                    user.FinalResponse = new(answer, images, true);
                    Check("late progress adds a third spill without redelivery of the first two images",
                        active.ResponseImages.All(image => image.Bytes == null) &&
                        await SameImagesAsync(cache, active.ResponseImages, expected));
                }

                // Allow reads but deny replacement of the published index during this commit.
                using (var lockedIndex = action == DetachedReplyAction.Retry
                    ? File.Open(Path.Combine(history.Archive.Root, "index.json"), FileMode.Open, FileAccess.Read, FileShare.Read)
                    : null)
                {
                    user.Release.TrySetResult(true);
                    await receiving;
                    if (lockedIndex != null)
                        Check("a failed index commit retains the completed local turn and readable spill for Retry",
                            history.SessionHistory.ArchiveNotice != null && history.Pending == null && active.Complete && !active.Saved &&
                            history.History.Contains(active) && user.UserCalls == 2 && user.Sends == 2 &&
                            (await history.Archive.RestoreAsync(5, 0)).All(turn => turn.Id != pendingId) &&
                            await SameImagesAsync(cache, active.ResponseImages, expected));
                }
                if (action == DetachedReplyAction.Retry)
                    await f.Controller.ApplySavedHistoryLimitsAsync();
            }
            finally { user.Release.TrySetResult(true); }

            Check("settlement releases all transient images without resending the completed request",
                history.Pending == null && history.SessionHistory.ArchiveNotice == null && history.History.Count == 0 &&
                cache.Count == 0 && SpillFiles(spillRoot).Length == 0 && user.Sends == 2 && user.UserCalls == 2);
            await f.Controller.PrepareExitAsync();
            Check("orderly exit finishes without an owned spill directory",
                f.Controller.EndingApplication && (!Directory.Exists(spillRoot) || !Directory.EnumerateFileSystemEntries(spillRoot).Any()));
        }

        using var restarted = new Fixture(directory, folder);
        await restarted.Controller.StartAsync();
        await restarted.Controller.AttachAsync(restarted.Processes.Process);
        var restored = restarted.Conversation;
        Check("a fresh launch and attachment can send and do not replay the receipt",
            restarted.Controller.CanSend && restored.Pending == null && restarted.Gameplay.User.UserCalls == 0);
        if (action == DetachedReplyAction.Clear)
        {
            Check("a fresh attachment restores neither the cleared turn nor its predecessor",
                restored.History.Count == 0 && await restored.SessionHistory.SavedHistorySizeAsync() == 0);
            return;
        }
        Check("a fresh attachment restores exactly the two original turn identities in order",
            restored.History.Select(turn => turn.Id).SequenceEqual([previousId, pendingId]));
        var completed = restored.History.Last();
        await restored.Buffer.LoadTextAsync(completed, CancellationToken.None);
        Check("durable reload preserves the original game, completed answer, image order and every byte",
            completed.Complete && completed.Submitted && completed.Failure == null && completed.Origin?.Game == originalGame &&
            completed.Text == question && completed.Response == answer && completed.ResponseImages.Select(image => image.Id).SequenceEqual(ids) &&
            await SameImagesAsync(restored.Buffer.Images, completed.ResponseImages, expected));
    }

    static string[] SpillFiles(string root) => Directory.Exists(root)
        ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(file => Path.GetFileName(file) != "lease").ToArray()
        : [];

    static async Task<bool> SameImagesAsync(HistoryImageCache cache, ResponseImage[] images, byte[][] expected)
    {
        if (images.Length != expected.Length) return false;
        for (int i = 0; i < images.Length; i++)
        {
            var bytes = await cache.ExportAsync(images[i]);
            if (bytes == null || !bytes.SequenceEqual(expected[i])) return false;
        }
        return true;
    }

    static async Task CheckStoppedImageReplyAsync(string directory, bool detach, bool clear, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check($"stopped image reply (detached={detach}, cleared={clear}): {name}", pass);
        const string question = "Which switch opens the synthetic gate?";
        const string fragment = "These are the two switches.";
        string[] ids = ["red-switch", "blue-switch"];
        byte[][] expected = [MemorySelfTest.Png(3, 4), MemorySelfTest.Png(5, 6)];
        using var f = new Fixture(directory);
        var history = f.Conversation;
        var user = f.Gameplay.User;
        var spillRoot = TestProfile.Create(f.Folder).HistorySpill;
        await f.Controller.StartAsync();
        await f.Controller.AttachAsync(f.Processes.Process);
        await f.Controller.SetSaveHistoryAsync(true);
        await history.Buffer.Images.SetLimitAsync(1);
        user.Pause = true;
        var receiving = f.Controller.SendTextAsync(question);
        string id;
        try
        {
            await Wait(() => history.Pending?.MessageId != null && user.LastProgress != null);
            id = history.Pending!.Id;
            var images = ids.Select((imageId, i) => ReceivedImage.FromBytes(imageId, expected[i])).ToArray();
            user.LastProgress!(new(fragment, images));
            await history.Buffer.Images.TrimAsync();
            Check("two acknowledged reply images have spilled before the reader is interrupted",
                history.History.Single().ResponseImages.All(image => image.Bytes == null) &&
                images.All(image => image.Bytes == null) && SpillFiles(spillRoot).Length == 2 && !receiving.IsCompleted);
            if (detach)
            {
                f.Processes.Alive = false;
                await f.Controller.MonitorAsync();
            }
            user.Release.SetException(new IOException("Fixture lost its response reader after acknowledgment."));
            await receiving;
        }
        finally { user.Release.TrySetResult(true); }
        Check("the provider failure leaves the original acknowledged receipt available to Stop Waiting",
            history.Pending?.Id == id && history.History.Single() is { Complete: false, Submitted: true } &&
            (f.Controller.Games?.Current == null) == detach && f.Controller.CanStopWaiting && user.Sends == 1);
        if (clear) await history.ClearSavedHistoryAsync();
        await f.Controller.StopWaitingAsync();
        var recordPath = f.Controller.LastRecoveryRecord!;
        var recordFolder = Path.GetDirectoryName(recordPath)!;
        using var record = JsonDocument.Parse(File.ReadAllBytes(recordPath));
        var snapshot = record.RootElement.GetProperty("Turns").EnumerateArray().Single();
        Check("explicit Stop releases the receipt and its spill without committing or resending the turn",
            record.RootElement.GetProperty("Reason").GetString() == "explicit_stop" && snapshot.GetProperty("Id").GetString() == id &&
            history.Pending == null && !f.Controller.CanStopWaiting && history.History.Count == 0 &&
            history.Buffer.Images.Count == 0 && SpillFiles(spillRoot).Length == 0 && user.Sends == 1 && user.UserCalls == 1 &&
            (await history.Archive.RestoreAsync(5, 0)).Count == 0 && await history.SessionHistory.SavedHistorySizeAsync() == 0);
        if (clear)
        {
            var json = record.RootElement.GetRawText();
            Check("the recovery folder keeps receipt identity alone after Clear",
                record.RootElement.GetProperty("UserRequest").ValueKind == JsonValueKind.Null &&
                record.RootElement.GetProperty("UserIdentity").GetProperty("ExcludeFromHistory").GetBoolean() &&
                snapshot.GetProperty("ExcludeFromHistory").GetBoolean() && !snapshot.TryGetProperty("Images", out _) &&
                !json.Contains(question) && !json.Contains(fragment) && Directory.GetFiles(recordFolder).SequenceEqual([recordPath]));
        }
        else
        {
            var media = snapshot.GetProperty("Images").EnumerateArray().ToArray();
            Check("the recovery record carries both original image identities and their exact spilled bytes",
                snapshot.GetProperty("Text").GetString() == question && snapshot.GetProperty("Response").GetString() == fragment &&
                media.Select(image => image.GetProperty("Id").GetString()).SequenceEqual(ids) &&
                media.Select((image, i) => image.GetProperty("ReadError").ValueKind == JsonValueKind.Null &&
                    image.GetProperty("File").GetString() is { } name && File.ReadAllBytes(Path.Combine(recordFolder, name)).SequenceEqual(expected[i])).All(valid => valid));
        }
    }
}
