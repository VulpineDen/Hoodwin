using System.Text.Json;

// Deadline and diagnostic-file checks use only synthetic tokens and local files.
internal static class ConnectionFailuresSelfTest
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("connection failures: " + name, pass);
        var result = await HandshakeDeadline.RunAsync(_ => Task.FromResult("fixture success"), CancellationToken.None,
            TimeSpan.FromMilliseconds(50));
        Check("a successful bounded introduction retains its default timeout policy",
            result == "fixture success" && HandshakeDeadline.Timeout == TimeSpan.FromSeconds(15));
        var configuredFailure = new HandshakeTimeoutException(TimeSpan.FromSeconds(42));
        Check("timeout error reports its configured duration instead of the default",
            configuredFailure.Timeout == TimeSpan.FromSeconds(42) && configuredFailure.Message.Contains("42 seconds") &&
            !configuredFailure.Message.Contains("15 seconds"));

        bool timeout = false, cancelled = false, expiredInside = false;
        int sends = 0;
        try {
            await HandshakeDeadline.RunAsync(async deadline => {
                var token = deadline.Token;
                using var cancellation = token.Register(() => cancelled = true);
                try { await Task.Delay(TimeSpan.FromSeconds(5), token); }
                catch (OperationCanceledException) { expiredInside = deadline.Expired; throw; }
                token.ThrowIfCancellationRequested(); sends++;
                return 1;
            }, CancellationToken.None, TimeSpan.FromMilliseconds(40));
        } catch (HandshakeTimeoutException) { timeout = true; }
        Check("expired deadline cancels the action and prevents its later send",
            timeout && cancelled && expiredInside && sends == 0);

        bool lateSuccessRejected = false;
        try {
            await HandshakeDeadline.RunAsync(async deadline => {
                var token = deadline.Token;
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { return "late success"; }
                return "unreachable";
            }, CancellationToken.None, TimeSpan.FromMilliseconds(30));
        } catch (HandshakeTimeoutException) { lateSuccessRejected = true; }
        Check("an action cannot convert an expired deadline into a successful result", lateSuccessRejected);

        using (var caller = new CancellationTokenSource())
        {
            var confirmed = await HandshakeDeadline.RunAsync(async deadline =>
            {
                deadline.ConfirmSubmission();
                await Task.Delay(TimeSpan.FromMilliseconds(110), deadline.Token);
                return deadline.DeadlineUnixMilliseconds == null && !deadline.Expired;
            }, caller.Token, TimeSpan.FromMilliseconds(50));
            Check("confirmed submission removes both the timer and the browser deadline", confirmed);
        }

        bool nestedTimedOut = false, nestedCancelled = false;
        TimeSpan? nestedActiveTimeout = null;
        HandshakeTimeoutException? browserStyleFailure = null, actualNestedFailure = null;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try {
            async Task<int> ObserveTransportAsync(HandshakeDeadline deadline)
            {
                nestedActiveTimeout = deadline.Duration;
                browserStyleFailure = new HandshakeTimeoutException(deadline.Duration);
                using var cancellation = deadline.Token.Register(() => nestedCancelled = true);
                await Task.Delay(TimeSpan.FromSeconds(5), deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                sends++;
                return 1;
            }
            await HandshakeDeadline.RunAsync(async deadline => {
                await Task.Delay(10, deadline.Token);
                return await ObserveTransportAsync(deadline);
            }, CancellationToken.None, TimeSpan.FromMilliseconds(70));
        } catch (HandshakeTimeoutException ex) { nestedTimedOut = true; actualNestedFailure = ex; }
        Check("nested wrapper inherits the existing deadline without resetting its timer",
            nestedTimedOut && nestedCancelled && elapsed.Elapsed < TimeSpan.FromSeconds(2) && sends == 0);
        Check("nested browser-style and propagated timeout errors retain the outer configured limit",
            nestedActiveTimeout == TimeSpan.FromMilliseconds(70) && browserStyleFailure != null && actualNestedFailure != null &&
            browserStyleFailure.Timeout == TimeSpan.FromMilliseconds(70) && actualNestedFailure.Timeout == TimeSpan.FromMilliseconds(70) && browserStyleFailure.Message.Contains("0.07 seconds") &&
            actualNestedFailure.Message.Contains("0.07 seconds"));

        using (var caller = new CancellationTokenSource()) {
            var entered = new TaskCompletionSource<bool>();
            var operation = HandshakeDeadline.RunAsync(async deadline => {
                var token = deadline.Token;
                entered.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return 1;
            }, caller.Token, TimeSpan.FromSeconds(2));
            await entered.Task; caller.Cancel();
            bool callerCancellation = false, misclassifiedTimeout = false;
            try { await operation; }
            catch (HandshakeTimeoutException) { misclassifiedTimeout = true; }
            catch (OperationCanceledException) { callerCancellation = true; }
            Check("explicit caller cancellation remains distinct from timeout",
                callerCancellation && !misclassifiedTimeout);
        }

        var folder = NewFolder(directory);
#if HOODWIN_SHARED_PROFILE
        folder = new HoodwinProfile(folder).Diagnostics;
#endif
        var file = Path.Combine(folder, "connection-errors.jsonl");
        const string secret = "PRIVATE_FIXTURE_TEXT_https://example.test/chat?token=DO_NOT_LOG";
        var malicious = new ConnectionFailure(secret, secret, secret, secret, long.MaxValue, true, true, secret, secret);
        Check("unexpected diagnostic strings are accepted only after sanitizing",
            ConnectionFailureLog.Write(folder, malicious));
        var content = File.ReadAllText(file);
        using (var line = JsonDocument.Parse(File.ReadAllLines(file).Single())) {
            var failure = line.RootElement.GetProperty("failure");
            Check("no injected text, URL or invalid request identity enters diagnostics",
                !content.Contains(secret) && failure.GetProperty("reasonCode").GetString() == "unknown" &&
                failure.GetProperty("phase").GetString() == "Unknown" && failure.GetProperty("requestId").ValueKind == JsonValueKind.Null &&
                failure.GetProperty("kind").GetString() == "unknown" && failure.GetProperty("adapterState").GetString() == "unknown" &&
                failure.GetProperty("adapterReason").GetString() == "unknown" && failure.GetProperty("elapsedMilliseconds").GetInt64() == 86_400_000);
        }
        var requestId = Guid.NewGuid().ToString("N");
        var allowed = new ConnectionFailure("handshake_timeout", ServicePhase.ConfirmingSubmission.ToString(), requestId.ToUpperInvariant(),
            "game", 15000, true, false, "absent", "submitted_request_missing", -1, 7);
        Check("structured allowed failure is written", ConnectionFailureLog.Write(folder, allowed));
        using (var line = JsonDocument.Parse(File.ReadAllLines(file).Last())) {
            var failure = line.RootElement.GetProperty("failure");
            Check("bounded diagnostic fields retain valid request identity and numeric browser evidence",
                failure.GetProperty("reasonCode").GetString() == "handshake_timeout" &&
                failure.GetProperty("phase").GetString() == nameof(ServicePhase.ConfirmingSubmission) &&
                failure.GetProperty("requestId").GetString() == requestId && failure.GetProperty("kind").GetString() == "game" &&
                failure.GetProperty("elapsedMilliseconds").GetInt64() == 15000 && failure.GetProperty("mayHaveSent").GetBoolean() &&
                !failure.GetProperty("messageIdKnown").GetBoolean() && failure.GetProperty("adapterState").GetString() == "absent" &&
                failure.GetProperty("adapterReason").GetString() == "submitted_request_missing" &&
                failure.GetProperty("browserErrorCode").GetInt32() == -1 && failure.GetProperty("navigationErrorCode").GetInt32() == 7);
        }

        File.AppendAllText(file, "malformed raw line " + secret + "\n" + JsonSerializer.Serialize(new {
            timestampUtc = DateTimeOffset.UtcNow, failure = malicious, unrelated = secret
        }) + "\n");
        Check("rewrite discards malformed lines and sanitizes previously stored objects",
            ConnectionFailureLog.Write(folder, allowed) && !File.ReadAllText(file).Contains(secret));

        var beforeOnce = File.ReadAllLines(file).Length;
        var exception = new IOException(secret);
        bool once = ConnectionFailureLog.WriteOnce(folder, exception, allowed);
        bool twice = ConnectionFailureLog.WriteOnce(folder, exception, malicious);
        Check("the same exception is logged once without logging its message",
            once && twice && File.ReadAllLines(file).Length == beforeOnce + 1 && !File.ReadAllText(file).Contains(secret));

        bool boundedWrites = true;
        for (int i = 0; i < ConnectionFailureLog.MaxEntries + 8; i++)
            boundedWrites &= ConnectionFailureLog.Write(folder, allowed with { ElapsedMilliseconds = i });
        Check("diagnostic retention is bounded by both entry count and byte size",
            boundedWrites && File.ReadAllLines(file).Length == ConnectionFailureLog.MaxEntries &&
            new FileInfo(file).Length <= ConnectionFailureLog.MaxBytes);

        File.WriteAllText(file, secret + new string('x', ConnectionFailureLog.MaxBytes + 1));
        Check("oversized preexisting content is discarded without retaining raw data",
            ConnectionFailureLog.Write(folder, allowed) && File.ReadAllLines(file).Length == 1 &&
            new FileInfo(file).Length <= ConnectionFailureLog.MaxBytes && !File.ReadAllText(file).Contains(secret));

        var lockedFolder = NewFolder(directory);
        var lockedFile = Path.Combine(lockedFolder, "connection-errors.jsonl");
        bool seeded = ConnectionFailureLog.Write(lockedFolder, allowed);
        var beforeReplacement = File.ReadAllText(lockedFile);
        bool replacementSucceeded;
        int observedSharingFailure = 0;
        using (var held = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var releaseRequested = new ManualResetEventSlim())
        using (var releaseCompleted = new ManualResetEventSlim()) {
            int writerThread = Environment.CurrentManagedThreadId;
            var releaser = new Thread(() => {
                releaseRequested.Wait();
                held.Dispose();
                releaseCompleted.Set();
            }) { IsBackground = true };
            // Observe the real failed replacement, then release its no-delete-share
            // handle on another thread. This avoids depending on filesystem timing.
            EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> observe = (_, args) => {
                if (Environment.CurrentManagedThreadId != writerThread ||
                    args.Exception is not (IOException or UnauthorizedAccessException) ||
                    (args.Exception.HResult & 0xffff) is not (5 or 32 or 33) ||
                    Interlocked.CompareExchange(ref observedSharingFailure, 1, 0) != 0) return;
                releaseRequested.Set();
                releaseCompleted.Wait(TimeSpan.FromSeconds(1));
            };
            releaser.Start();
            AppDomain.CurrentDomain.FirstChanceException += observe;
            try { replacementSucceeded = ConnectionFailureLog.Write(lockedFolder, allowed with { ElapsedMilliseconds = 21 }); }
            finally {
                AppDomain.CurrentDomain.FirstChanceException -= observe;
                releaseRequested.Set();
                releaser.Join();
            }
        }
        Check("atomic replacement retries a transient Windows sharing denial without duplicating diagnostics",
            seeded && observedSharingFailure == 1 && replacementSucceeded && File.ReadAllLines(lockedFile).Length == 2 &&
            File.ReadAllText(lockedFile).StartsWith(beforeReplacement, StringComparison.Ordinal) &&
            File.ReadAllText(lockedFile).Contains("\"elapsedMilliseconds\":21"));

        var beforeLock = File.ReadAllBytes(lockedFile);
        var lockedException = new IOException(secret);
        bool lockedRejected;
        var lockedElapsed = System.Diagnostics.Stopwatch.StartNew();
        using (var held = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
            lockedRejected = !ConnectionFailureLog.WriteOnce(lockedFolder, lockedException, allowed);
            lockedElapsed.Stop();
            Check("persistent sharing denial returns bounded failure and preserves the original log",
                lockedRejected && lockedElapsed.Elapsed < TimeSpan.FromSeconds(2) &&
                File.ReadAllBytes(lockedFile).SequenceEqual(beforeLock));
        }
        Check("a failed atomic replacement does not suppress the same exception after the lock is released",
            ConnectionFailureLog.WriteOnce(lockedFolder, lockedException, allowed) && File.ReadAllLines(lockedFile).Length == 3);

        var obstructed = Path.Combine(directory, "diagnostic-obstruction-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(obstructed, "Synthetic directory obstruction");
        bool rejected = !ConnectionFailureLog.Write(obstructed, allowed);
        var retryable = new IOException(secret);
        bool failedOnce = !ConnectionFailureLog.WriteOnce(obstructed, retryable, allowed);
        var afterFailure = File.ReadAllLines(file).Length;
        Check("logging failure is nonthrowing and does not mark an exception as already logged",
            rejected && failedOnce && ConnectionFailureLog.WriteOnce(folder, retryable, allowed) &&
            File.ReadAllLines(file).Length == afterFailure + 1);
    }

    static string NewFolder(string directory)
    {
        var folder = Path.Combine(directory, "connection-failures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); return folder;
    }
}
