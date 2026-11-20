# Current product behavior

GameFox is a Windows x64 overlay for text/images in borderless games, connected to
one selected ordinary ChatGPT conversation through its own WebView2.

## Connection and game sessions

The user completes sign-in/MFA manually; the working browser otherwise stays hidden.
Startup checks saved sign-in/chat availability without a new handshake, then releases
the idle browser. Settings stays visible when setup, sign-in or recovery needs attention.

Settings retains the active chat title. A temporary picker selects a chat or saves
new-chat intent without sending. The first game handshake creates a pending new
chat's remote ID. GameFox does not import the website's earlier transcript.

Attachment explicitly selects the foreground window's process identity and name;
there is no automatic discovery. Each accepted attachment ensures the browser is
available and starts one combined connection/game-context handshake. Chat/capture
become usable after page/chat validation while it finishes. Completion does not repeat Ready.

One explicitly submitted message may wait locally for handshake success; failure
offers Reconnect/discard without automatic submission. A second Send is blocked while the next draft remains
editable. Game exit cancels a still-waiting message; it cannot be sent after exit.

A handshake has one deadline from exchange preparation through its completed
acknowledgement. Settings > Connection exposes the timeout in seconds (1–300,
default 15); changes are saved and apply to the next handshake. Page initialization
and sign-in/chat validation precede that deadline. Failure produces an explicit
tray notification, a persistent Settings error and a content-free diagnostic entry;
there is no automatic retry. A queued ordinary message stays unsent after failure.

Game exit releases game-specific drafts/overlays, applies local-history policy,
settles pending work and sends a minimal session-end notice in the original chat.
Observing that outgoing notice is sufficient, without waiting for an assistant reply.
WebView2 is released when recovery no longer needs it. Chat requires an attached game.
Switching games keeps the selected remote conversation; ChatGPT controls its own memory.

## Controls and presentation

| Default control | Action |
| --- | --- |
| Ctrl+Alt+F8 | Attach to the foreground game window |
| Ctrl+Alt+F9 | Open or hide chat |
| Ctrl+Alt+F10 | Open full-client capture preview |
| Ctrl+Alt+F11 | Select a client region, then open capture preview |
| Enter / Shift+Enter in chat | Insert a newline |
| Ctrl+Enter / Send in chat | Submit the current text and/or image |
| Enter in capture preview | Attach the previewed image to chat |
| Esc in region selection / capture preview / history viewer | Cancel selection / cancel capture / close viewing |

The tray provides Settings, Overlay On/Off and Exit. All four hotkeys are configurable;
Overlay Off disables them and hides panels while receipt continues. Escape-to-game is off by default.

Drag the chat header, including its blank area and top edge, to move it. One saved
relative position applies across games and adapts to available display geometry.
Message text remains selectable, with Ctrl+C and a single Copy context-menu action;
images are outside text selection. Assistant responses support readable formatting
and tables; URLs are inert, visible and copyable. User text remains literal.

Alt+Tab temporarily hides panels. Returning to the same game restores their visual
state without stealing input; click inside to interact. An outside game click hides
chat and consumes that click. If a preview is open, it fully releases that preview,
including cancelling a capture. Hiding chat preserves its draft and active response.
Overlay windows do not appear separately in Alt+Tab.

When chat is hidden during an ordinary response, a passive lower-right popup streams
the same answer. It grows upward with a fixed bottom edge, within a height limit.
Its default dismissal delay is 12 seconds after completion, configurable from 3 to
120 seconds. Hidden time counts; viewing a completed answer in chat consumes its
notification. Service exchanges do not appear in GameFox history or response popups.

Auto-scroll defaults on, shared by Settings > Overlay and the chat pill switch, saved
immediately. Off preserves reading position through updates/reopening. A newly restored
session initially opens at its newest messages regardless; later reading follows the preference.

## Drafts, screenshots and image viewing

The composer accepts text and one image. Explicit Ctrl+V pastes a clipboard image
into its thumbnail slot; another image replaces it, and removal preserves text.
Ordinary text paste remains available. There is no clipboard polling or file picker.
Send immediately clears the composer and freezes its submitted payload. Subsequent
text edits, image paste and captures belong to the independent next draft.

Capture includes visible third-party overlays inside the foreground game's client
and hides GameFox windows first. Region selection has configurable dimming from 0
to 100%, default 50%, with the selected area fully bright. Cancellation during a
drag is final; losing the target, foreground or valid geometry cancels selection.

Capture preview provides Cancel/Esc, metadata, HDR correction and Attach to chat/Enter.
Attachment transfers the exact image, replacing the composer's image while preserving
text; it sends nothing. Opening chat directly cancels capture. Capture/Attach remain
available during a response; only main-chat Send submits. No separate capture draft
remains behind chat. Alt+Tab and Overlay Off temporarily hide a retained preview.

HDR correction defaults off and is shared by Settings and preview. A retained
HDR-compatible source allows changing correction without recapture; SDR-display
captures bypass conversion. Captures use PNG when it fits, otherwise JPEG at original
dimensions first and resizing only as needed. Preview reports format, size and any
resizing. Capture is bounded to 64 million pixels and outgoing images to 8 MiB.

Double left-clicking a history image opens it above chat once its pixels are ready.
The viewer has metadata and Close/Esc, without HDR/Attach/Send. Closing or clicking
exposed chat returns to chat; that click is consumed. Capture hotkeys leave viewing
and start capture. Viewing preserves drafts, reading position and active receipts.

## History, recovery and optional rendering

Session history uses text paging and a separate lazy image cache: defaults are 50 MiB
text (20–500) and 80 MiB images (50–1024). These are cache budgets, not process-memory
caps. Temporary disk spill is used even with saving off. Missing images expose
retryable states without blocking readable text or completion indefinitely.

Save and restore chat history on this computer defaults off. When enabled, completed
ordinary turns and images accumulate per conversation at game exit, accepted new
attachment and normal Exit. Disabling retains existing files. Attachment restores
the newest whole turns within one quarter of the text budget: seven newest pairs
first, then older admitted pages as needed. Drafts and incomplete responses are not
durable history; content outside the admitted range is not loaded by scrolling.

Clear history removes all saved conversations/images and completed local RAM,
temporary-page and image-cache content, including deferred references. It preserves
drafts and the unfinished request until completion with its recovery ownership.
It does not delete remote ChatGPT history. Local history is unencrypted; the durable
archive has no automatic retention cap. Browser caching and pending-receipt storage
are separate from history settings. Unsaved drafts are not a durable outbox.

Reconnect behaves as a cold application restart: cancel active work, deactivate
interrupted local receipts, discard waiting-send intent, detach the game, reset
the browser and check saved sign-in/chat availability. It sends no handshake,
ordinary message or session-end notice. A later explicit attachment starts a new
handshake. Normal application startup applies the same local receipt retirement.
Available interrupted-request evidence is preserved privately before clearing its
active journal. For an unsent image, startup can retain its request ID, filename
and comment. The image bytes live only in memory. A prior Clear history limits
the recovery record to identity metadata for that request. Uncertain delivery
is never marked successful. Local archival
failure remains visible and does not authorize a remote lookup. The independent
next text draft survives Reconnect; game-specific image drafts are released.

GameFox reads only responses associated with its own currently active turn. Old
receipts, known message IDs, errors and restarts do not authorize reading remote
history. The adapter observes message identifiers to delimit a new send, never
searches historical message text, and stops when ownership cannot be established.
No scrollback, private API or application-state fallback is used for recovery.
An existing chat must expose a pre-send message boundary; an absent or lost boundary
causes an error instead of permission to inspect newly mounted historical text.

Experimental Text Render defaults off and is shared by Settings/chat. Color emoji
in both message roles, the popup and typed/pasted drafts preserve original Unicode.
After settings load, the mode can be changed before attaching a game, while offline
and with the overlay off. Both switches are disabled while an ordinary message
is pending or queued, an image paste is being prepared, history is changing, or
the application is reconnecting or exiting. A rejected change is discarded. A visible chat rebuilds
around the same reading turn and preserves drafts and images. A closed chat stays
closed. Prior chat input ownership returns only while the refresh remains valid.

## Limits

Website automation depends on page behavior, sign-in and service availability; it is
not an official ChatGPT API. Exclusive fullscreen and exhaustive game/anti-cheat/display
compatibility are not established. HDR capture must fit entirely on one unrotated
monitor; display HDR does not identify a game's HDR mode. Experimental emoji retains
library caches and may fall back for incomplete/unsupported sequences; exhaustive
IME coverage is unverified.
