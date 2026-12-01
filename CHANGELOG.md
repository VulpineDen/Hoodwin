# GameFox changelog

## 0.5.0 — 2026-12-01

### Added

- Choose ChatGPT Web, local Codex App Server, Hermes Gateway Webapp or OpenClaw
  Gateway WebSocket in Settings. Select an existing conversation or create a
  persistent one. The picker offers provider-specific agent, profile, model
  and reasoning controls where supported.
- Each ordinary message carries the attached game's process name, for example
  `[GameFox | game=Cyberpunk2077]`. The prefix is hidden in GameFox by default
  and can be shown in Settings.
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
  After the player chats in the same conversation outside GameFox, the overlay
  can receive the next reply associated with its own submission.
- The chat keeps its scroll position during rapid streaming, completion and
  late image layout. Capture can start from a focused chat on the first hotkey press.

### Removed

- Attaching, detaching and exiting a game no longer send service messages
  to the provider. Reply galleries no longer have a fixed image-count limit.

## 0.1.0 — 2026-11-20

GameFox connects a Windows game overlay to a selected ChatGPT conversation,
with text and image messages, streaming replies, in-game screenshots and
optional local chat history.
