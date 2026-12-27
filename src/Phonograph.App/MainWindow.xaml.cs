// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Phonograph.App
{
    public partial class MainWindow : Window
    {
        private UiBridge _bridge;
        private SmokeTest _smoke;
        private bool _smokeMode;
        private bool _shotMode;
        private bool _previewMode;
        private string _shotPath;
        private int _shotDelay = 800;
        private int _smokeExitCode;
        private readonly bool _useSession;

        public MainWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => ApplyWindowTheme(AppServices.Instance.LoadConfig().Theme);

            // 命令行参数：
            //   --smoke[=秒数]      运行自动化冒烟测试（会真实出声几秒），结束后自动退出
            //   --screenshot[=路径] 把界面渲染结果存成 PNG，然后退出（用于检查界面观感）
            //   一个已有的文件路径   启动后直接播放它
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Contains("--test-profile") && args.Contains("--compact"))
            {
                Width = 755;
                Height = 540;
            }
            _smokeMode = args.Any(a => a.StartsWith("--smoke", StringComparison.OrdinalIgnoreCase));
            _shotMode = args.Any(a => a.StartsWith("--screenshot", StringComparison.OrdinalIgnoreCase))
                        || args.Any(a => a.StartsWith("--preview", StringComparison.OrdinalIgnoreCase));
            _previewMode = args.Any(a => a.StartsWith("--preview", StringComparison.OrdinalIgnoreCase));
            string autoPlay = args.FirstOrDefault(a =>
                !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a));
            // An explicit file or a diagnostic run must not replace the user's last queue.
            _useSession = autoPlay == null && !_smokeMode && (!_shotMode || args.Contains("--test-profile"));

            if (_shotMode)
            {
                _shotPath = Path.Combine(AppContext.BaseDirectory, "ui-screenshot.png");

                // 从 --screenshot=<路径> 或 --preview=<路径> 取输出文件名。
                // 注意：--preview 也会进入这个分支，所以两个前缀都要看 ——
                // 早先只看了 --screenshot=，导致 --preview=x.png 的路径被忽略、
                // 输出到了默认位置。
                foreach (string prefix in new[] { "--screenshot=", "--preview=" })
                {
                    var a = args.FirstOrDefault(x =>
                        x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                    if (a == null) continue;
                    string v = a.Substring(prefix.Length).Trim('"');
                    if (!string.IsNullOrEmpty(v)) { _shotPath = v; break; }
                }

                var delayArg = args.FirstOrDefault(a =>
                    a.StartsWith("--shot-delay=", StringComparison.OrdinalIgnoreCase));
                if (delayArg != null && int.TryParse(delayArg.Substring("--shot-delay=".Length), out int d))
                {
                    // Allow isolated playback endurance checks to outlast the ordinary screenshot timeout.
                    _shotDelay = Math.Clamp(d, 0, args.Contains("--test-profile") ? 300000 : 10000);
                }
            }

            Loaded += OnLoaded;
            if (autoPlay != null)
            {
                Loaded += (s, e) => TryAutoPlay(autoPlay);
            }
        }

        private void RevealInterface()
        {
            if (StartupMark.Visibility != Visibility.Visible || !IsLoaded) return;
            Web.Visibility = Visibility.Visible;
            StartupMark.Visibility = Visibility.Collapsed;
            StartupLog.Write("主界面已显示");
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                StartupLog.Write("窗口已加载，开始初始化 WebView2"
                    + (_smokeMode ? "（冒烟测试模式）" : ""));

                // 用户数据目录放在配置目录下，避免污染程序目录
                string userDataDir = Path.Combine(AppServices.Instance.DataDir, "webview2");
                Directory.CreateDirectory(userDataDir);

                var env = await CreateBrowserWhenReady(userDataDir);
                if (env == null || !IsLoaded) return;
                await Web.EnsureCoreWebView2Async(env);

                var core = Web.CoreWebView2;
                core.NavigationStarting += (_, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
                        uri.Scheme != "https" || uri.Host != "phonograph.local") e.Cancel = true;
                };
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = true;   // 二次开发需要开发者工具

                // 把 wwwroot 映射成虚拟主机，这样页面是 http(s):// 源，
                // fetch / 模块加载 / localStorage 的行为才正常（file:// 下会被限制）
                string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
                if (!Directory.Exists(wwwroot))
                {
                    StartupLog.Write("找不到界面目录: " + wwwroot);
                    MessageBox.Show("找不到界面目录：\n" + wwwroot, "Phonograph",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                core.SetVirtualHostNameToFolderMapping(
                    "phonograph.local", wwwroot, CoreWebView2HostResourceAccessKind.Allow);
                core.SetVirtualHostNameToFolderMapping("covers.phonograph.local",
                    AppServices.Instance.PlaylistCovers, CoreWebView2HostResourceAccessKind.DenyCors);

                // 封面文件在配置目录（%LOCALAPPDATA%\Phonograph\covers），不在 wwwroot 里，
                // 所以单独拦一个虚拟主机，按需从磁盘读入。URI 形如：
                //   https://phonograph.file/E%3A%2F%E9%9F%B3%E4%B9%90%2F...jpg
                core.AddWebResourceRequestedFilter(
                    "https://phonograph.file/*", CoreWebView2WebResourceContext.Image);
                core.WebResourceRequested += OnWebResourceRequested;

                // 插件目录映射成虚拟主机，界面就能用 <script src> 直接加载用户脚本
                core.SetVirtualHostNameToFolderMapping(
                    "phonograph.plugin", AppServices.Instance.PluginDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                _bridge = new UiBridge(Web, AppServices.Instance) { UseSession = _useSession };
                await _bridge.InstallLanguageAsync();
                await _bridge.InstallModelSenderAsync();
                _bridge.ThemeChanged += ApplyWindowTheme;
                _bridge.ViewReady += RevealInterface;
                _bridge.MiniRequested += HandleMini;
                _bridge.Attach();

                core.NavigationCompleted += async (s, evArgs) =>
                {
                    StartupLog.Write("界面导航完成，成功=" + evArgs.IsSuccess
                        + (evArgs.IsSuccess ? "" : "，错误=" + evArgs.WebErrorStatus));
                    _bridge?.OnUiReady();

                    // A missing or broken script must not leave the startup mark over the app.
                    if (!evArgs.IsSuccess) RevealInterface();
                    else if (StartupMark.IsVisible)
                    {
                        var fallback = System.Threading.Tasks.Task.Delay(5000);
                        _ = fallback.ContinueWith(_ => RevealInterface(),
                            System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
                    }

                    if (_smokeMode) await RunSmokeAsync();
                    else if (_shotMode) await RunScreenshotAsync();
                };

                core.Navigate("https://phonograph.local/index.html");
                StartupLog.Write("已请求导航到 index.html");
            }
            catch (Exception ex)
            {
                StartupLog.Write("WebView2 初始化失败: " + ex);
                MessageBox.Show(
                    "无法初始化界面组件（WebView2）：\n\n" + ex.Message
                    + "\n\n请确认已安装 Microsoft Edge WebView2 运行时。",
                    "Phonograph", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async System.Threading.Tasks.Task<CoreWebView2Environment> CreateBrowserWhenReady(string userDataDir)
        {
            while (IsLoaded)
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                    WebPrerequisite.Visibility = Visibility.Collapsed;
                    return env;
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    if (WebPrerequisite.Visibility != Visibility.Visible) ShowWebPrerequisite();
                    // Only inspect the local installation. Never download on a timer.
                    do
                    {
                        await System.Threading.Tasks.Task.Delay(3000);
                        if (!IsLoaded) return null;
                        try
                        {
                            if (!string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) break;
                        }
                        catch (WebView2RuntimeNotFoundException) { }
                    } while (IsLoaded);
                }
            }
            return null;
        }

        private void ShowWebPrerequisite()
        {
            UiLanguage.Use(UiLanguage.Preference(AppServices.Instance.DataDir));
            WebTitle.Text = UiLanguage.T("需要 Microsoft Edge WebView2");
            WebHint.Text = UiLanguage.T("请运行下载的安装程序。安装完成后，播放器会自动继续启动。");
            GetWeb.Content = UiLanguage.T("从微软下载 WebView2");
            WebDownloadLink.Text = RuntimeDownloads.WebView;
            WebPrerequisite.Visibility = Visibility.Visible;
            GetWeb.Focus();
        }

        private void DownloadWeb(object sender, RoutedEventArgs e) => RuntimeDownloads.OpenWebView();

        private async System.Threading.Tasks.Task RunScreenshotAsync()
        {
            try
            {
                StartupLog.Write("截图模式启动，输出=" + _shotPath);

                // 曲库可能有内容也可能没有：先扫描一次，让界面真的能显示列表
                try
                {
                    if (AppServices.Instance.Library.Roots.Count > 0
                        && AppServices.Instance.Library.Tracks.Count == 0)
                    {
                        await System.Threading.Tasks.Task.Run(
                            () => AppServices.Instance.Library.Scan());
                        StartupLog.Write("截图前扫描完成，共 "
                            + AppServices.Instance.Library.Tracks.Count + " 首");
                    }
                }
                catch (Exception ex) { StartupLog.Write("截图前扫描失败: " + ex.Message); }

                string saved = await UiScreenshot.CaptureAsync(
                    _bridge, _shotPath, _shotDelay, StartupLog.Write,
                    _previewMode ? AppServices.Instance : null);

                StartupLog.Write(saved != null ? "截图完成" : "截图未成功");
            }
            catch (Exception ex)
            {
                StartupLog.Write("截图流程异常: " + ex);
            }
            finally
            {
                Application.Current.Shutdown(0);
            }
        }

        private async System.Threading.Tasks.Task RunSmokeAsync()
        {
            try
            {
                _smoke = new SmokeTest(AppServices.Instance, _bridge);
                _smoke.Hook();

                // 允许 --smoke=6 指定播放秒数
                var arg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--smoke=", StringComparison.OrdinalIgnoreCase));
                if (arg != null && double.TryParse(arg.Substring(8), out double sec))
                {
                    _smoke.PlaySeconds = Math.Max(1, Math.Min(30, sec));
                }

                _smokeExitCode = await _smoke.RunAsync();
            }
            catch (Exception ex)
            {
                StartupLog.Write("冒烟测试崩溃: " + ex);
                _smokeExitCode = 2;
            }
            finally
            {
                StartupLog.Write("冒烟测试结束，退出码=" + _smokeExitCode);
                Application.Current.Shutdown(_smokeExitCode);
            }
        }

        private void TryAutoPlay(string path)
        {
            try
            {
                StartupLog.Write("命令行指定播放: " + path);
                AppServices.Instance.Engine.Load(path);
            }
            catch (Exception ex)
            {
                StartupLog.Write("命令行播放失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 处理封面图片请求（https://phonograph.file/&lt;URL 编码的绝对路径&gt;）。
        /// 只允许读取图片扩展名，避免这个通道被用来读任意文件。
        /// </summary>
        private void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                var uri = new Uri(e.Request.Uri);
                string encoded = uri.AbsolutePath.TrimStart('/');
                string path = Uri.UnescapeDataString(encoded).Replace('/', '\\');

                // 去掉可能存在的盘符前导斜杠：/E:/音乐/... → E:\音乐\...
                if (path.Length > 2 && path[0] == '\\' && path[2] == ':') path = path.Substring(1);

                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext != ".jpg" && ext != ".jpeg" && ext != ".png" && ext != ".webp")
                {
                    e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                        null, 403, "Forbidden", "Content-Type: text/plain");
                    return;
                }

                if (!File.Exists(path))
                {
                    e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                        null, 404, "Not Found", "Content-Type: text/plain");
                    return;
                }

                // 用 MemoryStream 而不是文件流 + AsRandomAccessStream()：
                // 后者需要额外的 WinRT 互操作引用，而封面都在几百 KB 量级，
                // 直接读进内存更简单也更少依赖。
                byte[] bytes = File.ReadAllBytes(path);
                var stream = new MemoryStream(bytes, writable: false);
                string mime = ext == ".png" ? "image/png"
                    : ext == ".webp" ? "image/webp" : "image/jpeg";
                e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                    stream, 200, "OK", "Content-Type: " + mime);
            }
            catch (Exception ex)
            {
                StartupLog.Write("封面请求失败: " + ex.Message);
                try
                {
                    e.Response = Web.CoreWebView2.Environment.CreateWebResourceResponse(
                        null, 500, "Error", "Content-Type: text/plain");
                }
                catch { }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            try { _bridge?.Dispose(); } catch { }
            // 关键：释放音频引擎，**特别是 ASIO 驱动**。
            // ASIO 是独占的，不主动释放就可能把它留在坏状态里，导致下次打不开。
            try { AppServices.Instance.Dispose(); } catch { }
            base.OnClosed(e);
        }
    }
}
