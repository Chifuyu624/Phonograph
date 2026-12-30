// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using Phonograph.Audio;
using Phonograph.Library;

namespace Phonograph.App
{
    /// <summary>
    /// 应用级单例：持有播放引擎与曲库，供界面桥接层调用。
    /// 放在这里而不是塞进窗口，是为了将来加托盘图标、全局快捷键、命令行播放时能复用。
    /// </summary>
    public sealed class AppServices : IDisposable
    {
        private static readonly Lazy<AppServices> _instance = new Lazy<AppServices>(() => new AppServices());
        public static AppServices Instance => _instance.Value;

        private bool _disposed;

        /// <summary>UI 线程的调度器：自动续播来自音频线程，必须调度回 UI 线程再换歌。</summary>
        private SynchronizationContext _uiSync;

        public AudioEngine Engine { get; }
        public LibraryScanner Library { get; }

        /// <summary>
        /// 播放队列：决定"当前在放哪个列表、下一首是谁、放完怎么办"。
        /// 列表循环 / 单曲循环 / 顺序播放 / 随机 都由它实现（见 PlayQueue 注释）。
        ///
        /// 这层是**本轮新增**的：在此之前"下一首"是直接在 Library.Tracks 上做 index±1，
        /// 没有"当前列表"的概念，也**没有自动续播**（一首放完就彻底停住）。
        /// </summary>
        public PlayQueue Queue { get; } = new PlayQueue();

        /// <summary>播放列表当前所在的索引（-1 表示未开始）。等价于 Queue.Index。</summary>
        public int CurrentIndex
        {
            get { return Queue.Index; }
        }

        /// <summary>
        /// 把队列的"当前曲目"对齐到指定路径（界面点某首时调用）。
        /// 取代原先直接写 `CurrentIndex = n` —— 那样队列不知道当前在哪首，
        /// 续播与循环都会算错。
        /// </summary>
        public void SetCurrentPath(string path)
        {
            Queue.SetCurrentPath(path);
        }

        /// <summary>用户配置目录，例如 %LOCALAPPDATA%\Phonograph。</summary>
        public string DataDir { get; }

        public string ConfigPath => Path.Combine(DataDir, "config.json");
        public string CoverCacheDir => Path.Combine(DataDir, "covers");
        public string PlaylistCovers => Path.Combine(DataDir, "playlist-covers");

        private AppServices()
        {
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Phonograph");
            // Isolated fixture for the WebView integration checks. Never overwrite the user's settings.
            if (Array.Exists(Environment.GetCommandLineArgs(), a => a == "--test-profile"))
            {
                var source = DataDir;
                DataDir = Path.Combine(AppContext.BaseDirectory, "test-profile");
                Directory.CreateDirectory(DataDir);
                if (!Array.Exists(Environment.GetCommandLineArgs(), a => a == "--empty-profile"))
                foreach (string name in new[] { "library-cache.json", "config.json" })
                    if (!File.Exists(Path.Combine(DataDir, name)) && File.Exists(Path.Combine(source, name)))
                        File.Copy(Path.Combine(source, name), Path.Combine(DataDir, name));
            }
            try { Directory.CreateDirectory(DataDir); } catch { }
            try { Directory.CreateDirectory(CoverCacheDir); } catch { }
            try { Directory.CreateDirectory(PlaylistCovers); } catch { }

            Engine = new AudioEngine();
            // ASIO 是 COM 组件，必须在 STA 线程实例化。引擎内部会通过
            // SynchronizationContext 把自己调度到 UI 线程来满足这个要求 ——
            // 所以这里必须把 UI 线程的调度器交给它。若 _sync 为 null，
            // 调度不会发生，ASIO 会一直报 "Check if STAThread is set"。
            Engine.AttachSynchronizationContext(
                System.Threading.SynchronizationContext.Current
                ?? new System.Windows.Threading.DispatcherSynchronizationContext(
                       System.Windows.Application.Current != null
                           ? System.Windows.Application.Current.Dispatcher
                           : System.Windows.Threading.Dispatcher.CurrentDispatcher));

            // 自动续播要用它把"换歌"调度回 UI 线程（事件来自音频线程）
            _uiSync = System.Threading.SynchronizationContext.Current
                ?? new System.Windows.Threading.DispatcherSynchronizationContext(
                       System.Windows.Application.Current != null
                           ? System.Windows.Application.Current.Dispatcher
                           : System.Windows.Threading.Dispatcher.CurrentDispatcher);

            Engine.StartupDiagnostics += StartupLog.Write;
            Engine.PeekNext = Queue.PeekAfterEnd;
            Engine.CommitNext = Queue.TryAdvancePrepared;
            Library = new LibraryScanner { CoverCacheDir = CoverCacheDir };

            // ---- 自动续播：这是播放模式真正生效的地方 ----
            //
            // 引擎在一首**自然播完**时抛 PlaybackEnded（主动 Stop/Pause 不抛），
            // 这里问队列"下一首是谁"：
            //   · 单曲循环 → 队尾返回同一首 → 重新 Load（重播）
            //   · 列表循环 → 下一首，到底回头
            //   · 顺序播放 → 到底返回 null → 停住
            // 随机模式由队列内部决定（洗牌次序）。
            //
            // 重要：事件来自**音频线程**，而 Load() 会触碰输出设备。
            // 所以这里用 SynchronizationContext 调度回 UI 线程再执行，
            // 避免在音频回调上下文里做重活。
            Engine.PlaybackEnded += (s, e) =>
            {
                int version = Engine.LoadGeneration;
                _uiSync.Post(_ =>
                {
                    if (_disposed || version != Engine.LoadGeneration || Engine.Seeking ||
                        Engine.State != PlayerState.Playing) return;
                    var next = Queue.AdvanceAfterEnd();
                    if (next == null) Engine.Stop();
                    else Engine.Load(next.Path);
                }, null);
            };

            var cfg = LoadConfig();
            // Command-line files can start before WebView initialization.
            Engine.Volume = cfg.Volume;
            Engine.ExclusivePreferred = cfg.ExclusivePreferred;
            Engine.BitPerfectMode = cfg.BitPerfectMode;
            if (!string.IsNullOrEmpty(cfg.DeviceId)) Engine.DeviceId = cfg.DeviceId;
            if (!string.IsNullOrEmpty(cfg.AsioDriver))
            {
                Engine.AsioDriver = cfg.AsioDriver;
                if (cfg.Backend == "Asio") Engine.Backend = OutputBackend.Asio;
            }
            Engine.RestoreDopPreference(cfg.DopDevice, cfg.DopLimit);
            Engine.RestoreNativePreference(cfg.NativeDevice, cfg.NativeLimit);
            foreach (string root in cfg.LibraryRoots)
            {
                Library.AddRoot(root);
            }

            // ---- 启动时载入曲库缓存，避免"每次进软件都重新扫描" ----
            //
            // 原先没有缓存，启动时曲库必然是空的，界面为了显示列表只能无条件全量重扫。
            // 现在先读缓存：命中就直接有内容，用户点「扫描曲库」才真正重扫。
            try
            {
                var cached = TrackCache.Load(DataDir, StartupLog.Write);
                if (cached.Count > 0) Library.AdoptTracks(cached);
            }
            catch (Exception ex) { try { StartupLog.Write("载入曲库缓存异常: " + ex.Message); } catch { } }

            // Only index folders the listener has chosen, including on first launch.
        }

        // ---------------- 配置 ----------------

        public sealed class AppConfig
        {
            public string LyricsFolder { get; set; }
            public bool RememberPlayback { get; set; } = true;
            public bool SystemMedia { get; set; } = true;
            public System.Collections.Generic.List<string> LibraryRoots { get; set; }
                = new System.Collections.Generic.List<string>();
            public string DeviceId { get; set; }
            public bool BitPerfectMode { get; set; } = true;
            public bool ExclusivePreferred { get; set; } = true;

            /// <summary>输出后端（"Wasapi" 或 "Asio"）。</summary>
            public string Backend { get; set; } = "Wasapi";

            /// <summary>ASIO 驱动名（Backend 为 Asio 时使用）。</summary>
            public string AsioDriver { get; set; }
            public int DopLimit { get; set; }
            public string DopDevice { get; set; }
            public int NativeLimit { get; set; }
            public string NativeDevice { get; set; }
            public float Volume { get; set; } = 1.0f;
            public string Theme { get; set; } = "light";
            /// <summary>界面自定义覆盖文件（用户改的样式），放在配置目录下。</summary>
            public string CustomCss { get; set; } = "custom.css";

            /// <summary>自定义背景图（本地图片绝对路径）。空 = 不使用。</summary>
            public string BackgroundImage { get; set; }

            /// <summary>背景图不透明度 0~1。</summary>
            public float BackgroundOpacity { get; set; } = 0.75f;
        }

        public AppConfig LoadConfig()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath, System.Text.Encoding.UTF8);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (cfg != null)
                    {
                        if (cfg.LibraryRoots == null) cfg.LibraryRoots = new System.Collections.Generic.List<string>();
                        return cfg;
                    }
                }
            }
            catch { }
            return new AppConfig { ExclusivePreferred = false, Volume = 0.25f };
        }

        public void SaveConfig(AppConfig cfg)
        {
            try
            {
                string json = JsonSerializer.Serialize(cfg,
                    new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigPath, json, new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>用户自定义界面文件路径（不存在时界面会自动忽略）。</summary>
        public string CustomCssPath => Path.Combine(DataDir, "custom.css");

        /// <summary>用户插件目录。</summary>
        public string PluginDir
        {
            get
            {
                string d = Path.Combine(DataDir, "plugins");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        /// <summary>
        /// 正常退出时释放音频引擎 —— 尤其是**释放 ASIO 驱动**。
        ///
        /// 为什么必须显式做这一步：
        ///   ASIO 驱动是**独占**的，本项目的设计又让 ASIO 实例**常驻**
        ///   （为规避 NAudio 2.x 的 dispose 竞态）。所以只要进程还活着，
        ///   它就占着驱动。正常关窗时如果不主动释放，就只能等进程结束由系统回收；
        ///   而一旦进程是**被强杀**的（任务管理器结束任务、构建脚本覆盖 exe），
        ///   驱动侧就可能留下没人收的会话 —— 之后**任何** ASIO 客户端
        ///   （包括本程序自己、foobar2000、诊断工具）打开它都会报
        ///   `No device is connected to the PC`，而且不重启电脑/不断电重插不会好。
        ///
        ///   这一步能显著降低"用户关掉播放器后 ASIO 打不开"的概率。
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { StartupLog.Write("正在退出，释放音频输出（含 ASIO 驱动）"); } catch { }
            try { Engine?.Dispose(); } catch (Exception ex) { try { StartupLog.Write("释放引擎失败: " + ex.Message); } catch { } }
        }
    }
}
