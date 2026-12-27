// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Phonograph;

// Shared by both WPF hosts. Keep the native frame, window controls and Snap behavior.
internal sealed class WindowPalette
{
    private readonly Dictionary<string, Color> colors = new();
    public Color Canvas => colors["bg"];
    public Color Text => colors["text"];
    public Color Caption => colors["bg-elev"];
    public bool Dark => Caption.R * 299 + Caption.G * 587 + Caption.B * 114 < 128000;
    public System.Drawing.Color BrowserColor => System.Drawing.Color.FromArgb(Canvas.R, Canvas.G, Canvas.B);

    private WindowPalette(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        // Copy only known colors. Never pass through a custom theme's stylesheet to a report.
        foreach (var key in new[] {"bg","bg-elev","text","border","bg-elev-2","text-dim","accent","bg-hover"})
        {
            if (!doc.RootElement.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) continue;
            var hex = value.GetString();
            if (string.IsNullOrWhiteSpace(hex) || hex.Contains(' ')) continue;
            // Retain the main player's support for named colors and short hex values.
            try { colors[key] = (Color)ColorConverter.ConvertFromString(hex); }
            catch (FormatException) { }
            catch (ArgumentException) { }
        }
        if (!colors.ContainsKey("bg") || !colors.ContainsKey("text") || !colors.ContainsKey("bg-elev"))
            throw new InvalidDataException("Missing window colors");
    }

    public static WindowPalette Read(string? directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains(':'))
            throw new ArgumentException("Invalid theme name");
        string? path = directory == null ? null : Path.Combine(directory, name + ".json");
        using Stream stream = File.Exists(path) ? File.OpenRead(path) :
            typeof(WindowPalette).Assembly.GetManifestResourceStream("Theme." + name + ".json")
            ?? throw new FileNotFoundException("Missing theme");
        return new WindowPalette(stream);
    }

    public Color Get(string name, Color fallback) => colors.GetValueOrDefault(name, fallback);
    public string Hex(string name, Color fallback)
    {
        var c = Get(name, fallback);
        return $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static int ColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    public bool Paint(Window window, Action<string>? log = null)
    {
        window.Background = new SolidColorBrush(Canvas);
        if (SystemParameters.HighContrast) return false;
        var handle = new WindowInteropHelper(window).Handle;
        bool success = true;
        void Set(int attribute, int value)
        {
            int result = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
            if (result < 0)
            {
                success = false;
                log?.Invoke($"标题栏 {attribute} 未生效，HRESULT={result:X8}");
            }
        }
        // DWMWA_USE_IMMERSIVE_DARK_MODE on recent Windows 10 builds.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Set(20, Dark ? 1 : 0);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            // Windows 11 also supports explicit caption, text and border colors.
            Set(35, ColorRef(Caption));
            Set(36, ColorRef(Text));
            Set(34, ColorRef(Get("border", Caption)));
        }
        return success;
    }
}
