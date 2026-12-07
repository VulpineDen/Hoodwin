# Hoodwin changelog

## 0.8.0 — 2026-12-07

### Added

- Choose ChatGPT, local Codex, Hermes or OpenClaw in the main window. Each
  provider remembers its own selection. Its card shows the access status and
  the assistant's name once the handshake confirms it.
- Opt in to **FOX IT! automatically on startup** to connect to the restored
  conversation. **Automatically minimize to tray** controls both the ready
  notification and hiding the launcher when chat access is verified and the
  background handshake starts. An automatic connection failure opens the
  launcher with the reason.
- Open **Preferences** from the gear menu. General, Overlay, Memory and Debug
  save changes automatically and explain each setting. Record overlay hotkeys
  directly and swap conflicting assignments. The menu also includes account
  sign-out, About and Exit.
- Drag the lower edge of the in-game chat to see more history. Hoodwin remembers
  its height. Choose a left, center or right position for the response popup
  along the bottom of the game window.
- See what the responding agent is doing when the provider reports activity,
  including thinking, searching the web and writing. Paste an image from
  Windows clipboard history into a draft. Optional adaptive compression
  reduces large opaque attachments before sending.

### Changed

- GameFox is now **Hoodwin**. The executable, build and launch scripts,
  resources and provider handshake use the new name. The fox face and
  **FOX IT!** remain part of the interface. The renamed build was qualified
  with a fresh profile.
- Sign in, choose a conversation or prepare **+ New chat**, then press
  **FOX IT!**. Cancel a connection attempt or disconnect to edit the
  destination. Both actions preserve sign-in. ChatGPT opens its official
  sign-in form, Hermes opens the selected Webapp, and OpenClaw supports
  credential retry and device pairing in its sign-in window.
- Chat, preview and popup share the launcher's graphite surfaces and orange
  controls. The capture preview and history image viewer center on the
  visible game client and occupy about half its area. Popups and in-game
  notices follow the game as it moves or resizes.
- **Enter** sends and **Shift+Enter** inserts a line break in chat. Turn on
  **Use Ctrl+Enter to send** for the previous bindings. **Coloured emoji**
  is available in chat and Preferences. Message backgrounds and the input
  field can use the same transparency as the chat window.

### Fixed

- Cancelling after a new-chat request has been sent waits for the provider's
  result. A confirmed chat stays selected for the next connection. A saved
  conversation that disappears leaves the selection empty.
- Signing out disconnects the selected account and preserves other accounts
  and local history. Local Codex credentials remain under the external
  client's control.

### Removed

- Retired the old setup, settings and chat picker windows and their
  layout-only assertions. The launcher owns the Codex executable and folder
  dialogs. UI regression checks now exercise the launcher and Preferences.

## 0.5.0 — 2026-12-01

### Added

- Choose ChatGPT Web, local Codex App Server, Hermes Gateway Webapp or OpenClaw
  Gateway WebSocket in Settings. Select an existing conversation or create a
  persistent one. The picker offers provider-specific agent, profile, model
  and reasoning controls where supported.
- Each ordinary message carries the attached game's process name. The overlay
  hides this prefix by default. Settings can show it.
- Chat, image preview and saved history support ordered galleries of provider
  attachments and embedded public web images. An unavailable image has its own
  status. Plain links stay selectable and copyable.

### Changed

- One chronological local feed spans games, providers and conversations.
  Saving defaults on for new installations. History depth defaults to 50 turns
  and the initial view loads 10. Lowering the depth removes older turns and
  their images. Saving preferences and clearing history have separate controls.
- Connect, automatic startup connection and connection changes run the handshake
  in the background. ChatGPT uses separate connection and gameplay WebViews on
  one signed-in profile. The player can compose and queue one explicit Send
  while the connection and game chat become ready.
- Changing destination ends the old exchange and detaches the game. Interrupted
  turns keep the observed reply fragment and its failure status in the feed.
- The test runner shows each group result as it finishes and links to the HTML
  report after the final summary. Temporary report-write failures preserve the
  running test and its result.

### Fixed

- ChatGPT recognizes a newly created conversation and keeps its permanent ID.
  After the player chats in the same conversation outside the overlay, the overlay
  can receive the next reply associated with its own submission.
- The chat keeps its scroll position during rapid streaming, completion and
  late image layout. Capture can start from a focused chat on the first hotkey press.

### Removed

- Attaching, detaching and exiting a game no longer send service messages
  to the provider. Reply galleries no longer have a fixed image-count limit.

## 0.1.0 — 2026-11-20

The application connects a Windows game overlay to a selected ChatGPT conversation,
with text and image messages, streaming replies, in-game screenshots and
optional local chat history.
