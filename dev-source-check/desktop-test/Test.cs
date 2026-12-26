// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Phonograph.SourceCheck.Desktop;

// This harness is built separately. Uses only the generated non-musical vectors.
internal static class Harness
{
    internal static string Output = "", Samples = "";
    [STAThread]
    public static int Main(string[] args)
    {
        Output = Path.GetFullPath(args[0]);
        Samples = Path.GetFullPath(args[1]);
        UiLanguage.Use(args.Length>2?args[2]:"zh-CN");
        Directory.CreateDirectory(Output);
        var app = new Application();
        var window = new AnalysisWindow(Directory.GetFiles(Samples).Where(Program.Supported).ToArray());
        window.Isolate(Output);
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(38) };
        timeout.Tick += (_,_)=>{File.AppendAllText(Path.Combine(Output,"test.log"),"TIMEOUT");app.Shutdown(2);};
        timeout.Start();
        return app.Run(window);
    }
}
internal sealed partial class AnalysisWindow
{
    private int turn;
    internal void Isolate(string dir)
    {
        folder = dir;
        Width = 1210; Height = 828;
        Left = Top = -3000;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        File.WriteAllText(Path.Combine(folder,"test.log"),"");
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new LinearGradientBrush(Colors.RoyalBlue, Colors.Coral, 25),null,new Rect(0,0,256,160));
        var picture = new RenderTargetBitmap(256,160,96,96,PixelFormats.Pbgra32);
        picture.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using (var stream = File.Create(TestWall)) encoder.Save(stream);
        WritePreference("midnight",TestWall,.9);
    }
    private string TestWall => Path.Combine(folder,"private-wall.png");
    private void WritePreference(string theme,string? path,double opacity) =>
        File.WriteAllText(Path.Combine(folder,"config.json"),JsonSerializer.Serialize(
            new { Theme=theme,BackgroundImage=path,BackgroundOpacity=opacity,OtherSetting="never-share-me" }));

    private void CheckCaption(int rgb)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) || SystemParameters.HighContrast)return;
        // DWMWA_CAPTION_COLOR is set-only on some builds. Check the value accepted by DWM.
        if(appliedCaption is not Color c || ((c.R<<16)|(c.G<<8)|c.B)!=rgb)
            throw new Exception($"DWM caption {appliedCaption} expected {rgb:X6}");
        Log($"PASS DWM accepted #{rgb:X6}");
    }
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    private void CaptureTitle(string name)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var dc = GetWindowDC(hwnd);
        var target = CreateCompatibleDC(dc);
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = CreateCompatibleBitmap(dc,(int)(ActualWidth*dpi.DpiScaleX),(int)(96*dpi.DpiScaleY));
        var old = SelectObject(target,bitmap);
        try
        {
            if(!PrintWindow(hwnd,target,2))return;
            var source=Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var file=File.Create(Path.Combine(folder,name+"-title.png"));
            encoder.Save(file);
        }
        finally
        {
            SelectObject(target,old);DeleteObject(bitmap);DeleteDC(target);ReleaseDC(hwnd,dc);
        }
    }
    private async Task WaitFor(string expr)
    {
        for(int i=0;i<36;i++){
            if(await browser.ExecuteScriptAsync(expr)=="true"){Log("PASS "+expr);return;}
            await Task.Delay(100);
        }
        await Check(expr);
    }
    void Log(string line) => File.AppendAllText(Path.Combine(folder,"test.log"),line+Environment.NewLine);
    private async Task Check(string expr)
    {
        var result = await browser.ExecuteScriptAsync(expr);
        if (result!="true")throw new Exception(expr+" -> "+result);
        Log("PASS "+expr);
    }
    private async Task Shot(string name)
    {
        await Task.Delay(350);
        if(UiLanguage.Code=="zh-CN")CaptureTitle(name);
        using var file=File.Create(Path.Combine(folder,name+".png"));
        await browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
    }
    async partial void LoadedReport()
    {
        try
        {
            Log("loaded "+turn);
            await Task.Delay(280);
            if(turn++==0)
            {
                await Check("tracks.length===20 && !!host && document.querySelectorAll('.row').length===20 && $('spectrum').width>0");
                await Check("document.documentElement.lang==='"+UiLanguage.Code+"' && document.querySelector('h1').textContent===tr('音源分析') && tracks.every(x=>x.language===phonographLocale.code || x.status==='error')");
                await Check("selected.t.format==='DSD128' && selected.t.status==='review'");
                CheckCaption(0x12151d);
                await Check("document.documentElement.style.getPropertyValue('--accent')==='#4c8dff' && document.body.classList.contains('has-wallpaper')");
                await WaitFor("performance.getEntriesByType('resource').some(x=>x.name.includes('/background/')&&x.decodedBodySize>0)");
                if(report.Contains("private-wall") || report.Contains("never-share-me") || imageUrl==null || report.Contains(imageUrl))
                    throw new Exception("Preferences leaked into saved report or missing image");
                Log("PASS private appearance is absent from the standalone report");
                await Shot("overview");
                await Check("$('search').value='up441to96.wav'; apply(); filtered.length===1 && selected.t.cutoff>20000");
                await Check("$('edge').click(); hi===25000 && lo===20000");
                await Check("$('theme').click(); $('basis').open=true; $('compare').value=all.find(x=>x.t.file==='wide96.wav').i; $('compare').onchange(); !$('align').hidden");
                await WaitFor("$('theme').title===tr('恢复跟随播放器') && !document.documentElement.classList.contains('dark')");
                CheckCaption(0xf6f6f8);
                await Shot("compared");
                await Check("$('theme').click();true");
                await WaitFor("$('theme').title===tr('临时切换深浅色') && document.documentElement.classList.contains('dark')");
                CheckCaption(0x12151d);
                WritePreference("amber",TestWall,.35);
                await WaitFor("document.body.style.getPropertyValue('--wall-strength')==='0.35' && document.documentElement.style.getPropertyValue('--curve')==='#e0a13c'");
                CheckCaption(0x1c1610);
                await Check("hi===25000 && lo===20000 && filtered.length===1 && alternate.t.file==='wide96.wav' && $('basis').open");
                await Shot("amber");
                File.WriteAllText(Path.Combine(folder,"config.json"),"{");
                await Task.Delay(660);
                CheckCaption(0x1c1610);
                WritePreference("daylight",null,0);
                await WaitFor("!document.body.classList.contains('has-wallpaper') && !document.documentElement.classList.contains('dark')");
                CheckCaption(0xffffff);
                WritePreference("dark",Path.Combine(folder,"missing.png"),1);
                await WaitFor("document.documentElement.style.getPropertyValue('--accent')==='#ff5672' && !document.body.classList.contains('has-wallpaper')");
                CheckCaption(0x252528);
                await Check("$('search').value='----'; apply(); !$('noData').hidden && $('csv').disabled");
                await Check("reset(); $('kind').value=1; apply(); filtered.length===4");
                Width=735;Height=605;
                await Shot("compact");
                Width=1190; Height=800;
                await Load(new[]{"mp3toWave.wav","mp3to96.wav"}.Select(n=>Path.Combine(Harness.Samples,n)).ToArray(),false);
            }
            else if (turn==2)
            {
                await Check("tracks.length===2 && alternate && !$('align').hidden");
                await Check("document.documentElement.style.getPropertyValue('--accent')==='#ff5672'");
                await Check("$('align').click(); $('matchInfo').open");
                for (int i=0;i<60;i++){
                    await Task.Delay(125);
                    if (await browser.ExecuteScriptAsync("!!$('matchContent').querySelector('table')")=="true")break;
                }
                await Check("!!$('matchContent').querySelector('table')");
                await Shot("aligned");
                await Check("$('matchClose').click();$('refresh').click();true");
            }
            else
            {
                await Check("tracks.length===2 && !document.querySelector('.sheet').hidden");
                Log("ALL PASS");
                Application.Current.Shutdown(0);
            }
        }
        catch(Exception ex){Log(ex.ToString());Application.Current.Shutdown(1);}
    }
}
