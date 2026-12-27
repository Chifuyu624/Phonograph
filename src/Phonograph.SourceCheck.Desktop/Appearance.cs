// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Phonograph.SourceCheck.Desktop;

internal sealed partial class AnalysisWindow
{
    // Only project these preferences out of the player's profile. Never write it back.
    private sealed record Appearance(string Theme = "light", string? BackgroundImage = null, double BackgroundOpacity = .75);
    private static readonly JsonSerializerOptions ConfigOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly DispatcherTimer watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(550) };
    private DateTime? configStamp;
    private Appearance? preference;
    private string? temporaryTheme;
    private string? imageUrl, imagePath;
    private object? appearance;
    private bool dark;
    private Color? appliedCaption;

    private static string ProfileFolder()
    {
        var profile = Environment.GetEnvironmentVariable("PHONOGRAPH_PROFILE");
        return profile != null && Program.Local(profile) ? profile :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Phonograph");
    }

    private void StartAppearance()
    {
        ReadAppearance();
        watch.Tick += (_,_) => ReadAppearance();
        watch.Start();
    }

    private void ReadAppearance()
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder,"config.json"));
            var stamp = file.LastWriteTimeUtc;
            if (configStamp == stamp) return;
            Appearance choice = new();
            if (file.Exists)
            {
                using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                choice = JsonSerializer.Deserialize<Appearance>(input, ConfigOptions) ?? choice;
            }
            if (choice != preference)
            {
                temporaryTheme = null;
                ApplyAppearance(choice);
            }
            configStamp = stamp;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // A save can truncate the file briefly. Keep the last complete theme and retry.
            if (preference == null) ApplyAppearance(new());
        }
    }

    private void ToggleTheme()
    {
        temporaryTheme = temporaryTheme != null ? null : (dark ? "light" : "dark");
        ApplyAppearance(preference ?? new());
    }

    private void ApplyAppearance(Appearance choice)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "..", "wwwroot", "theme");
        WindowPalette palette;
        try { palette = WindowPalette.Read(directory, temporaryTheme ?? choice.Theme); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                    or ArgumentException or InvalidDataException or InvalidOperationException)
        {
            palette = WindowPalette.Read(null, "light");
        }
        appliedCaption = palette.Paint(this) ? palette.Caption : null;
        dark = palette.Dark;
        var accent = palette.Get("accent", palette.Text);
        browser.DefaultBackgroundColor = palette.BrowserColor;
        status.Foreground = new SolidColorBrush(palette.Text);
        progress.Foreground = new SolidColorBrush(accent);
        progress.Background = new SolidColorBrush(palette.Get("bg-elev-2", palette.Caption));
        progress.BorderThickness = new Thickness(0);

        var path = choice.BackgroundImage;
        if (path != imagePath)
        {
            imagePath = path != null && Program.Local(path) && Path.GetPathRoot(path)?.Length == 3 &&
                !path.AsSpan(2).Contains(':') && ImageType(path) != null && File.Exists(path) ? path : null;
            imageUrl = imagePath == null ? null : new Uri(new Uri(Page), "background/" + Guid.NewGuid().ToString("N")).AbsoluteUri;
        }
        preference = choice;
        // The report gets plain colors and an opaque, session-only URL. The on-disk report never sees this data.
        appearance = new {
            dark, temporary = temporaryTheme != null, wall = imageUrl,
            strength = Math.Clamp(choice.BackgroundOpacity,0,1),
            colors = new {
                bg = palette.Hex("bg", palette.Canvas), rail = palette.Hex("bg-elev", palette.Caption),
                field = palette.Hex("bg-elev-2", palette.Caption), hover = palette.Hex("bg-hover", palette.Caption),
                text = palette.Hex("text", palette.Text), dim = palette.Hex("text-dim", palette.Text),
                line = palette.Hex("border", palette.Caption), accent = palette.Hex("accent", accent),
                curve = palette.Hex("accent", accent),
                second = accent.B > accent.R ? (dark ? "#ffc372" : "#ae540a") : (dark ? "#64c8fd" : "#117cba")
            }
        };
        if (browser.Visibility == Visibility.Visible && browser.CoreWebView2 != null) Post(new { appearance });
    }

    private static string? ImageType(string path) => Path.GetExtension(path).ToLowerInvariant() switch {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp", _ => null
    };

    private async void ServeBackground(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs args, string path)
    {
        using var pending = args.GetDeferral();
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, closing.Token);
            if (closing.IsCancellationRequested) return;
            args.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes,false), 200, "OK",
                $"Content-Type: {ImageType(path)}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!closing.IsCancellationRequested)
                args.Response = environment.CreateWebResourceResponse(null, 404, "Not found", "Cache-Control: no-store");
        }
    }
}
