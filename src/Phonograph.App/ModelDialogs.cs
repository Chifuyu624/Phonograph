// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Phonograph.App;

internal static class ModelDialogs
{
    internal static ModelEdit Edit(Window owner, bool enabled, string endpoint, string model,
        bool hasKey) => new ModelDialog(owner).ShowSettings(enabled, endpoint, model, hasKey);
}

internal partial class ModelDialog : Window
{
    private ModelEdit _result;
    private string _originalAddress;
    private bool _hasKey;

    internal ModelDialog(Window owner)
    {
        InitializeComponent();
        TranslateControls(this);
        Owner = owner;
        if (owner == null) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MaxHeight = Math.Min(SystemParameters.WorkArea.Height, Math.Max(400, owner?.ActualHeight ?? 640));
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        SetColors(owner);
    }

    private static void TranslateControls(DependencyObject parent)
    {
        foreach (var node in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (node is ContentControl field && field.Content is string text) field.Content = UiLanguage.T(text);
            if (node is TextBlock block && !string.IsNullOrEmpty(block.Text)) block.Text = UiLanguage.T(block.Text);
            string label = System.Windows.Automation.AutomationProperties.GetName(node);
            if (!string.IsNullOrEmpty(label)) System.Windows.Automation.AutomationProperties.SetName(node,UiLanguage.T(label));
            TranslateControls(node);
        }
    }

    internal ModelEdit ShowSettings(bool enabled, string endpoint, string model, bool hasKey)
    {
        Title = UiLanguage.T("选歌模型");
        Enable.IsChecked = enabled;
        Endpoint.Text = _originalAddress = endpoint?.Trim() ?? "";
        Model.Text = model ?? "";
        _hasKey = hasKey;
        ClearKey.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;
        Endpoint.TextChanged += (_, _) => ExplainKey();
        ClearKey.Checked += (_, _) => ExplainKey();
        ClearKey.Unchecked += (_, _) => ExplainKey();
        ExplainKey();
        Submit.Content = UiLanguage.T("保存");
        Submit.IsDefault = true;
        ContentRendered += (_, _) => Endpoint.Focus();
        try { return ShowDialog() == true ? _result : null; }
        finally { KeyBox.Clear(); }
    }

    private bool AddressChanged => _hasKey && Endpoint.Text.Trim() != _originalAddress;

    private void ExplainKey()
    {
        bool clear = ClearKey.IsChecked == true;
        KeyBox.IsEnabled = !clear;
        if (clear) KeyBox.Clear();
        KeyTip.Text = clear ? UiLanguage.T("保存后会清除密钥。") :
            AddressChanged ? UiLanguage.T("地址已更改。请重新输入密钥，留空会清除旧密钥。") :
            _hasKey ? UiLanguage.T("已保存密钥。留空保持不变，输入新密钥可替换。") :
            UiLanguage.T("服务无需认证时可留空。");
    }

    private void ShowError(Control field, string message)
    {
        Problem.Text = UiLanguage.T(message);
        Problem.Visibility = Visibility.Visible;
        field.Focus();
        field.BringIntoView();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var address = Endpoint.Text.Trim();
        var model = Model.Text.Trim();
        bool enabled = Enable.IsChecked == true;
        try
        {
            if (enabled || address.Length > 0) ModelService.Address(address);
        }
        catch (ModelService.Problem error)
        {
            ShowError(Endpoint, error.Message);
            return;
        }
        if (enabled && model.Length == 0 || model.Any(char.IsControl))
        {
            ShowError(Model, UiLanguage.T("请填写服务商提供的模型名称。"));
            return;
        }
        var key = KeyBox.Password.Trim();
        if (key.Length > 0 && address.Length == 0)
        {
            ShowError(Endpoint, UiLanguage.T("请先为密钥指定服务地址。"));
            return;
        }
        if (key.Any(c => c < 33 || c > 126))
        {
            ShowError(KeyBox, UiLanguage.T("密钥中含有不可用的字符，请检查后重试。"));
            return;
        }
        _result = new ModelEdit(enabled, address, model, key,
            ClearKey.IsChecked == true || (AddressChanged && key.Length == 0));
        DialogResult = true;
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !CloseButton.IsMouseOver) DragMove();
    }

    private void CloseDialog(object sender, RoutedEventArgs e) => DialogResult = false;

    private void SetColors(Window owner)
    {
        string[] names = ["bg", "bg-elev", "bg-elev-2", "text", "text-dim", "accent", "accent-text", "border"];
        Brush[] fallback = [SystemColors.WindowBrush, SystemColors.WindowBrush, SystemColors.ControlBrush,
            SystemColors.WindowTextBrush, SystemColors.WindowTextBrush, SystemColors.HighlightBrush,
            SystemColors.HighlightTextBrush, SystemColors.ActiveBorderBrush];
        for (int i = 0; i < names.Length; i++) Resources[names[i]] = fallback[i];
        if (SystemParameters.HighContrast || owner?.Background is not SolidColorBrush canvas) return;

        // Match the current shell even if the user has not saved a theme preference yet.
        var directory = Path.Combine(AppContext.BaseDirectory, "wwwroot", "theme");
        foreach (var theme in new[] { "midnight", "light", "dark", "daylight", "amber" })
        {
            try
            {
                var file = Path.Combine(directory, theme + ".json");
                if (!File.Exists(file)) continue;
                using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                Color Read(string name) => (Color)ColorConverter.ConvertFromString(json.RootElement.GetProperty(name).GetString());
                if (Read("bg") != canvas.Color) continue;
                var brushes = names.Select(name => new SolidColorBrush(Read(name))).ToArray();
                for (int i = 0; i < names.Length; i++) Resources[names[i]] = brushes[i];
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or FormatException or ArgumentException or System.Collections.Generic.KeyNotFoundException) { }
        }
    }
}
