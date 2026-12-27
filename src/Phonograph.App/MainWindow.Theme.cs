// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Windows.Media;

namespace Phonograph.App
{
    public partial class MainWindow
    {
        private void ApplyWindowTheme(string name)
        {
            try
            {
                var theme = WindowPalette.Read(Path.Combine(AppContext.BaseDirectory, "wwwroot", "theme"), name);
                theme.Paint(this, message => StartupLog.Write(message));
                StartupTitle.Foreground = new SolidColorBrush(theme.Text);
                Web.DefaultBackgroundColor = theme.BrowserColor;

                // Remember the WebView choice so the next window can paint before navigation.
                var settings = AppServices.Instance.LoadConfig();
                if (settings.Theme != name)
                {
                    settings.Theme = name;
                    AppServices.Instance.SaveConfig(settings);
                }
            }
            catch (Exception ex)
            {
                StartupLog.Write("无法应用窗口配色 " + name + " " + ex.Message);
            }
        }
    }
}
