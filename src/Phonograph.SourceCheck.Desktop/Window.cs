// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Entry = Phonograph.SourceCheck.Program.Entry;

namespace Phonograph.SourceCheck.Desktop;

// A separate x64 process; no access to the playing stream or its device.
internal sealed partial class AnalysisWindow : Window
{
    private const string Page = "https://sourcecheck.phonograph.local/index.html";
    private readonly WebView2 browser = new();
    private readonly Grid root = new();
    private readonly StackPanel splash = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 340 };
    private readonly TextBlock status = new() { FontSize = 17, TextAlignment = TextAlignment.Center, Text = UiLanguage.T("正在准备音源分析"), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progress = new() { Height = 5, Margin = new Thickness(0, 20, 0, 16), IsIndeterminate = true, Foreground = new SolidColorBrush(Color.FromRgb(239,49,87)) };
    private readonly Button pause = new() { Content = UiLanguage.T("暂停"), Padding = new Thickness(20,6,20,6), Visibility = Visibility.Collapsed };
    private readonly Button back = new() { Content = UiLanguage.T("取消"), Padding = new Thickness(20,6,20,6), Visibility = Visibility.Collapsed, Margin = new Thickness(12,0,0,0) };
    private readonly ManualResetEventSlim gate = new(true);
    private readonly string[] request;
    private string folder = ProfileFolder();
    private string cache => Path.Combine(folder,"source-check");
    private readonly CancellationTokenSource closing = new();
    private CancellationTokenSource? operation;
    private CancellationTokenSource? comparison;
    private AlignedSpectra? aligned;
    private bool busy;
    private string template = "", report = "";
    private List<Entry> entries = [];
    private List<Track> measured = [];

    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application();
        UiLanguage.Use(Environment.GetEnvironmentVariable("PHONOGRAPH_UI_LANGUAGE") ??
            UiLanguage.Preference(ProfileFolder()));
        return app.Run(new AnalysisWindow(args));
    }

    internal AnalysisWindow(string[] args)
    {
        request = args;
        Title = UiLanguage.T("音源分析");
        Width = Math.Min(1230, SystemParameters.WorkArea.Width*.93);
        Height = Math.Min(865, SystemParameters.WorkArea.Height*.93);
        MinWidth = Math.Min(680, Width); MinHeight = Math.Min(490, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = root;
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(pause); controls.Children.Add(back);
        splash.Children.Add(status); splash.Children.Add(progress); splash.Children.Add(controls);
        root.Children.Add(splash);
        root.Children.Add(browser);
        browser.Visibility = Visibility.Hidden;
        browser.AllowExternalDrop = false;
        pause.Click += (_,_) => {
            if(gate.IsSet) { gate.Reset(); pause.Content = UiLanguage.T("继续"); status.Text = UiLanguage.T("已暂停"); }
            else { gate.Set(); pause.Content = UiLanguage.T("暂停"); status.Text = UiLanguage.T("正在分析"); }
        };
        back.Click += (_,_) => {
            if (report == "") Close();
            else { operation?.Cancel(); gate.Set(); }
        };
        SourceInitialized += (_,_) => StartAppearance();
        Closed += (_,_) => { watch.Stop(); closing.Cancel(); gate.Set(); browser.Dispose(); };
        Loaded += Ready;
    }

    private async void Ready(object sender, RoutedEventArgs e)
    {
        try
        {
            template = Program.ReportTemplate();
            if (!template.Contains("__REPORT_JSON__")) throw new InvalidDataException();
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(cache,"webview"));
            if(closing.IsCancellationRequested) return;
            await browser.EnsureCoreWebView2Async(environment);
            if(closing.IsCancellationRequested) return;
            var core = browser.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.NavigationStarting += (_,a)=>a.Cancel = a.Uri != Page;
            core.NewWindowRequested += (_,a)=>a.Handled = true;
            core.PermissionRequested += (_,a)=>a.State=CoreWebView2PermissionState.Deny;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_,a)=>{
                if (a.ResourceContext == CoreWebView2WebResourceContext.Image && a.Request.Uri == imageUrl && imagePath != null)
                {
                    ServeBackground(environment, a, imagePath);
                    return;
                }
                bool allow = a.Request.Uri == Page && a.ResourceContext == CoreWebView2WebResourceContext.Document;
                a.Response = environment.CreateWebResourceResponse(
                    allow ? new MemoryStream(Encoding.UTF8.GetBytes(report)) : null,
                    allow ? 200 : 404, allow ? "OK" : "Not found",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
            core.NavigationCompleted += async (_,a)=>{
                if(!a.IsSuccess) { Failure(UiLanguage.T("无法加载报告，关闭窗口后可重试。")); return; }
                try
                {
                    var current = appearance;
                    await browser.ExecuteScriptAsync($"applyAppearance({JsonSerializer.Serialize(current)})");
                    if (closing.IsCancellationRequested) return;
                    if (current != appearance) Post(new { appearance });
                }
                catch(Exception) when (closing.IsCancellationRequested) { return; }
                catch(InvalidOperationException) { Failure(UiLanguage.T("无法加载报告，关闭窗口后可重试。")); return; }
                browser.Visibility = Visibility.Visible;
                splash.Visibility = Visibility.Collapsed;
                browser.Focus();
                LoadedReport();
            };
            core.WebMessageReceived += Message;
            await Load(request.Length == 0 ? null : request,false);
        }
        catch(Exception ex) { Failure(UiLanguage.T("音源分析启动失败，请检查 WebView2 与组件是否完整。")+ex.GetType().Name); }
    }

    partial void LoadedReport();

    private void Failure(string message)
    {
        if (closing.IsCancellationRequested) return;
        MessageBox.Show(this,message,Title,MessageBoxButton.OK,MessageBoxImage.Information);
        if (report == "") Close();
    }

    private static List<Entry> Inputs(string index, string[]? paths)
    {
        List<Entry> library=[];
        if (File.Exists(index))
        {
            try { Program.ReadIndex(index,library); }
            catch (Exception e) when (e is IOException or JsonException) { if(paths == null) throw; }
        }
        var byPath = library.Where(x=>!string.IsNullOrWhiteSpace(x.Path))
            .DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x=>x.Path,StringComparer.OrdinalIgnoreCase);
        if(paths == null) return byPath.Values.ToList();
        return paths.Where(Program.Local).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path=>byPath.GetValueOrDefault(path) ?? new Entry(path)).ToList();
    }

    private async Task Load(string[]? paths, bool refresh)
    {
        if (busy) return;
        comparison?.Cancel();
        busy = true;
        browser.Visibility = Visibility.Hidden;
        splash.Visibility = Visibility.Visible;
        gate.Set(); pause.Content=UiLanguage.T("暂停"); pause.Visibility=back.Visibility=Visibility.Visible;
        status.Text=UiLanguage.T("正在读取本机文件"); progress.IsIndeterminate=true;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        operation=job;
        try
        {
            var files = await Task.Run(()=>Inputs(Path.Combine(folder,"library-cache.json"), paths));
            job.Token.ThrowIfCancellationRequested();
            progress.IsIndeterminate = false; progress.Maximum=Math.Max(1,files.Count); progress.Value=0;
            var result = await Task.Run(()=>{
                var list = new List<Track>();
                int hits = 0;
                Directory.CreateDirectory(cache);
                foreach (var file in files)
                {
                    gate.Wait(job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    list.Add(Program.Inspect(file,0,cache,refresh,ref hits,job.Token));
                    var now = list.Count;
                    if (now == 1 || now%2 == 0 || now == files.Count)
                        Dispatcher.InvokeAsync(()=> {
                            if(operation != job || !gate.IsSet) return;
                            progress.Value=now;
                            status.Text=UiLanguage.T("正在分析") + $"   {now} / {files.Count}";
                        });
                }
                return (list,html:template.Replace("__REPORT_JSON__", Program.Serialize(list)));
            },job.Token);
            job.Token.ThrowIfCancellationRequested();
            entries=files; measured=result.list; report=result.html; aligned=null;
            browser.CoreWebView2.Navigate(Page);
        }
        catch(OperationCanceledException) { Restore(); }
        catch(Exception e) { Restore(); Failure(UiLanguage.T("无法读取资料库或保存分析缓存。")+e.GetType().Name); }
        finally { busy=false; operation=null; }
    }

    private void Restore()
    {
        if(closing.IsCancellationRequested) return;
        if (report != "") Post(new { appearance });
        browser.Visibility=Visibility.Visible; splash.Visibility=Visibility.Collapsed;
    }

    // Only accept indices into this window's file list. An interrupted preview
    // cannot replace the current pair, even on a quick close and reopen.
    private async Task CompareAtOffset(JsonElement request, bool preview)
    {
        int a=request.GetProperty("a").GetInt32(), b=request.GetProperty("b").GetInt32();
        int id=request.GetProperty("id").GetInt32();
        double ms=preview ? 0 : request.GetProperty("ms").GetDouble();
        if (a==b || !Available(a) || !Available(b))
        {
            Post(new { id, failed=true });
            return;
        }
        string first=entries[a].Path, second=entries[b].Path;
        comparison?.Cancel();
        using var job=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        comparison=job;
        try
        {
            if (preview)
            {
                var intro=await Task.Run(()=>new[] {
                    AlignedSpectra.Intro(first,job.Token),AlignedSpectra.Intro(second,job.Token)
                },job.Token);
                if(!job.IsCancellationRequested) Post(new { id, intro });
            }
            else
            {
                var result=await Task.Run(()=>AlignedSpectra.Measure(a,first,b,second,ms,job.Token),job.Token);
                if(job.IsCancellationRequested) return;
                aligned=result;
                browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, result },Program.Json));
            }
        }
        catch(Exception ex)
        {
            if(!job.IsCancellationRequested) Post(new { id, failed=true, overlap=ex is ArgumentOutOfRangeException });
        }
        finally { if(comparison==job) comparison=null; }
    }

    private string ExportReport(int a,int b,double offsetMs)
    {
        if (aligned==null) return report;
        var pair=aligned;
        if (pair.A==b && pair.B==a)
            pair=pair with { A=a, B=b, OffsetMs=-pair.OffsetMs, First=pair.Second, Second=pair.First };
        if (pair.A!=a || pair.B!=b || pair.OffsetMs!=offsetMs) return report;
        return template.Replace("__REPORT_JSON__",Program.Serialize(measured,alignment:pair));
    }

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (busy || e.Source != Page || closing.IsCancellationRequested) return;
        try
        {
            using var payload = JsonDocument.Parse(e.WebMessageAsJson);
            var m = payload.RootElement;
            switch(m.GetProperty("action").GetString())
            {
                case "theme": ToggleTheme(); break;
                case "intro": await CompareAtOffset(m,true); break;
                case "offset": await CompareAtOffset(m,false); break;
                case "cancelOffset": comparison?.Cancel(); break;
                case "library": await Load(null,false); break;
                case "refresh": await Load(entries.Select(x=>x.Path).ToArray(),true); break;
                case "choose":
                    var open = new OpenFileDialog { Multiselect=true, Title=UiLanguage.T("选择需要分析的音频文件"),
                        Filter=UiLanguage.T("本地音频")+"|*.flac;*.wav;*.dsf;*.dff;*.m4a;*.alac;*.mp3" };
                    if(open.ShowDialog(this)==true) await Load(open.FileNames,false);
                    break;
                case "save":
                    var save = new SaveFileDialog { Title=UiLanguage.T("另存离线报告（包含曲目信息）"), FileName="Phonograph-音源分析.html", DefaultExt=".html", Filter=UiLanguage.T("离线报告")+"|*.html" };
                    if(save.ShowDialog(this)==true && Path.GetExtension(save.FileName).Equals(".html",StringComparison.OrdinalIgnoreCase))
                    {
                        string html=m.TryGetProperty("pair",out var p) && p.ValueKind==JsonValueKind.Object
                            ? ExportReport(p.GetProperty("a").GetInt32(),p.GetProperty("b").GetInt32(),p.GetProperty("offsetMs").GetDouble())
                            : report;
                        Program.AtomicWrite(save.FileName,html);
                    }
                    break;
                case "align":
                    int a=m.GetProperty("a").GetInt32(), b=m.GetProperty("b").GetInt32();
                    if(a==b || !Available(a) || !Available(b)) return;
                    busy=true;
                    try
                    {
                        var info = await Task.Run(()=>VersionComparison.Compare(entries[a].Path,entries[b].Path));
                        if(!closing.IsCancellationRequested) Post(info);
                    }
                    catch(Exception) { if(!closing.IsCancellationRequested) Post(new { 结论=UiLanguage.T("无法完成对齐，请确认两个文件都可正常读取。") }); }
                    finally { busy=false; }
                    break;
            }
        }
        catch(Exception ex) { Failure(UiLanguage.T("未能完成此操作。")+ex.GetType().Name); }
    }
    private void Post(object info) => browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(info));
    private bool Available(int i) => i>=0 && i<entries.Count && measured[i].Spectrum.Length>0 &&
        Program.Local(entries[i].Path) && Program.Supported(entries[i].Path);
}
