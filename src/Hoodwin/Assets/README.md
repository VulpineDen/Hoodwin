# Hoodwin artwork

## Desktop identity

`fox-face.png` is the cropped transparent master derived from the supplied FoxFace
artwork. The two embedded PNGs use the same proportions. Use `fox-header-main.png`
for the main window (294 px wide) and `fox-header-preferences.png` for the
compact header (180 px wide). These widths allow both images to be drawn at up
to three times their respective reference sizes.

`Hoodwin.ico` supplies the executable, notification area and desktop forms.
It includes 32-bit frames at 16, 20, 24, 28, 32, 40, 48, 64, 96, 128 and
256 pixels. All build inputs are in this directory.

`ko-fi-button.png` is the transparent 540 × 132 pixel raster of the [README
badge](../../../assets/readme/ko-fi-button.svg). About displays it at 180 × 44
device-independent pixels and opens the same Hoodwin Ko-fi page.

## Provider icons

The desktop provider selector embeds the publisher artwork for each product.
The ChatGPT and Codex marks belong to OpenAI.

| Asset | Publisher source |
| --- | --- |
| `provider-chatgpt.png` | Lossless PNG encoding of the [ChatGPT touch icon](https://cdn.oaistatic.com/assets/apple-touch-icon-mz9nytnj.webp) from OpenAI. |
| `provider-codex.png` | OpenAI Windows package `OpenAI.Codex` 26.1120.6357.0, `webview/assets/codex-app-ga-logo.dfddfb85d7.png` inside the application archive. |
| `provider-hermes.png` | [Hermes Agent website icon](https://github.com/NousResearch/hermes-agent/blob/1e801ff623d4ddb31601cfe4ed8354b563ae9d8e/website/static/img/apple-touch-icon.png) from Nous Research. |
| `provider-openclaw.png` | [OpenClaw Control UI icon](https://github.com/openclaw/openclaw/blob/main/ui/public/apple-touch-icon.png) from OpenClaw. |

## Image-loading fox

`fox-image-placeholder.png` is the bundled, transparent image-loading mascot.
Generated on 2026-11-11 using the built-in `image_gen` tool, at the user's request.
The original generated PNG is preserved; the UI shares one frozen 192-pixel decode
and displays it at up to 96 logical pixels. No external image request is required.

## Generation prompt (current product spelling)

Use case: stylized-concept. Asset type: a small image-loading placeholder mascot
for Hoodwin, a dark desktop gaming chat overlay. Create one charming orange fox
HEAD with alert large ears, cream cheeks, friendly clever eyes, holding the top
edge of a small rectangular artist canvas in its teeth. The canvas contains a
simple mountain-and-sun picture, recognizable as an image. Polished hand-painted
game UI illustration with clean bold silhouette, restrained detail, readable at
96 pixels, warm orange/cream fur, dark navy outlines. Centered square composition,
generous transparent padding, no body, no text, no letters, no UI frame, no
background scene, no shadow backdrop. Actual transparent background, crisp clean
alpha edges. A finished single mascot asset, not a sheet or mockup.
