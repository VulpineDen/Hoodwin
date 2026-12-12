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
        private static readonly TimeSpan s_handshakeAcknowledgementStability = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan s_submissionTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan s_imageUploadTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan s_imageInputSettleTime = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan s_pageReleaseTimeout = TimeSpan.FromSeconds(1);

        private readonly string _operationId = Guid.NewGuid().ToString("N");
        private readonly ResponseMedia _media = new();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly Stopwatch _sendPhaseElapsed = new();
        private readonly Stopwatch _imageInputWait = new();
        private readonly Stopwatch _stable = Stopwatch.StartNew();
        private readonly Stopwatch _acknowledgementStable = new();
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
        private string? _lastAcknowledgement;
        private bool _completedByAcknowledgement;
        private bool _responseStarted;
        private bool _preparationAttempted;
        private ChatGptHandshakeTrace.Attempt? _trace;
        private ChatGptDomTrace.Attempt? _domTrace;

        public async Task<ServiceReceipt> RunAsync()
        {
            bool completed = false;
            try
            {
                if (_current.Kind == "connection") _trace = host._handshakeTrace?.Begin();
                _domTrace = host._handshakeTrace?.Dom.Begin(_current.Kind);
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
                if (_trace != null)
                    _trace.Finish(receipt.AgentName == null ? "rejected" : "verified", _phase,
                        receipt.AgentName == null ? "invalid_agent_name" : null,
                        _completedByAcknowledgement ? "stable_acknowledgement" : "site_controls");
                completed = true;
                return receipt;
            }
            catch (IOException error) when (_current is { Kind: "user", ImageName: not null, MayHaveSent: false, MessageId: null } &&
                _failureReason != "checkpoint_failed" && !token.IsCancellationRequested)
            {
                throw UnsentImageException.For(UiMessage.From(error));
            }
            catch (IOException error) when (error is not OrdinaryTurnException && _current.Kind == "user" &&
                _current.MayHaveSent && _failureReason != "checkpoint_failed" && !token.IsCancellationRequested)
            {
                throw new OrdinaryTurnException(_current.MessageId == null ? OrdinaryTurnFailure.ReplyUnconfirmed : OrdinaryTurnFailure.ReplyInterrupted);
            }
            catch (Exception error) when (_current.Kind is "connection" or "introduction")
            {
                var failure = error is OperationCanceledException && deadline?.Expired == true
                    ? new HandshakeTimeoutException(deadline.Duration) : error;
                string code = LogFailure(failure);
                _trace?.Finish(code == "cancelled" ? "cancelled" : "failed", _phase, code);
                if (ReferenceEquals(error, failure))
                {
                    throw;
                }
                throw failure;
            }
            finally { _domTrace?.Finish(completed ? "completed" : token.IsCancellationRequested ? "cancelled" : "failed"); }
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
                if (CheckpointBaseline())
                {
                    continue;
                }

                var receipt = ObserveAnchor(result);
                if (receipt != null)
                {
                    return receipt;
                }

                var content = result.TryGetProperty("text", out _) ? _media.Read(result, false) : null;
                if (_current.Kind == "connection" && CompleteStableAcknowledgement(result, content) is { } acknowledged)
                    return acknowledged;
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
                    release.CancelAfter(s_pageReleaseTimeout);
                    await core.ExecuteScriptAsync(BrowserScripts.Service + "(" + payload + ")").WaitAsync(release.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // A disposed WebView or a failed renderer releases its document state.
            }
        }

        private async Task<JsonElement> EvaluateAsync(string action, ReceivedImage? renderedImage = null, bool probeImageInput = false)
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
                kind = _current.Kind, receivedImages = _media.Received,
                handshakeTrace = _trace?.Enabled == true,
                domTrace = _domTrace?.Enabled == true, sampleDom = _domTrace?.ShouldSample == true,
                imageName = _current.ImageName, imageMime = _current.ImageMime ?? "image/png",
                probeImageInput,
                imageData = action == "prepare" && !probeImageInput && _current.ImageBytes != null ? Convert.ToBase64String(_current.ImageBytes) : null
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
            if (_trace?.Enabled == true) ObserveHandshake(action, result);
            _domTrace?.Observe(_adapterState ?? "unknown", result.Member("controlDom"));
            _domTrace?.ObserveUploadInput(result.Member("uploadInput"));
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

        private void ObserveHandshake(string action, JsonElement result)
        {
            var details = result.Member("handshake");
            var textDetected = Flag("textDetected");
            bool? Flag(string name) => details.Member(name).ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
            _trace!.Observe(new(action, _phase, ConnectionFailureLog.AdapterStateCode(_adapterState),
                _adapterReason == null ? null : ConnectionFailureLog.AdapterReasonCode(_adapterReason),
                result.Member("messageId").ValueKind == JsonValueKind.String,
                Flag("assistantTurnFound"), textDetected, Flag("acknowledgementMatches"),
                textDetected == true ? AgentIdentity.Parse(result.Field("text")) != null : null,
                Flag("completionControlsFound"), Flag("generationActive")));
        }

        private bool CheckpointBaseline()
        {
            if (_adapterState != "baseline")
            {
                return false;
            }
            if (_current.MayHaveSent)
            {
                throw Failure("missing_baseline", UiMessage.Resource("MissingBaseline"));
            }
            _current = _current with { BaselineCaptured = true };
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
            if (_current.Kind == "introduction" && _adapterState == "submitted")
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
                    throw Failure("comparison_unavailable", UiMessage.Resource("CompareAttention"));
                }
                _comparisonWait = Stopwatch.StartNew();
            }
            else if (_comparisonWait.Elapsed > s_comparisonTimeout)
            {
                throw Failure("comparison_timeout", UiMessage.Resource("CompareOpen"));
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

        private ServiceReceipt? CompleteStableAcknowledgement(JsonElement result, ResponseContent? content)
        {
            // A stable protocol reply can prove a completed connection check even when
            // ChatGPT renders no recognized message actions. Ordinary replies still use site controls.
            if (!result.Flag("handshakeCandidate") || content?.Text is not { } text ||
                _current is not { ConversationId: { } chat, MessageId: { } message } ||
                result.Field("conversationId") != chat || result.Field("messageId") != message ||
                AgentIdentity.Parse(text) is not { } name ||
                text.Split('\n').Count(line => line.Trim() == "HOODWIN_OK " + _current.Id) != 1)
            {
                _lastAcknowledgement = null;
                _acknowledgementStable.Reset();
                return null;
            }
            if (_lastAcknowledgement != text)
            {
                _lastAcknowledgement = text;
                _acknowledgementStable.Restart();
            }
            if (_acknowledgementStable.Elapsed < s_handshakeAcknowledgementStability) return null;
            token.ThrowIfCancellationRequested();
            _completedByAcknowledgement = true;
            host._timing.Mark("exchange_complete", "stable_acknowledgement");
            return new(chat, message, name);
        }

        private async Task ConfirmOrSendAsync()
        {
            if (_current.MayHaveSent)
            {
                if (_sendPhaseElapsed.Elapsed >= s_submissionTimeout)
                {
                    throw Failure("request_not_observed", UiMessage.Resource("SendNotConfirmed"));
                }
                return;
            }
            if (_current.ImageName != null && _sendPhaseElapsed.Elapsed >= s_imageUploadTimeout)
            {
                throw Failure("image_upload_timeout", UiMessage.Resource("WebUploadTimeout", s_imageUploadTimeout.TotalSeconds));
            }
            bool firstPreparation = !_preparationAttempted;
            _preparationAttempted = true;
            await EvaluateAsync("prepare", probeImageInput: _imageInputWait.IsRunning);
            if (_adapterState == "image_input_ready") await EvaluateAsync("prepare");
            if (_adapterState == "error")
            {
                if (_current.Kind == "user" && _current.ImageName != null &&
                    _adapterReason is "file_input_missing" or "composer_missing" or "composer_form_missing")
                {
                    _imageInputWait.Start();
                    if (_imageInputWait.Elapsed < s_imageInputSettleTime) return;
                }
                if (firstPreparation && _current.Kind == "user" && _adapterReason == "generation_in_progress")
                    throw new OrdinaryTurnException(OrdinaryTurnFailure.GenerationInProgress);
                if (_current is { Kind: "user", ImageName: not null } &&
                    _adapterReason is "file_input_missing" or "image_upload_failed")
                    throw Failure("adapter_error", UiMessage.Resource("WebImageAttachmentUnavailable"));
                var message = _current.Kind == "connection" ? "ExchangeStoppedReason" : "DraftPreservedReason";
                throw Failure("adapter_error", UiMessage.Resource(message, ConnectionFailureLog.AdapterReasonCode(_adapterReason)));
            }
            if (_adapterState != "prepared")
            {
                Report(ServicePhase.WaitingForSend);
                return;
            }
            _imageInputWait.Reset();
            token.ThrowIfCancellationRequested();
            _current = _current with { MayHaveSent = true };
            SaveCheckpoint(_current);
            Report(ServicePhase.Sending);
            await EvaluateAsync("send");
            if (_adapterState is "error" or "not_ready")
            {
                if (_adapterReason == "send_already_dispatched")
                {
                    throw Failure("adapter_error", UiMessage.Resource("AlreadyDispatched"));
                }
                _current = _current with { MayHaveSent = false };
                SaveCheckpoint(_current);
                // The synchronous guard returned before clicking. Prepare the same
                // handshake again if the page changed the composer at dispatch.
                if (_current.Kind == "connection" && (_adapterState == "not_ready" ||
                    _adapterReason is "draft_changed" or "existing_attachment"))
                {
                    Report(ServicePhase.WaitingForSend);
                    return;
                }
                if (_adapterReason == "draft_changed")
                    throw Failure("adapter_error", UiMessage.Resource("DraftPreservedReason", ConnectionFailureLog.AdapterReasonCode(_adapterReason)));
                if (_adapterState == "not_ready" && _current.IntroductionMessageId != null)
                {
                    Report(ServicePhase.WaitingForSend);
                    return;
                }
                throw Failure("send_not_ready", UiMessage.Resource("WebSendNotReady"));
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
                return UiMessage.Resource("NoHandshakeAck").AsException(text => new ServiceResponseException(text));
            }
            return Failure("adapter_error", UiMessage.Resource("ExchangeStoppedReason", ConnectionFailureLog.AdapterReasonCode(_adapterReason)));
        }

        private IOException Failure(string reason, UiMessage message)
        {
            _failureReason = reason;
            return message.AsException(text => new IOException(text));
        }

        private string LogFailure(Exception error)
        {
            var code = error is HandshakeTimeoutException ? HandshakeTimeoutException.ReasonCode
                : host.NeedsRecovery ? "browser_unavailable" : host._navigationErrorCode != null ? "navigation_failed"
                : error is OperationCanceledException ? "cancelled" : _failureReason;
            ConnectionFailureLog.WriteOnce(host._profile.DiagnosticsDirectory, error,
                new(code, (_phase ?? ServicePhase.Preparing).ToString(), _current.Id, _current.Kind,
                    _elapsed.ElapsedMilliseconds, _current.MayHaveSent, _current.MessageId != null,
                    _adapterState, _adapterReason, host._browserErrorCode, host._navigationErrorCode));
            return code;
        }
    }
}
