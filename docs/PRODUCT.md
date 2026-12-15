# Hoodwin player guide

Hoodwin is a Windows x64 game overlay for text, images and streaming replies.
Choose a conversation in the main window, press **FOX IT!**, then attach to
the foreground game.

## Windows setup

Hoodwin runs on Windows 10 and Windows 11 with an Intel or AMD x64 processor
and a 64-bit operating system. Check **Settings → System → About → System type**.
Starting with 1.0.2, both Windows downloads include .NET 10 Desktop and
the Visual C++ runtime needed for capture. You can skip separate downloads
for both. Update Hoodwin to get fixes for these bundled components.

Choose a file from the [latest release](https://github.com/VulpineDen/Hoodwin/releases/latest).
Read the [Microsoft terms](../packaging/windows/EULA.txt) for the included
components before using them.

- **Setup** (`Hoodwin-X.Y.Z-win-x64-setup.exe`) installs or updates Hoodwin.
  Choose your language, review the terms and select **I Agree** to continue.
  You can also run the matching installer to repair missing files.
- **ZIP** (`Hoodwin-X.Y.Z-win-x64.zip`) runs without installation. Extract
  the entire archive into a new folder, read `EULA.txt` and run **Hoodwin.exe**.
  If files are missing, extract the full archive again into an empty folder.

Hoodwin uses the **Microsoft Edge WebView2 Evergreen Runtime** installed
on your PC. If it is missing, follow the download or offline instructions in
[WINDOWS-SETUP.txt](../packaging/windows/WINDOWS-SETUP.txt). After installation,
choose **Check again** in Setup or reopen **Hoodwin.exe** for the ZIP.
Restart Windows first if prompted.

On older Windows 10 systems, the installer may ask for **.NET Framework 4.8**
before the language picker appears. Install it and reopen Setup. This
requirement applies only to the wizard.

Hoodwin and its installer are unsigned. Windows may identify the publisher
as unknown. In Task Manager, WebView2 can appear in a separate group while
Hoodwin is running.

## Providers and conversations

| Provider | Selection and connection |
| --- | --- |
| ChatGPT Web | Sign in through the official form in WebView2. Pick a chat from the list, enter its URL or ID, or prepare a new chat. |
| Local Codex | Hoodwin discovers a CLI that supports App Server over stdio. You can also select the executable in the launcher. An existing thread uses its own working folder. For a new thread, use the default workspace or choose **New chat in another folder…**. Choose a supported model and reasoning level. If another client holds the writer, release the chat there and connect again. |
| Hermes | Test the Gateway Webapp address. Use HTTPS for a remote Webapp. Sign in on the selected server, then choose a profile, session and supported reasoning level. A sign-in error can be corrected in the same window. |
| OpenClaw | Test the Gateway WebSocket address. The sign-in window accepts a token or password and can recheck device pairing after approval. Choose an agent, session and supported reasoning level. The Gateway supplies the model. Remote connections use `wss`. Read-only access lets you list sessions. Sending requires write access, and **+ New chat** is available when the Gateway permits session creation. |

Selecting a provider checks access and restores its choices. Conversation,
model and reasoning become available after authorization where supported.
A missing chat leaves Conversation empty. A missing agent selects the first
available agent and clears the chat. Each card shows its status and displays
the assistant's name after a successful identity handshake.

**+ New chat** temporarily disables the conversation picker. Turn it off to
return to the list. **FOX IT!** creates the chat. If you cancel after Hoodwin
has requested creation, it waits for the result and selects the confirmed chat
for next time. Restarting restores the last selected chat with **+ New chat** off.

## Connection and game sessions

The primary button shows **Sign in**, **FOX IT!**, **Cancel** or **Disconnect**
according to the selected provider's state. During a connection attempt or an
active connection, the provider and destination controls are locked.
**Cancel** and **Disconnect** preserve sign-in. To change destinations,
disconnect, edit the selection and press **FOX IT!** again.

Before connecting to ChatGPT Web, save any unsent work in the selected
website chat. The connection check replaces text in that chat's composer
and clears pending attachments. This also applies to automatic connections.

**FOX IT! automatically on startup** defaults off. When enabled, Hoodwin opens
the launcher, verifies the restored selection and connects to it. A failure
returns to the launcher with the reason. **Automatically minimize to tray**
defaults on. For both manual and automatic connections it hides the launcher
and shows the ready notification when access to the chat is verified and the
background handshake starts. Attach is available at that point. The handshake
warning in **Preferences → General → Connection** defaults to 30 seconds
(range 1–300). After submission, Hoodwin displays a warning when the reply takes
longer than configured and keeps waiting. If the launcher is hidden, the tray
shows the warning once. A late valid reply completes the connection, and **Cancel**
ends the attempt while it is waiting. An edit takes effect on the next handshake.

The gear menu contains **Preferences**, **About**, **Check for updates**,
**Sign Out** and **Exit**. About shows the running version, author and
license, with links to GitHub and Ko-fi. The launcher also links to Ko-fi.
Use **Check for updates** to check the latest stable release on GitHub. Hoodwin
also checks at startup when a check is due and about every 24 hours while running.
If the release is newer and includes the matching Windows installer, a **View release**
link appears below **FOX IT! automatically on startup**. You can keep playing and
open the release page when you are ready to download and run the installer.

Sign Out ends the selected account's connection and returns it to Sign in.
Other accounts and local history are preserved. Local Codex uses credentials
managed by the external client, so Sign Out is disabled there.
Preferences has General, Overlay, Memory and Debug tabs with help under each
setting. Switches save immediately. Valid numeric edits save on Enter or
when focus leaves the field.

For a stalled ChatGPT Web connection, turn on **Enable ChatGPT Web handshake
diagnostics** in **Debug** before trying again. After reproducing the issue, use **Cancel** to
end the attempt and share `diagnostics/chatgpt-handshake.jsonl` from the Hoodwin
data folder. The report contains connection stages and check results. Each new
recorded handshake replaces the previous report. Turning diagnostics off keeps
the last report available.

For a reply that stays active after its text appears or an image that fails to
attach, enable **Capture ChatGPT Web response controls** before reproducing it.
The diagnostics folder contains
`chatgpt-handshake-dom.jsonl` for the latest connection check and
`chatgpt-reply-dom.jsonl` for the latest ordinary reply. The reports contain the
selectors tested and a limited structure of the associated controls. Image
attachment attempts also record why upload fields were excluded. Share the
relevant file before repeating that kind of exchange.

Setup suggests your saved language or, on a fresh profile, a language based
on your Windows preferences. Confirm or change it in the wizard. ZIP and
source builds start in English on a fresh profile. Choose any of the eleven
languages in **Preferences → General → Application**. Open windows switch
immediately and Hoodwin saves the choice for the next launch.
Choose **Open data folder** at the bottom of **General** to open your Hoodwin
profile in `%LOCALAPPDATA%\Hoodwin`. Installed, ZIP and source copies share
settings, sign-ins and local history for your Windows account. The uninstaller
selects **Keep my data** by default. **Delete my data** removes this shared
profile, including files in its default Codex workspace.

Attach selects the foreground game's process and prepares its chat. In ChatGPT
Web the connection and gameplay WebViews share one signed-in profile. Once
Hoodwin shows the attachment notice, press the chat shortcut (default **Alt+C**)
to open the composer, even while the connection is still preparing. One
explicitly submitted message can wait for both the handshake and gameplay
transport, while the next draft remains editable. Losing the attached game
cancels the queued send.
Attaching, detaching and exiting a game send no service notices.

To switch games, bring the second game to the foreground and press **Alt+H**
or your configured Attach shortcut. Hoodwin closes its windows in the first
game and attaches to the second. Alt+Tab alone keeps the original attachment.
If a reply is streaming, it finishes in shared history. You can open chat and
capture the new game while you wait. Pressing Attach in the current game
shows **Already attached** and keeps your session and reply active.

An ordinary Send includes the attached process name followed by the user's
text, for example `[Hoodwin | game=<process_name>] Hello`. An image sent without
a caption carries the prefix alone. **Hide game prefix in chat** defaults on.
The handshake explains the prefix to the provider and stays outside the Hoodwin feed.
The connection check and any new-chat introduction can appear in the provider's conversation.

## Controls and presentation

| Default control | Action |
| --- | --- |
| Alt+H | Attach to the foreground game window |
| Alt+C | Open or hide chat |
| Alt+S | Open full-client capture preview |
| Alt+T | Select a client region, then open capture preview |
| Enter / Send in chat | Submit the current text and/or image |
| Shift+Enter in chat | Insert a newline |
| Enter in capture preview | Attach the previewed image to chat |
| Esc in region selection / capture preview / history viewer | Cancel selection / cancel capture / close viewing |

Enable **Use Ctrl+Enter to send** in **Preferences → Overlay** to send with
Ctrl+Enter and insert a newline with Enter. Enter in a capture preview stages
the image for review. Each of the four overlay hotkeys can be recorded in
Preferences. When a combination is already assigned, you can swap the two
assignments. The tray offers **Open Hoodwin**, **Overlay On/Off** and **Exit**.
Overlay Off hides the panels and disables the hotkeys while receipt continues.
Escape-to-game defaults off.

Drag the chat header to move it and the lower grip to change its height.
Only the history grows. The preferred position and height are saved across
restarts and fit to the game's available client area. Chat, image preview
and response popups use graphite surfaces and orange controls. The
**Translucent message backgrounds** setting applies to messages and the
composer together.

Message text remains selectable, with Ctrl+C and a single Copy context-menu action;
images are outside text selection. Assistant responses support readable formatting
and tables; URLs are inert, visible and copyable. User text remains literal.

When you Alt+Tab to another app, it receives your clicks normally. Open chat and
image previews stay visible wherever the game is still exposed. Minimizing the
game hides the panels. If you restore the game in the background, the panels
reappear and keyboard focus stays in the other app.

With the game active, clicking inside the game but outside a panel hides chat
and dismisses any open preview, cancelling a pending capture. Hoodwin consumes
that click. Hiding chat preserves its draft and active response.
Overlay windows do not appear separately in Alt+Tab.

During an ordinary response, the chat shows the named agent's activity when
the provider confirms it, such as thinking, searching the web or writing.
With chat hidden, the first displayable reply text, image or image-availability
notice opens the passive popup. Its default position is the bottom right of
the visible game client. Choose bottom left or bottom center in Preferences
to move it, including while it is visible. The popup and in-game system
notices follow the game window. Popup animation can be switched off.
New profiles dismiss the popup seven seconds after completion. Adjust the
delay from 3 to 120 seconds in Preferences. Existing profiles keep their
saved delay. Hidden time counts. Viewing a completed answer consumes
its notification. Service exchanges stay outside the feed and popup.

Auto-scroll defaults on, shared by Preferences → Overlay and the chat pill switch, saved
immediately. Off preserves reading position through updates/reopening. A newly restored
session initially opens at its newest messages regardless. While following a reply,
fast text updates and completion keep the latest text in view. With Auto-scroll
off, the reading position holds as text wraps and images finish loading.

## Drafts, screenshots and image viewing

The composer accepts text and one image. Use Ctrl+V or select an image from
Windows clipboard history (Win+V) to paste it into the draft. Another image
replaces it, and removal preserves text. Ordinary text paste remains available.
Send immediately clears the composer and freezes its submitted payload. Subsequent
text edits, image paste and captures belong to the independent next draft.

The capture shortcuts use the visible part of the game client by default, even if
the window extends beyond the screen. Hoodwin hides its own windows before
capture and excludes any part covered by the Windows taskbar. Other visible
overlays inside the captured area can appear in the screenshot.

Enable **Use Windows Graphics Capture** under **Preferences → General →
Application** to capture the game window directly. Alt+S captures the game
client returned by Windows. Alt+T lets you select from its visible area.
Overlays drawn in separate windows stay outside the capture. In HDR capture,
areas Windows masks, such as protected recording controls, can appear black.
Region selection has configurable dimming from 0 to 100%, default 50%, with the
selected area fully bright. A change in the target, foreground or valid geometry
cancels selection.

The capture preview and history image viewer center on the full game client area.
Their frame covers about half that area and follows the game when you move or
resize its window. If you move the game partly off screen after opening a
preview, part of the preview can move off screen with it.

Capture preview provides metadata, HDR correction, Cancel and Attach to chat.
Press Esc once to cancel the preview or Enter to attach the image.
Attachment transfers the exact image, replacing the composer's image while preserving
text; it sends nothing. Opening chat directly cancels capture. Capture/Attach remain
available during a response; only main-chat Send submits. No separate capture draft
remains behind chat.
After switching the overlay off and on, press either capture shortcut to reopen
the retained screenshot.

HDR correction defaults off and is shared by Preferences and preview. A
retained HDR-compatible source allows changing correction without recapture.
SDR-display captures bypass conversion. **Compress images before sending**
defaults on and applies when a pasted or captured image is prepared. Within
the provider's size limit, small PNGs and images with transparency stay
lossless. A large opaque image uses full-resolution JPEG if it saves at
least 25%. Over-limit images use JPEG quality reduction and then resizing
as needed with either setting. Preview reports the prepared format and size.
Capture is bounded to 64 million pixels and outgoing images to 8 MiB or a
lower limit advertised by the provider.

Double left-clicking a history image opens it above chat once its pixels are ready.
The viewer has metadata and Close/Esc, without HDR/Attach/Send. Closing or clicking
exposed chat returns to chat; that click is consumed. Capture hotkeys leave viewing
and start capture. Viewing preserves drafts, reading position and active receipts.

## History, recovery and optional rendering

Session history uses text paging and a separate lazy image cache: defaults are 50 MiB
text (20–500) and 80 MiB images (50–1024). These are cache budgets, not process-memory
caps. Temporary disk spill is used even with saving off. If a local image fails
to load, choose **Retry image** when the button appears. An unavailable provider
attachment shows a notice in its place. You can still read the reply.

Saving local history defaults on for new installations. Upgrades keep the
existing preference. One chronological Hoodwin feed holds ordinary exchanges
across games, agents, providers and chats. Only turns observed by Hoodwin
enter this feed. Provider transcripts stay with the provider.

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

**Coloured emoji** defaults off and is shared by Preferences and chat. Color emoji
in both message roles, the popup and typed/pasted drafts preserve original Unicode.
After settings load, the mode can be changed before attaching a game, while offline
and with the overlay off. Both switches are disabled while an ordinary message
is pending or queued, an image paste is being prepared, history is changing, or
the application is reconnecting or exiting. A rejected change is discarded. A visible chat rebuilds
around the same reading turn and preserves drafts and images. A closed chat stays
closed. Prior chat input ownership returns only while the refresh remains valid.

## Limits

ChatGPT Web depends on the website, sign-in and service availability.
Game and anti-cheat compatibility, exclusive fullscreen and exhaustive IME
coverage remain unverified. HDR capture must fit on one unrotated monitor.
Display HDR alone cannot identify a game's HDR mode. The emoji renderer
retains library caches and may fall back for unsupported sequences.
