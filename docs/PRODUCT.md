# Current product behavior

Hoodwin is a Windows x64 overlay for text and images in borderless games. Choose
a conversation in Settings, then attach the overlay to the foreground game.

## Providers and conversations

| Provider | Selection and connection |
| --- | --- |
| ChatGPT Web | Sign in through Hoodwin's WebView2. Pick a chat from the sidebar, enter its URL or ID, or create one. |
| Local Codex | Hoodwin discovers the installed CLI or accepts a manually selected executable that supports App Server over stdio. Pick a thread or create one, then choose a supported model and reasoning level. If another client holds the writer, release the chat there and connect again. |
| Hermes | Connect to a Gateway Webapp, choose an accessible profile and session, or create a chat. Settings exposes reasoning levels when the Gateway and model support them. |
| OpenClaw | Connect to a Gateway WebSocket, sign in and complete device pairing if required. Choose an agent and session, or create one. The Gateway supplies the model and available reasoning levels. Remote connections use `wss`. |

Browsing or cancelling the picker preserves the current connection. Confirming
a different destination ends observation of the old turn, detaches the game
and connects to the selected chat. After the switch, attach to the game again.
A new provider chat has its own persistent identity even with local history saving off.

## Connection and game sessions

Hoodwin automatically connects on startup when the saved destination and
credentials are available. Connect, Reconnect and active connection changes
perform a background handshake. Settings shows the connection state and offers
Disconnect. Sign-in and recovery prompts appear when action is needed.
The handshake timeout is adjustable in Settings from 1 to 300 seconds
and defaults to 15 seconds. An interrupted or unconfirmed send is never
automatically submitted again.

Attach selects the foreground game's process and prepares its chat. In ChatGPT
Web the connection and gameplay WebViews share one signed-in profile. The
composer opens while the connection is preparing. One explicitly submitted
message can wait for both the handshake and gameplay transport, while the
next draft remains editable. Losing the attached game cancels the queued send.
Attaching, detaching and exiting a game send no service notices.

An ordinary Send includes the attached process name followed by the user's
text, for example `[Hoodwin | game=Cyberpunk2077] Hello`. An image sent without
a caption carries the prefix alone. **Hide game prefix in chat** defaults on.
The handshake explains the prefix to the provider and stays outside the feed.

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
notification. Service exchanges do not appear in Hoodwin history or response popups.

Auto-scroll defaults on, shared by Settings > Overlay and the chat pill switch, saved
immediately. Off preserves reading position through updates/reopening. A newly restored
session initially opens at its newest messages regardless. While following a reply,
fast text updates and completion keep the latest text in view. With Auto-scroll
off, the reading position holds as text wraps and images finish loading.

## Drafts, screenshots and image viewing

The composer accepts text and one image. Explicit Ctrl+V pastes a clipboard image
into its thumbnail slot; another image replaces it, and removal preserves text.
Ordinary text paste remains available. There is no clipboard polling or file picker.
Send immediately clears the composer and freezes its submitted payload. Subsequent
text edits, image paste and captures belong to the independent next draft.

Capture includes visible third-party overlays inside the foreground game's client
and hides Hoodwin windows first. Region selection has configurable dimming from 0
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

Saving local history defaults on for new installations. Upgrades keep the
existing preference. One chronological Hoodwin feed holds ordinary exchanges
across games, agents, providers and chats. It starts fresh with 0.5.0 and
ignores older per-chat archives. Hoodwin does not import provider transcripts.

**History depth** retains the newest 50 turns by default. Each turn includes
one user submission, its observed reply and their images. Increasing depth
allows more future turns. Lowering it immediately removes the oldest excess
turns and their attachments. **Initial chat load** defaults to 10 turns.
Scrolling up loads older retained entries as needed.

With saving off, new exchanges remain available during that application
session. Turning saving off preserves previously saved entries. **Clear
history** removes retained local turns and images, including the legacy
archive. An unfinished exchange can continue, but clearing excludes it from
the saved feed. The provider keeps its own conversation.

Hoodwin observes only its own active submission. If observation breaks after
submission, the feed retains any reply text already seen and marks the turn
as interrupted. When delivery is uncertain the feed indicates that uncertainty.
Reconnect retires old receipts without looking up earlier replies or resending
ordinary messages. A later explicit Send starts a new turn. In ChatGPT Web,
external exchanges in the same conversation stay outside the feed. Ambiguous
ownership ends observation.

Provider attachments and supported public HTTPS images appear in reply order
and open in the image viewer. A failed image keeps its place and shows an
unavailable state. Other images and the text can still be viewed. Images
retained with a saved turn can be opened after restart.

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
