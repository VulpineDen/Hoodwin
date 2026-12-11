using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Hoodwin.Setup
{
    // Pre-manifest builds reused version 1.0.0 with four different file lists.
    // Each digest and list comes from the same retained installer's build.json payload.
    internal static class LegacyInstallerInventory
    {
        static readonly string[] Runtime = {
            "BouncyCastle.Cryptography.dll", "Emoji.Wpf.dll", "HdrCaptureNative.dll",
            "Hoodwin.deps.json", "Hoodwin.dll", "Hoodwin.exe", "Hoodwin.runtimeconfig.json",
            "Markdig.dll", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
            "Stfu.dll", "Typography.GlyphLayout.dll", "Typography.OpenFont.dll", "Uninstall.exe",
            @"runtimes\win-arm64\native\WebView2Loader.dll", @"runtimes\win-x64\native\WebView2Loader.dll",
            @"runtimes\win-x86\native\WebView2Loader.dll"
        };
        static readonly string[] Notices = { "LICENSE", "THIRD-PARTY-NOTICES.md" };
        static readonly string[] IndividualLicenses = {
            @"licenses\Apache-2.0.txt", @"licenses\BouncyCastle.txt", @"licenses\CC-BY-SA-4.0.txt",
            @"licenses\FreeType.txt", @"licenses\Hermes.txt", @"licenses\Markdig.txt",
            @"licenses\NSIS-Modern-UI.txt", @"licenses\NSIS.txt", @"licenses\OpenClaw.txt",
            @"licenses\Typography.txt", @"licenses\Unicode-Data.txt", @"licenses\WTFPL.txt",
            @"licenses\WebView2-LICENSE.txt", @"licenses\WebView2-NOTICE.txt",
            @"licenses\dotnet-LICENSE.txt", @"licenses\dotnet-NOTICES.txt"
        };

        internal static string[] Identify(string uninstallPath)
        {
            // Read only ordinary files. The caller also checks every installation path component.
            if (!File.Exists(uninstallPath) || (File.GetAttributes(uninstallPath) & FileAttributes.ReparsePoint) != 0)
                return null;
            string digest;
            using (var file = File.OpenRead(uninstallPath))
            using (var sha = SHA256.Create())
            {
                const int LargestRecordedUninstallerBytes = 501858;
                if (file.Length > LargestRecordedUninstallerBytes) return null;
                digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            }
            switch (digest)
            {
                case "8075049B8D1BD037AEB1289454A879374A12113C6473072BEB0AB73632128E80":
                case "463437CE9963CFB9EDEE71F3356F449C7816256E1A711545EBA13C34A24AE144":
                case "9136B5D7E487EAB06A4DA56FF3370F928220D54B873F0EFA393E7FB975D5B8CE":
                case "20CA76370F7C402AC891780AB9204CD12A54821C2CA4818BC3192F364BCBFE59":
                case "7517497849094AA3D3F1B2C906B049A7967636EE2EE203A97E5D5ED0979FD665":
                case "E5258A669B7E51BEBB807A6D819FB2F0523C13390F72612D881CD41F73BCFA29":
                case "B5324469A1C601DCDBE88E6E0A44C5DC5DD5B58D10D4C3FFE40E5F6F45C6E2CB":
                    return Runtime.ToArray();
                case "B90EBD1C16317F934B69D7858BE5213E604BDC1E0B8D86FB474B2FF1214F152E":
                    return Runtime.Concat(Notices).Concat(IndividualLicenses).ToArray();
                case "B48B83BF591A7CE70D9D59B61DADD50FB367276635D1CD5BB0DE957C43D531C2":
                    return Runtime.Concat(Notices).ToArray();
                case "B643EE6EE9A31D1FB718E1E9EEEB79CF991CC7452356238B72299D963E4C422E":
                case "71B7AFF2DC2DFFBFDC091786AD928D39B643546FDC7F59BCC9415BF891D0D447":
                case "38E94654EFC7D77A9E3E26D78F3AECB3F9DE99E2FAAECA5011831694D9947B51":
                case "D4A332A6249B6634DCEA71A12B9DA5A87E145E2686280DB8F706F05CE9327680":
                case "74E4322C5C61EBC0FC169621A45FBA8E5A16756391812049AC202FA509DEBD48":
                case "5E20BF975D7FFF0BD7B5AB944EF5AA354C51E4DDD633ECD1A3D3E38FDD4CE156":
                case "EC0E06A7C47EDB1D9A037855E7AF586FD67E4B7DE8B33943DA432169E80FC54A":
                case "B6BD7F50B5A44CDBC88759DEB349CDD549F7CC42A607C6ECF0A4AA88456DE461":
                    return Runtime.Concat(Notices).Concat(new[] { "WINDOWS-SETUP.txt" }).ToArray();
                default:
                    return null;
            }
        }
    }
}
