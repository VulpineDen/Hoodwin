using System.Diagnostics;
using System.Text.Json;

internal sealed partial class SetupBrowser
{
    // One call owns its journal checkpoints, DOM token and media until it finishes.
    private sealed class BrowserExchange(SetupBrowser host, ServiceRequest request, Action<ServiceRequest> checkpoint,
        CancellationToken token, HandshakeDeadline? deadline = null, Action<ServiceProgress>? serviceProgress = null,
        Action<ResponseContent>? userProgress = null, Func<CancellationToken, Task>? finishImages = null)
    {
        private const int PollIntervalMs = 300;
        private static readonly TimeSpan s_comparisonTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan s_responseStability = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan s_submissionTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan s_imageUploadTimeout = TimeSpan.FromSeconds(60);

        private readonly string _operationId = Guid.NewGuid().ToString("N");
        private readonly ResponseMedia _media = new();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly Stopwatch _sendPhaseElapsed = new();
        private readonly Stopwatch _stable = Stopwatch.StartNew();
        private Stopwatch? _comparisonWait;
        private ServiceRequest _current = request;
        // Missing-chat recovery applies only to a connection opened on a saved thread.
        private readonly string? _checkedChat = request is { Kind: "connection", IntroductionMessageId: null } ? request.ConversationId : null;
        private readonly string _submittedText = request.SubmittedText;
        private ServicePhase? _phase;
        private string _failureReason = "transport_error";
        private string? _adapterState;
        private string? _adapterReason;
        private string? _completeKey;
        private bool _responseStarted;
        private bool _preparationAttempted;

        public async Task<ServiceReceipt> RunAsync()
        {
            try
            {
                ServiceReceipt receipt;
                try
                {
                    receipt = await PollAsync();
                    if (finishImages != null) await finishImages(token);
                }
                finally
                {
                    // A timed-out exchange queues cleanup without waiting for the page.
                    // A late callback can release only this operation's token.
                    await ReleasePageOwnershipAsync();
                }
                token.ThrowIfCancellationRequested();
                return receipt;
            }
            catch (IOException error) when (error is not OrdinaryTurnException && _current.Kind == "user" &&
                _current.MayHaveSent && _failureReason != "checkpoint_failed" && !token.IsCancellationRequested)
            {
                throw new OrdinaryTurnException(_current.MessageId == null ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.ReplyInterrupted);
            }
            catch (Exception error) when (_current.Kind is "connection" or "game" or "introduction")
            {
                var failure = error is OperationCanceledException && deadline?.Expired == true
                    ? new HandshakeTimeoutException(deadline.Duration) : error;
                LogFailure(failure);
                if (ReferenceEquals(error, failure))
                {
                    throw;
                }
                throw failure;
            }
        }

        private async Task<ServiceReceipt> PollAsync()
        {
            host.HideSignIn();
            host._timing.Mark("exchange_start", _current.Kind);
            Report(ServicePhase.Preparing);
            _sendPhaseElapsed.Start();
            while (true)
            {
                var result = await EvaluateAsync("inspect");
                if (ReadBaseline(result))
                {
                    continue;
                }

                var receipt = ObserveAnchor(result);
                if (receipt != null)
                {
                    return receipt;
                }

                var content = result.TryGetProperty("text", out _) ? _media.Read(result, false) : null;
                if (finishImages != null && content?.Images.Any(i => i.PublicSource != null) == true)
                    content = content with { ReadRenderedImage = ReadRenderedImageAsync };
                if (_adapterState == "comparison")
                {
                    await DismissComparisonAsync();
                }
                else if (_adapterState == "complete")
                {
                    if (CompleteResponse(content) is { } completed)
                    {
                        return completed;
                    }
                }
                else
                {
                    if (content != null)
                    {
                        userProgress?.Invoke(content);
                    }
                    _completeKey = null;
                    if (_adapterState == "error")
                    {
                        throw AdapterFailure();
                    }
                    if (_adapterState == "absent")
                    {
                        await ConfirmOrSendAsync();
                    }
                }
                await Task.Delay(PollIntervalMs, token);
            }
        }

        private async Task<ReceivedImage> ReadRenderedImageAsync(ReceivedImage image, CancellationToken budget)
        {
            bool Matches(JsonElement result) => result.TryGetProperty("messageId", out var message) &&
                message.GetString() == _current.MessageId && result.TryGetProperty("images", out var list) &&
                list.EnumerateArray().Any(i => i.GetProperty("id").GetString() == image.Id &&
                    i.TryGetProperty("publicUrl", out var url) && PublicReplyImages.Address(url.GetString()) == image.PublicSource &&
                    i.TryGetProperty("rendered", out var rendered) && rendered.GetBoolean());
            var pixels = await EvaluateAsync("read_image", image).WaitAsync(budget);
            if (pixels.GetProperty("state").GetString() == "image_pixels") return ResponseMedia.ReadPixels(image.Id, pixels);
            if (pixels.GetProperty("state").GetString() != "image_resource") return new(image.Id, "unavailable");
            var result = await _media.ReadBrowserResourceAsync(host._web.CoreWebView2, _current.ConversationId!, image, budget);
            return result.State == "ready" && Matches(await EvaluateAsync("inspect").WaitAsync(budget))
                ? result : new(image.Id, "unavailable");
        }

        private async Task ReleasePageOwnershipAsync()
        {
            try
            {
                if (!host._shuttingDown && !host.NeedsRecovery && host._web.CoreWebView2 is { } core)
                {
                    var payload = JsonSerializer.Serialize(new { action = "release", operationId = _operationId });
                    using var release = CancellationTokenSource.CreateLinkedTokenSource(token, host._browserLifetime.Token);
                    await core.ExecuteScriptAsync(BrowserScripts.Service + "(" + payload + ")").WaitAsync(release.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // A disposed WebView or a failed renderer releases its document state.
            }
        }

        private async Task<JsonElement> EvaluateAsync(string action, ReceivedImage? renderedImage = null)
        {
            token.ThrowIfCancellationRequested();
            if (host._navigationError != null)
            {
                throw new IOException(host._navigationError);
            }
            var payload = JsonSerializer.Serialize(new {
                action, operationId = _operationId, responseImageId = renderedImage?.Id, responseImageUrl = renderedImage?.PublicSource?.OriginalString,
                deadlineUnixMs = deadline?.DeadlineUnixMilliseconds,
                mayHaveSent = _current.MayHaveSent, id = _current.Id, text = _submittedText,
                replaceDraftKey = action == "prepare" ? _current.ReplaceDraftKey : null,
                introductionMessageId = _current.IntroductionMessageId,
                conversationId = _current.ConversationId, messageId = _current.MessageId,
                kind = _current.Kind, baselineIds = _current.BaselineIds, receivedImages = _media.Received,
                imageName = _current.ImageName, imageMime = _current.ImageMime ?? "image/png",
                imageData = action == "prepare" && _current.ImageBytes != null ? Convert.ToBase64String(_current.ImageBytes) : null
            });
            var script = BrowserScripts.Service + "(" + payload + ")";
            var timer = host._timing.Enabled ? Stopwatch.StartNew() : null;
            if (timer != null)
            {
                script = "(() => { const started = performance.now(); const result = " + script +
                    "; return {...result, scriptMs:performance.now()-started}; })()";
            }
            var result = JsonSerializer.Deserialize<JsonElement>(await host.ExecuteAsync(script, token));
            _adapterState = result.GetProperty("state").GetString();
            _adapterReason = result.TryGetProperty("reason", out var reason) ? reason.GetString() : null;
            // The thread shell and composer can mount before ChatGPT discovers a
            // deleted conversation. Confirm the fallback page before retiring a check.
            if (_checkedChat != null &&
                (_adapterReason is "wrong_chat" or "history_boundary_missing") &&
                (!_current.MayHaveSent || action == "send"))
            {
                var page = await host.ReadAsync(token);
                var path = page.Path.TrimEnd('/');
                bool returnedHome = path == "" && page.State is "signedIn" or "loading" or "unavailable";
                if (returnedHome || (path == "/c/" + _checkedChat && page.State == "unavailable"))
                {
                    // A synchronous rejection of the Send action precedes its click.
                    if (action == "send")
                    {
                        _current = _current with { MayHaveSent = false };
                        SaveCheckpoint(_current);
                    }
                    _failureReason = "saved_chat_unavailable";
                    throw new SavedChatUnavailableException();
                }
            }
            if (_adapterReason == "handshake_deadline_expired")
            {
                throw new HandshakeTimeoutException(deadline?.Duration);
            }
            host._timing.Mark("exchange_" + action, _adapterState,
                timer == null ? null : Math.Round(timer.Elapsed.TotalMilliseconds, StartupTiming.ElapsedMillisecondsDecimalPlaces),
                result.TryGetProperty("scriptMs", out var elapsed) ? elapsed.GetDouble() : null);
            return result;
        }

        private bool ReadBaseline(JsonElement result)
        {
            if (_adapterState != "baseline")
            {
                return false;
            }
            if (_current.MayHaveSent)
            {
                throw Failure("missing_baseline", "The active request has no submission baseline. Press FOX IT! before trying a new attachment. No message was resent.");
            }
            var ids = result.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).ToArray();
            _current = _current with { BaselineIds = ids };
            SaveCheckpoint(_current);
            return true;
        }

        private ServiceReceipt? ObserveAnchor(JsonElement result)
        {
            if (!_responseStarted && result.TryGetProperty("responseStarted", out var started) && started.GetBoolean())
            {
                _responseStarted = true;
                host._timing.Mark("first_response");
            }
            if (!result.TryGetProperty("messageId", out var message) ||
                !result.TryGetProperty("conversationId", out var chat) || chat.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            var anchored = _current with {
                MessageId = message.GetString(), ConversationId = chat.GetString(), MayHaveSent = true, ImageBytes = null
            };
            if (anchored != _current)
            {
                SaveCheckpoint(anchored);
                _current = anchored;
            }
            if (_current.Kind is ("game_end" or "introduction") && _adapterState == "submitted")
            {
                host._timing.Mark("notice_submitted", _current.Kind);
                return new(_current.ConversationId!, _current.MessageId!);
            }
            Report(ServicePhase.WaitingForResponse);
            return null;
        }

        private async Task DismissComparisonAsync()
        {
            if (_comparisonWait == null)
            {
                await EvaluateAsync("dismiss_comparison");
                if (_adapterState is not ("comparison_dismissed" or "comparison_absent"))
                {
                    throw Failure("comparison_unavailable", "ChatGPT's response comparison needs attention. Open ChatGPT to inspect it, then reconnect.");
                }
                _comparisonWait = Stopwatch.StartNew();
            }
            else if (_comparisonWait.Elapsed > s_comparisonTimeout)
            {
                throw Failure("comparison_timeout", "ChatGPT's response comparison did not close. Open ChatGPT to inspect it, then reconnect. No message was resent.");
            }
        }

        private ServiceReceipt? CompleteResponse(ResponseContent? content)
        {
            var key = _current.ConversationId + ":" + _current.MessageId + ":" + content?.Markdown + ":" + content?.Text +
                ":" + string.Join('|', content?.Images.Select(i => i.Id) ?? []);
            if (_completeKey != key)
            {
                _completeKey = key;
                _stable.Restart();
            }
            bool generationComplete = _current.Kind == "connection" || _stable.Elapsed >= s_responseStability;
            if (content != null)
            {
                userProgress?.Invoke(content with { GenerationComplete = generationComplete });
            }
            if (!generationComplete || content?.Images.Any(i => i.State == "loading") == true)
            {
                return null;
            }
            host._timing.Mark("exchange_complete", _current.Kind);
            return new(_current.ConversationId!, _current.MessageId!,
                _current.Kind == "user" ? null : AgentIdentity.Parse(content?.Text));
        }

        private async Task ConfirmOrSendAsync()
        {
            if (_current.MayHaveSent)
            {
                if (_sendPhaseElapsed.Elapsed >= s_submissionTimeout)
                {
                    throw Failure("request_not_observed", "The active send could not be confirmed. Press FOX IT! before trying again. No message was resent.");
                }
                return;
            }
            if (_current.ImageName != null && _sendPhaseElapsed.Elapsed >= s_imageUploadTimeout)
            {
                throw Failure("image_upload_timeout", $"Image upload was not confirmed within {s_imageUploadTimeout.TotalSeconds} seconds. The screenshot is retained; reconnect before trying again.");
            }
            bool firstPreparation = !_preparationAttempted;
            _preparationAttempted = true;
            await EvaluateAsync("prepare");
            if (_adapterState == "error")
            {
                if (firstPreparation && _current.Kind == "user" && _adapterReason == "generation_in_progress")
                    throw new OrdinaryTurnException(OrdinaryTurnFailure.GenerationInProgress);
                throw Failure("adapter_error", "The request could not be prepared (" + ConnectionFailureLog.AdapterReasonCode(_adapterReason) + "). Your draft was preserved.");
            }
            if (_adapterState != "prepared")
            {
                Report(ServicePhase.WaitingForSend);
                return;
            }
            token.ThrowIfCancellationRequested();
            _current = _current with { MayHaveSent = true };
            SaveCheckpoint(_current);
            Report(ServicePhase.Sending);
            await EvaluateAsync("send");
            if (_adapterState is "error" or "not_ready")
            {
                if (_adapterReason == "send_already_dispatched")
                {
                    throw Failure("adapter_error", "This active operation already dispatched Send. Press FOX IT! before trying again. No message was resent.");
                }
                _current = _current with { MayHaveSent = false };
                SaveCheckpoint(_current);
                if (_adapterState == "not_ready" && _current.IntroductionMessageId != null)
                {
                    Report(ServicePhase.WaitingForSend);
                    return;
                }
                throw Failure("send_not_ready", "The page did not accept Send. Press FOX IT! when its composer is ready.");
            }
            Report(ServicePhase.ConfirmingSubmission);
            _sendPhaseElapsed.Restart();
        }

        private void SaveCheckpoint(ServiceRequest update)
        {
            try
            {
                checkpoint(update);
            }
            catch
            {
                _failureReason = "checkpoint_failed";
                throw;
            }
        }

        private void Report(ServicePhase phase)
        {
            if (_current.Kind == "user" || _phase == phase)
            {
                return;
            }
            _phase = phase;
            host._timing.Mark("service_phase", phase.ToString());
            serviceProgress?.Invoke(new(_current.Kind, phase));
        }

        private IOException AdapterFailure()
        {
            if (_current is { Kind: "user", MayHaveSent: true, MessageId: null } &&
                _adapterReason is "ambiguous_message" or "ambiguous_image_message" or "unexpected_new_message" or "history_boundary_unavailable")
                return new OrdinaryTurnException(OrdinaryTurnFailure.ReplyUnconfirmed);
            if (_adapterReason == "unexpected_acknowledgement")
            {
                _failureReason = "acknowledgement_missing";
                return new ServiceResponseException("The handshake response did not acknowledge the check. Press FOX IT!, then attach again when ready.");
            }
            return Failure("adapter_error", "The active exchange could not continue (" +
                ConnectionFailureLog.AdapterReasonCode(_adapterReason) + "). Press FOX IT! before trying again. No message was resent.");
        }

        private IOException Failure(string reason, string message)
        {
            _failureReason = reason;
            return new IOException(message);
        }

        private void LogFailure(Exception error)
        {
            var code = error is HandshakeTimeoutException ? HandshakeTimeoutException.ReasonCode
                : host.NeedsRecovery ? "browser_unavailable" : host._navigationErrorCode != null ? "navigation_failed"
                : error is OperationCanceledException ? "cancelled" : _failureReason;
            ConnectionFailureLog.WriteOnce(Path.GetDirectoryName(Path.GetFullPath(host._profile.Path))!, error,
                new(code, (_phase ?? ServicePhase.Preparing).ToString(), _current.Id, _current.Kind,
                    _elapsed.ElapsedMilliseconds, _current.MayHaveSent, _current.MessageId != null,
                    _adapterState, _adapterReason, host._browserErrorCode, host._navigationErrorCode));
        }
    }
}
