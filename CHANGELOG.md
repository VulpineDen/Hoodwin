# Hoodwin changelog

## 1.0.2 — 2026-12-15

### Changed

- Both [Windows downloads](docs/PRODUCT.md#windows-setup) include .NET Desktop
  10.0.16. You can install Hoodwin or run the extracted ZIP without installing
  .NET Desktop separately. Future Hoodwin releases will carry runtime updates.
- Setup stores one copy of the application and shows the
  [Microsoft terms](packaging/windows/EULA.txt) for the bundled components
  after language selection. The ZIP includes the same terms in `EULA.txt`.
  Unattended installation now requires explicit agreement as described in
  [WINDOWS-SETUP.txt](packaging/windows/WINDOWS-SETUP.txt).

### Fixed

- Setup could keep asking for Visual C++ even after you installed the
  suggested download. Screen capture now includes the runtime it needs,
  so neither download requires a separate Visual C++ Redistributable.

## 1.0.1 — 2026-12-15

### Fixed

- Fixed a ChatGPT Web issue that could mark your message as **Failed** just
  as the reply finished, even though the answer was visible in the overlay.
  This could happen after several messages in the same conversation.

## 1.0.0 — 2026-12-12

### Added

- Choose the [Windows x64 installer or ready-to-run ZIP](docs/PRODUCT.md#windows-setup).
  Setup checks the required runtimes, lets you choose a folder and supports
  updates, repairs and removal. The ZIP includes offline setup instructions.
  Hoodwin and the installer are unsigned.
- Choose from eleven interface languages in **Preferences → General → Application**.
  Open windows update immediately. Setup suggests a language and remembers
  your choice. A fresh ZIP or source build starts in English.
- Use **Check for updates** in the gear menu or follow **View release** when
  Hoodwin finds a newer stable GitHub release. You choose when to download
  and install it.
- Switch between running games with **Attach**, even while a reply streams.
  The previous overlay closes and the reply continues in shared history.
  Repeating Attach in the same game shows **Already attached**.
- Open **About** for the running version, author, license, GitHub page and
  Ko-fi link. You can also reach Ko-fi directly from the launcher.
- Enable optional ChatGPT Web diagnostics to investigate connection delays,
  reply completion and image upload problems.
- Added a [privacy policy](PRIVACY.md), [contribution guide](CONTRIBUTING.md),
  [security reporting instructions](SECURITY.md) and GitHub issue forms.
  Hoodwin uses [GPL version 3 only](LICENSE). Both Windows downloads include
  the license and [third-party notices](THIRD-PARTY-NOTICES.md).

### Changed

- Installed, ZIP and source builds share one Windows user profile in
  `%LOCALAPPDATA%\Hoodwin`. Open it from General preferences. Uninstalling
  keeps the profile by default. **Delete my data** removes it for all copies,
  including the default Codex workspace.
- New profiles use **Alt+H** to attach, **Alt+C** for chat, **Alt+S** for
  capture and **Alt+T** for a region. Saved shortcuts take precedence.
  The response popup now stays visible for seven seconds after completion
  on new profiles.
- A slow connection check warns after 30 seconds by default and continues
  waiting for a valid reply until you cancel. The ChatGPT Web connection
  check replaces unsent text and clears pending attachments in the selected
  website composer before submitting its request.
- **Sign Out** has its own section above **Exit**. The launcher separates
  keyboard focus from pointer hover when navigating the menu.
- GitHub update checks compare versions locally. Prior ChatGPT message IDs
  stay in the active page. Hoodwin prunes expired game records, removes
  obsolete OpenClaw bootstrap credentials and limits manual transport logs.

### Fixed

- ChatGPT Web handles composer redraws, localized sign-out and reply controls,
  and unavailable attachment inputs. A failed upload before submission
  restores the draft for retry.
- OpenClaw keeps completed text visible during a stream reset. Hermes and
  OpenClaw can finish loading images after generation completes. Public
  image requests identify Hoodwin to hosts that require a user agent.
- Pending reply images survive game exit. A large turn containing an image
  no longer prevents the next message from entering history.
- Capture handles game windows extending beyond the display and excludes
  the taskbar from visible-area capture. Previews follow the full client
  area and close on the first Escape.
- Updates preserve unrelated files in the installation folder. Removal
  handles long paths, cleans up owned shortcuts and can retry interrupted
  profile deletion.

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
