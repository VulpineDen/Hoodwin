# Hoodwin Privacy Policy

Hoodwin connects your game overlay to the AI provider you choose. You can capture a screenshot, review it and cancel without sharing it. Pressing Send shares your message and any attached image with the selected chat. Hoodwin keeps its settings and optional chat history on your computer. It does not collect or send usage analytics or telemetry about how you use Hoodwin.

## Connecting a provider

When you open the launcher, Hoodwin checks access to the restored provider so it can show your choices. Picking a provider, agent or conversation can also trigger a lookup. The picker uses conversation titles and identifiers, which can include chats you have used outside Hoodwin. Hoodwin builds its in-game history from exchanges it handles.

**FOX IT!** sends a connection check to the selected conversation. It includes a request ID, explains the game prefix and asks the assistant to confirm its name. Creating a chat can also send a short introduction. These service messages can appear in the provider's chat. **FOX IT! automatically on startup** makes the same connection at startup if you enable it. It is off by default.

When connecting to ChatGPT Web, Hoodwin replaces any unsent text and removes pending attachments from the selected website composer before sending its connection check. Save anything you want to keep there before connecting, including when you enable automatic connection at startup.

| Provider | What it receives and what Hoodwin reads |
| --- | --- |
| **ChatGPT Web** | You sign in to the official website in Hoodwin's own browser window. The site receives your sign-in and maintains cookies and site data in a dedicated profile. Hoodwin reads sign-in status, page and sidebar titles, chat IDs and whether the selected composer has a draft. During a send, the page uses IDs of messages already on screen to identify the new turn. Hoodwin keeps that list only in the open page's memory. It follows the submitted message and its reply. OpenAI's terms and data controls apply to the chat. [OpenAI Privacy Policy](https://openai.com/policies/privacy-policy/) |
| **Local Codex** | Hoodwin finds the Codex CLI or uses the executable you select. It talks to the local App Server, identifies its client version, and reads the signed-in account, thread names and IDs, working folders, models and reasoning choices. It derives a local account identifier by hashing the account ID or email. It opens the selected thread without requesting its past turns. Codex receives the text, the path to any staged image and, for a new thread, the selected or default workspace. Codex can use files, tools and model services according to its configuration and permissions. |
| **Hermes** | Hoodwin contacts the gateway address you configure. You can sign in to its web app or redeem a local launch link. The gateway issues a connection ticket and supplies profiles, session titles and IDs, model information and reasoning settings. Hoodwin resumes the chosen session with prior messages omitted and follows the current request. |
| **OpenClaw** | Your gateway receives a signed pairing challenge response, a public device ID and key, client version, platform, requested permissions and any applicable sign-in credential. Hoodwin lists agents and sessions without requesting last-message previews. It subscribes to the selected session and matches reply and activity events to its own send. |

Your provider or gateway operator determines which model services and tools the agent may use and how long it keeps conversations. You can manage provider-side copies using that service's own controls.

## Attaching, capturing and sending

**Attach** selects the foreground game window. Hoodwin uses its window handle, process ID, start time, executable name and screen position to recognize the game and place the overlay. It registers your chosen Windows hotkeys. Attaching or detaching alone sends no game announcement.

**Capture** reads the visible part of the game's client area by default. This can include third-party overlays. If you enable **Use Windows Graphics Capture**, Hoodwin requests the game window directly from Windows, which can include parts of the client beyond the visible screen. For a region capture, Hoodwin takes a local frame and crops it to your selection. **Attach to chat** puts the previewed image in your draft. **Cancel** discards the preview. An explicit paste reads the text or image you paste. Hoodwin does not monitor the clipboard in the background.

**Send** submits the text and any attached image to the selected chat. If the connection is still preparing, one submission you have already confirmed can wait. Every ordinary submission includes the game's process name, for example `[Hoodwin | game=Cyberpunk2077]`. An image sent without a caption carries the prefix alone. **Hide game prefix in chat** hides the prefix on your screen. Your provider still receives it.

## Replies, images and external links

Hoodwin displays the reply and any supported activity indicators in the overlay. Images can arrive with the reply, through the gateway's media service, from a generated image file identified by Codex, or from a website linked in the reply.

Displaying a public image can automatically request its HTTPS URL and follow redirects. The image host and redirect destinations see the connecting IP address and the path and query requested from each host. The request identifies Hoodwin by name, version and public project URL. Hoodwin's public-image downloader sends no cookies or provider credentials. Provider-managed media can use the selected gateway's authorization or the embedded browser's copy of the resource.

Ordinary text links in the overlay are visible and copyable. Choosing Ko-fi or GitHub in Hoodwin opens the destination in your default browser. That browser and the destination handle the visit.

## Local history and your controls

Open **Preferences → General → Open data folder** to see the profile shared by Hoodwin copies under your Windows account. Its usual location is `%LOCALAPPDATA%\Hoodwin\`. The folder uses your Windows account's file permissions. Hoodwin uses Windows per-user encryption (DPAPI) for stored gateway credentials and OpenClaw's private signing key. Saved chat text, images and diagnostic files can be readable to anyone with access to the folder.

| What you can do | What happens |
| --- | --- |
| **Turn off saving** in **Preferences → Memory** | **Save and restore chat history on this computer** is on by default. Turning it off keeps the existing archive. New exchanges remain available during that application session and can use temporary disk space. |
| **Change History depth** | By default the local feed keeps the latest 50 turns across your games and providers, including questions, replies and attachments. Lowering the depth removes excess older turns and their images. |
| **Clear history** in **Preferences → Memory** | After confirmation, Hoodwin clears the saved feed and completed entries from the current session, including their images. You keep your draft. An unfinished exchange can continue and is excluded from subsequent history saving. Settings, sign-ins, existing recovery records and provider copies have separate lifetimes. |
| **Sign Out** from the launcher | ChatGPT signs out through its website. Hermes clears the selected gateway's local sign-in and grant. OpenClaw forgets the sign-in credential and retains its device pairing identity. Codex sign-in is managed by the Codex client. Disconnecting alone preserves sign-in. |
| **Uninstall** | **Keep my data** is selected by default. **Delete my data** removes this Windows user's shared Hoodwin folder, including its default Codex workspace and any files you placed there. Workspaces you selected elsewhere and conversations held by providers stay with their owners. |

### Other files in the data folder

- **Settings and sign-in.** Hoodwin keeps preferences, hotkeys, overlay placement, selected destinations and relevant paths across restarts. Its browser profiles store their own cookies, site data and cache. Hoodwin does not import history from your regular browser.
- **Temporary files.** Session text and images can spill to disk, even with history saving off. A normal exit cleans up session files. A later session reclaims abandoned files. Codex input images are staged for the operation and deleted when the file is closed. Startup also reclaims unused staged images.
- **Recovery.** While a send is pending, a local receipt can contain submitted text, the game prefix, attachment metadata and delivery identifiers. Active receipts omit image bytes. If an operation is interrupted, Hoodwin can retain a separate recovery record with available text and media, even with history saving off. Restart retires the receipt without replaying the send. Completed recovery records stay under `recovery\recovery-records\` until you delete them. The game-session file lets Hoodwin recognize a still-running game after reattachment. It prunes confirmed expired process entries when it checks them.
- **Diagnostics.** Size-limited local logs record connection errors and capture attempts. Capture logs can include process names and IDs, window classes and screen geometry for the game, foreground window, blocking windows and Hoodwin itself. They omit window titles, clipboard contents and screenshot pixels. Startup timing logs are opt-in under **Preferences → Debug**. Hoodwin does not upload these logs.
- **Optional ChatGPT Web diagnostics.** In **Preferences → Debug** you can record connection stages, timing, app version and check results. A separate option records a limited description of the web page controls used to detect replies and select image upload fields. Each new recording replaces the previous report of that type in the local `diagnostics` folder. Turning the option off leaves the last report in place. [Diagnostic file names](docs/PRODUCT.md#connection-and-game-sessions)
- **Manual transport mode.** If you explicitly start Hoodwin with `--transport-poc`, it shares the ChatGPT sign-in profile. You can select an image file, paste an image, inspect the open page or recover a specific reply. The mode keeps command results, diagnostic events and the last reply in `manual-transport\`. These can include page structure, conversation and message IDs, and reply text. It keeps up to two event logs of 256 KiB each. You can remove these records from the data folder after closing Hoodwin.

## GitHub update checks

Hoodwin asks GitHub for the latest public Hoodwin release at startup when a check is due, and approximately every 24 hours while it is running. You can also choose **Check for updates** in the launcher. GitHub sees the connecting IP address and a GET request for the public release metadata, with `User-Agent: Hoodwin` and a JSON format header. The request has no body, cookies, account credentials or installed version. Hoodwin compares the version on your device and keeps the last attempt, retry time and offered version locally. Opening an offered release page is a separate action in your default browser. [GitHub General Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)

## Microsoft Edge WebView2

Hoodwin uses Microsoft's WebView2 runtime for ChatGPT Web and browser-based Hermes sign-in. Microsoft collects required runtime diagnostics. Windows **Settings → Privacy & security → Diagnostics & feedback** controls optional diagnostic reporting, which can include WebView2 usage or failures. WebView2 can send crash reports to Microsoft. It also uses Microsoft Defender SmartScreen by default, which sends information about sites or downloads to Microsoft for reputation checks. [WebView2 data and privacy](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/data-privacy) · [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement)
