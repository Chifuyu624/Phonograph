// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Phonograph.App;

internal static partial class Program
{
    private static void DialogTests()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var owner = new Window { Width = 900, Height = 700, Top = -3000, Left = -3000, ShowActivated = false,
            ShowInTaskbar = false, Background = new SolidColorBrush(Color.FromRgb(11,13,18)) };
        owner.Show();
        void Capture(ModelDialog window, string name)
        {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
            png.Save(file);
        }
        var settings = new ModelDialog(owner);
        void Submit() => settings.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        settings.ContentRendered += (_, _) =>
        {
            Check(settings.KeyBox.Password.Length == 0 && settings.Enable.IsChecked == true, "key not prefilled");
            Capture(settings, "settings");
            settings.Endpoint.Text = "http://remote.invalid";
            Submit();
            Check(settings.Problem.IsVisible && settings.IsVisible, "HTTP rejected");
            settings.Endpoint.Text = "http://127.0.0.1:8080/v1/chat/completions";
            Check(settings.FindName("Limit") == null && settings.FindName("Preview") == null, "no quota or send dialog");
            settings.Model.Text = "";
            Submit();
            Check(settings.IsVisible && settings.Problem.Text.Contains("模型名称"), "empty model rejected");
            settings.Model.Text = "updated";
            Submit();
        };
        var result = settings.ShowSettings(true, Endpoint, "local-model", true);
        Check(result.ClearKey && result.ApiKey == "" && result.Model == "updated", "dialog result");
        owner.Close();
        app.Shutdown();
    }
}
