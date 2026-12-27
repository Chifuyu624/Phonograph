// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Diagnostics;
using System.Windows;

namespace Phonograph.App;

// Fixed Microsoft endpoints only. Browser and Windows own download and installation.
internal static class RuntimeDownloads
{
    internal const string WebView = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    private const string VcX64 = "https://aka.ms/vc14/vc_redist.x64.exe";

    internal static void OpenWebView() => Open(WebView);
    internal static void OpenVisualCpp() => Open(VcX64);

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.Exception)
        {
            MessageBox.Show(UiLanguage.T("无法打开浏览器，请手动访问以下地址。") + "\n\n" + url,
                "Phonograph", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
