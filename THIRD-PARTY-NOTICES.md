# Hoodwin license and third-party notices

Hoodwin software © 2026 Vladyslav Merdov. You may redistribute and modify
Hoodwin under the GNU General Public License, version 3 only. Hoodwin is
provided without warranty to the extent permitted by law. Sections 15–17
cover warranty and liability. See the accompanying [project license](LICENSE).

For the source and build scripts for an official Windows release, open its
matching version tag and choose **Source code**. The components below retain
their own terms. Their license texts are included in the `licenses` directory
beside this file. [Hoodwin releases](https://github.com/VulpineDen/Hoodwin/releases)

## Windows application

| Component | Distributed files and notices |
| --- | --- |
| Bouncy Castle C# 2.7.0 | `BouncyCastle.Cryptography.dll`. The library uses the MIT License and incorporates Apache Ant BZip2, JCraft/zlib, Falcon, Blake2Fast and Serpent S-box code. [Component notices](licenses/BouncyCastle.txt) · [Apache License 2.0](licenses/Apache-2.0.txt) · [Release source](https://github.com/bcgit/bc-csharp/tree/4007498b13582d90ee1eda5d9920c324428b98b3) |
| Markdig 1.6.0 | `Markdig.dll`. BSD 2-Clause, including Miha Zupan's compact prefix tree. The CommonMark.NET entity and HTML helpers include work by Kārlis Gaņģis under BSD 3-Clause. [Notices](licenses/Markdig.txt) · [Release source](https://github.com/xoofx/markdig/tree/8b4ffd59be3c5d7e80b5c097ec384e7c583ceb0f) |
| Microsoft Edge WebView2 SDK 1.0.4314.35 | `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll` and native `WebView2Loader.dll` for ARM64, x64 and x86. Microsoft's BSD 3-Clause terms and third-party notices cover the SDK distribution, including ANTLR and StringTemplate. The browser runtime is installed separately. [SDK license](licenses/WebView2-LICENSE.txt) · [SDK notices](licenses/WebView2-NOTICE.txt) · [Exact SDK package](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35) |
| Emoji.Wpf 0.3.4 and Stfu 0.1.1 | `Emoji.Wpf.dll` and `Stfu.dll` by Sam Hocevar and contributors. Additional credits for embedded data and artwork appear below. [WTFPL v2](licenses/WTFPL.txt) · [Emoji.Wpf source](https://github.com/samhocevar/emoji.wpf/tree/488c716cd4255506fe073e3d80ecbbfdfe4c6cf5) · [Stfu source](https://github.com/samhocevar/stfu/tree/53eda62f1a30b7b570dfb15deb5dcce04cca9f5d) |
| Typography.GlyphLayout and Typography.OpenFont | Both DLLs come from the Typography revision bundled with Emoji.Wpf. The compiled projects include MIT and Apache-2.0 code, FreeType contributions and Adobe glyph lists. [Component notices](licenses/Typography.txt) · [FreeType license](licenses/FreeType.txt) · [Apache License 2.0](licenses/Apache-2.0.txt) · [Bundled source](https://github.com/samhocevar-forks/typography/tree/e413bc6c20709d71ed6f06e152eaa63a891cdd11/Build/N20) |
| Microsoft .NET apphost | `Hoodwin.exe` uses the .NET native application host. [MIT license](licenses/dotnet-LICENSE.txt) · [Upstream .NET runtime notices](licenses/dotnet-NOTICES.txt) · [.NET 10.0.13 host source](https://github.com/dotnet/runtime/tree/v10.0.13/src/native/corehost) |

### Emoji data and flag artwork

Emoji.Wpf embeds Unicode Emoji 15.0 test data, © 2022 Unicode, Inc.
[Unicode data license](licenses/Unicode-Data.txt) · [Data used in this build](https://github.com/samhocevar/unicode-emoji/blob/963e436f8ab08184c36c25032aec22a8eb85e05a/emoji-test.txt)

Emoji.Wpf adapted country, subdivision and other flag artwork by OpenMoji
contributors into WPF drawing resources for Windows 10 and 11. The adapted
artwork is distributed under Creative Commons Attribution-ShareAlike 4.0
International. [OpenMoji](https://openmoji.org/) · [CC BY-SA 4.0 license](licenses/CC-BY-SA-4.0.txt) · [Flag generation and adaptations](https://github.com/samhocevar/emoji.wpf/tree/488c716cd4255506fe073e3d80ecbbfdfe4c6cf5/Utils/Flags)

Emoji.Wpf converted character mappings from the English Wikipedia articles
*Webdings* and *Wingdings* into text lookup tables. Credit belongs to their
contributors. The article histories identify the authors. Windows supplies
the actual fonts. [Webdings history](https://en.wikipedia.org/w/index.php?title=Webdings&action=history) · [Wingdings history](https://en.wikipedia.org/w/index.php?title=Wingdings&action=history) · [CC BY-SA 3.0, applicable to the source articles at the time](https://creativecommons.org/licenses/by-sa/3.0/) · [Adapted tables](https://github.com/samhocevar/emoji.wpf/tree/488c716cd4255506fe073e3d80ecbbfdfe4c6cf5/Emoji.Wpf/WinFonts)

## Windows installer

The installer and uninstaller use NSIS 3.13, Modern UI 2 and the System,
nsDialogs and nsExec plug-ins. The System plug-in credits Nik Medved and
NSIS contributors. The nsExec plug-in credits Robert Rainwater, Justin
Frankel and Amir Szekely. The main setup uses the LZMA compression module.
The NSIS notices include the zlib/libpng terms and the Common Public License
1.0 with the authors' LZMA linking exception. The original source for the
module is available in `nsis-3.13-src.tar.bz2`. [NSIS licenses and exception](licenses/NSIS.txt) · [Modern UI 2 license](licenses/NSIS-Modern-UI.txt) · [NSIS 3.13 source archive](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/nsis-3.13-src.tar.bz2/download)

## Provider artwork

The provider names and marks identify services that Hoodwin can connect to.
Rights in those marks belong to their respective owners. Hoodwin's software
license grants no trademark rights or endorsement.

- ChatGPT and Codex are OpenAI marks. The ChatGPT image comes from OpenAI's touch icon. The Codex image comes from the OpenAI Codex Windows application, version 26.1120.6357.0. [OpenAI brand guidelines](https://openai.com/brand/)
- The Hermes Agent icon comes from Nous Research. [Hermes license](licenses/Hermes.txt) · [Original icon](https://github.com/NousResearch/hermes-agent/blob/1e801ff623d4ddb31601cfe4ed8354b563ae9d8e/website/static/img/apple-touch-icon.png)
- The OpenClaw icon comes from the OpenClaw Control UI. The separate sign-in illustration adapts the provider icon. [OpenClaw license](licenses/OpenClaw.txt) · [Original icon](https://github.com/openclaw/openclaw/blob/main/ui/public/apple-touch-icon.png) · [OpenClaw brand kit](https://github.com/openclaw/carapace/tree/main/brand-kit)

## Images in the source distribution

The README provider cards also display the marks identified above. The
gameplay GIFs are edited recordings by Vladyslav Merdov. Game imagery belongs
to its respective rights holders. These unofficial examples are unaffiliated
with and have not been endorsed by the publishers.

| Example | Game and rights holder |
| --- | --- |
| Puzzle help | Cyberpunk 2077, CD PROJEKT RED. [Fan content guidelines](https://www.cdprojektred.com/en/fan-content) |
| Crafting | Enshrouded and its content are the property of Keen Games GmbH. [Fan project guidelines](https://seafile.keengames.com/f/fb6dd5e1ca764daf9a99/) |
| Translation | Eco, Strange Loop Games. [Game content ownership](https://wiki.play.eco/en/Eco:Copyrights) |

The Klingon Empire flag SVG accompanying the README is by **Oren neu dag**.
The file page records the author's attribution condition. The national flag
icons in the README are served by GitHub. [Klingon Empire Flag, author and usage terms](https://commons.wikimedia.org/wiki/File:Klingon_Empire_Flag.svg)
