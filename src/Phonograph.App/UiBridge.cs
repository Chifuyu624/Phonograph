// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Phonograph.Audio;
using Phonograph.Library;

namespace Phonograph.App
{
    /// <summary>
    /// 界面 ↔ 引擎 的桥接层。
    ///
    /// 协议（**这就是二次开发的 API**，插件与自定义界面都通过它工作）：
    ///
    ///   网页 → 宿主：window.chrome.webview.postMessage(JSON.stringify({cmd, ...}))
    ///   宿主 → 网页：window.__phonograph.onMessage(JSON)  以及 'phonograph:message' 自定义事件
    ///
    /// 命令（cmd）：
    ///   init                 请求初始状态（界面加载完成后调用）
    ///   scan                 开始扫描曲库
    ///   library              取曲库列表（分页：offset/limit/filter）
    ///   play / pause / toggle / stop
    ///   playAt               {index} 播放列表中第 index 首
    ///   playPath             {path}  直接播放某个文件
    ///   seek                 {seconds} 或 {fraction}
    ///   volume               {value: 0..1}
    ///   setBitPerfect        {value: bool}
    ///   setExclusive         {value: bool}
    ///   listDevices          枚举输出设备及其独占能力
    ///   setDevice            {deviceId}
    ///   addRoot              {path} 添加曲库目录
    ///   removeRoot           {path}
    ///   theme                {name} 同步 Windows 标题栏配色
    ///   saveCustomCss        {css} 保存用户自定义样式到配置目录
    ///   loadCustomCss        读取用户自定义样式
    ///   openConfigFolder     在资源管理器中打开配置目录
    ///   openPluginFolder     打开插件目录
    ///   log                  {text} 界面写日志（便于排障）
    ///   setRepeat            {value: "All"|"One"|"None"} 播放模式
    ///                         All=列表循环（默认） One=单曲循环 None=顺序播放（播完即停）
    ///   setShuffle           {value: bool} 随机播放（洗牌一轮不重复）
    ///   queue                取当前播放队列，priority 是临时插播，rest 是后续播放顺序
    ///   playSelection        {name, paths, path?, playlistId?, moods?, random?}
    ///   playNext / removeNext {path} 插播或取消插播
    ///   appendQueue / replay  {path} 追加到队尾或立即重听
    ///   moveQueue            {offset, to, path} 拖到待播列表的目标位置
    ///   removeQueue          {offset, path} 移除一项，支持同一首歌重复出现
    ///   clearQueue           清空待播部分，不影响正在播放的歌曲
    ///   jumpQueue            {offset} 跳到后续队列中的某一首
    ///   configureOutput      {mode: "asio"|"exclusive"|"shared", id, bitPerfect}
    ///   saveCollection       {collection: {playlists, history, listHistory?}}
    ///   pickRoot             打开音乐目录选择窗口
    ///
    /// 事件（宿主主动推给网页）：
    ///   state        {state, position, duration, index, path, spec, bitPerfect, repeat, shuffle, queueName, queueCount}
    ///   trackLoaded  {path, title, artist, album, spec, duration, bitPerfect}
    ///   scanProgress {found, parsed, current, done}
    ///   scanDone     {count} 扫描结束（队列已同步为“全部曲目”）
    ///   queue        {name, index, items[]} 当前播放队列
    ///   devices      {list}
    ///   notice       {text}   —— 例如"独占失败已回退共享"，界面必须展示给用户
    ///   error        {text}
    ///
    /// 播放模式的行为约定（**易错点，实现时要照做**）：
    ///   · 单曲循环下**用户主动点下一首仍会换歌**；只有"自然播完"才重播当前曲。
    ///     否则按钮会像坏的。
    ///   · 顺序播放播到列表末尾会**停下**（不回头）。
    ///   · 自动续播由 AppServices 订阅 Engine.PlaybackEnded 驱动，
    ///     引擎只有在"自然播完"时才抛这个事件（主动 Stop/Pause 不抛）。
    /// </summary>
    public sealed partial class UiBridge : IDisposable
    {
        private readonly WebView2 _web;
        private readonly AppServices _svc;
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _positionTimer;
        private readonly ListeningAnalysis _analysis;
        private readonly ListeningStats _stats;
        private int _trackLoad;
        private CancellationTokenSource _scanCts;
        private bool _disposed;

        public UiBridge(WebView2 web, AppServices svc)
        {
            _web = web;
            _svc = svc;
            _dispatcher = web.Dispatcher;
            _stats = new ListeningStats(svc.DataDir, StartupLog.Write);
            _analysis = new ListeningAnalysis(svc.DataDir, AppContext.BaseDirectory,
                data => Post("analysis", data), StartupLog.Write);
            _models = new ModelService(svc.DataDir);

            _positionTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250),
            };
            _positionTimer.Tick += (s, e) => PushState();
        }

        public event Action<string> ThemeChanged;
        public event Action ViewReady;
        public event Action<string, bool> MiniRequested;

        public void Attach()
        {
            _web.CoreWebView2.WebMessageReceived += OnWebMessage;
            IsAttached = true;
            var engine = _svc.Engine;
            engine.TrackLoaded += (s, e) =>
            {
                Interlocked.Increment(ref _trackLoad);
                _resume = null;
            };
            engine.TrackLoaded += (s, e) => Post("trackLoaded", new JsonObject
            {
                ["playlistId"] = _svc.Queue.IsInterlude ? null : _playlistId,
                ["moods"] = _svc.Queue.IsInterlude || _svc.Queue.Current?.Path != e.Path
                    ? null : JsonSerializer.SerializeToNode(_queueMoods),
                ["path"] = e.Path,
                ["duration"] = e.Duration.TotalSeconds,
                ["spec"] = SpecJson(e.Spec),
                ["bitPerfect"] = BitPerfectJson(e.BitPerfect),
            });
            engine.StateChanged += (s, state) =>
            {
                bool playing = state == PlayerState.Playing;
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed) return;
                    if (playing) { if (!_positionTimer.IsEnabled) _positionTimer.Start(); }
                    else _positionTimer.Stop();
                    UpdateSystemMedia();
                }));
                PushState();
            };
            engine.Error += (s, msg) => Post("error", new JsonObject { ["text"] = msg });
            engine.Notice += (s, msg) => Post("notice", new JsonObject { ["text"] = msg });

            StartupLog.Write("桥接层已挂接");
        }

        public void OnUiReady()
        {
            if (_svc.Engine.State == PlayerState.Playing) _positionTimer.Start();
            else _positionTimer.Stop();
            UiNavigated = true;
            StartupLog.Write("界面已就绪，推送初始状态");
        }

        // ================================================================
        // 冒烟测试支持
        //
        // 这些成员让自动化测试能驱动**真实的桥接层**（而不是另写一套），
        // 从而验证"引擎 → 桥接 → 界面"这条链路真的通。
        // 正式运行时它们不产生任何行为差异。
        // ================================================================

        /// <summary>桥接层是否已挂接（WebView2 初始化成功的标志）。</summary>
        public bool IsAttached { get; private set; }

        /// <summary>界面是否已导航完成。</summary>
        public bool UiNavigated { get; private set; }

        /// <summary>每当有消息 POST 给界面时触发（供测试同步等待）。</summary>
        public event Action<string, JsonObject> SmokeMessage;

        public void SendInitToUi() => HandleInit();
        public void SendLoadCustomCssToUi() => HandleLoadCustomCss();
        public void SendListPluginsToUi() => HandleListPlugins();
        public void SendListDevicesToUi() => HandleListDevices();

        /// <summary>
        /// 走一遍真实的 playAt 命令通道（供截图预览用）。
        /// 用命令而不是直接调 Engine.Load，是为了顺带验证界面→宿主这条链路。
        /// </summary>
        /// <summary>走一遍真实的 setBackground 命令通道（供冒烟测试用）。</summary>
        public void SetBackgroundForTest(string path, float opacity) =>
            HandleSetBackground(new JsonObject
            {
                ["path"] = path ?? "",
                ["opacity"] = (double)opacity,
            });

        public void PlayAtForTest(int index) =>
            HandlePlayAt(new JsonObject { ["index"] = index });

        /// <summary>把当前曲库快照推给界面（模拟真实的 library 响应）。</summary>
        public void PushLibrarySnapshot() => HandleLibrary(new JsonObject { ["offset"] = 0, ["limit"] = 200 });

        // ================================================================
        // 接收
        // ================================================================

        private void OnWebMessage(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw;
            try { raw = e.TryGetWebMessageAsString(); }
            catch { raw = e.WebMessageAsJson; }
            if (string.IsNullOrEmpty(raw)) return;

            try
            {
                var msg = JsonNode.Parse(raw) as JsonObject;
                if (msg == null) return;
                string cmd = msg["cmd"]?.GetValue<string>();
                if (string.IsNullOrEmpty(cmd)) return;
                if (cmd == "language")
                {
                    if (e.Source == "https://phonograph.local/index.html") ChangeLanguage(msg["code"]?.GetValue<string>());
                    return;
                }
                if (cmd == "sourceCheck")
                {
                    if (e.Source == "https://phonograph.local/index.html") OpenSourceCheck(msg);
                    return;
                }
                Dispatch(cmd, msg);
            }
            catch (Exception ex)
            {
                StartupLog.Write("处理界面消息失败 " + ex.GetType().Name);
            }
        }

        private void Dispatch(string cmd, JsonObject msg)
        {
            switch (cmd)
            {
                case "init": HandleInit(); break;
                case "viewReady":
                    ViewReady?.Invoke();
                    if (_scanCts == null && _svc.Library.Roots.Count > 0 && _svc.Library.Tracks.Any(t => t.NeedsRefresh))
                        HandleScan(refresh: true);
                    break;
                case "listeningStats":
                    Post("listeningStats", _stats.Query(msg["path"]?.GetValue<string>(),
                        _svc.Library.Tracks.Select(t => t.Path)));
                    break;
                case "mini":
                    MiniRequested?.Invoke(msg["action"]?.GetValue<string>(), msg["pinned"]?.GetValue<bool>() ?? false);
                    break;
                case "scan": HandleScan(); break;
                case "library": HandleLibrary(msg); break;
                case "modelSettings": case "modelAsk": case "modelCancel": case "modelStatus":
                    HandleModelCommand(cmd, msg);
                    break;
                case "getAnalysisRuntime":
                    if (_analysis.NeedsVisualCpp) RuntimeDownloads.OpenVisualCpp();
                    break;
                case "analysis":
                    _analysis.Request(_svc.Library.Tracks.Select(t => t.Path),
                        msg["action"]?.GetValue<string>(), msg["auto"]?.GetValue<bool>() == true,
                        msg["path"]?.GetValue<string>());
                    break;
                case "lyrics": HandleLyrics(msg, false); break;
                case "online": OnlineMatch(msg); break;
                case "saveLyrics": HandleLyrics(msg, true); break;
                case "exportLyric": ExportLyric(msg); break;
                case "lyricsFolder": SetLyricsFolder(msg["clear"]?.GetValue<bool>() ?? false); break;
                case "rememberPlayback": SetRememberPlayback(msg["value"]?.GetValue<bool>() ?? true); break;
                case "systemMedia": SetSystemMedia(msg["value"]?.GetValue<bool>() ?? true); break;
                case "play": PlayOrResume(); break;
                case "pause": _svc.Engine.Pause(); break;
                case "toggle":
                    if (_svc.Engine.State == PlayerState.Playing) _svc.Engine.Pause(); else PlayOrResume();
                    break;
                case "stop": _resume = null; _svc.Engine.Stop(); PushState(); break;
                case "playAt": HandlePlayAt(msg); break;
                case "playPath": HandlePlayPath(msg); break;
                case "next": HandleStep(1); break;
                case "prev": HandleStep(-1); break;
                case "seek": HandleSeek(msg); break;
                case "volume":
                    _svc.Engine.Volume = (float)(msg["value"]?.GetValue<double>() ?? 1.0);
                    SaveVolumeAndFlags();
                    PushState();
                    break;
                case "setBitPerfect":
                    _svc.Engine.BitPerfectMode = msg["value"]?.GetValue<bool>() ?? true;
                    SaveVolumeAndFlags();
                    PushState();
                    break;
                case "setExclusive":
                    _svc.Engine.ExclusivePreferred = msg["value"]?.GetValue<bool>() ?? true;
                    SaveVolumeAndFlags();
                    PushState();
                    break;
                case "listDevices": HandleListDevices(); break;
                case "setDevice": HandleSetDevice(msg); break;
                case "configureOutput":
                    _svc.Engine.ConfigureOutput(msg["mode"].GetValue<string>(), msg["id"]?.GetValue<string>(),
                        msg["bitPerfect"].GetValue<bool>(), msg["dopLimit"]?.GetValue<int>() ?? 0);
                    SaveVolumeAndFlags();
                    PostAsioList();
                    PushState();
                    break;
                case "listAsio": PostAsioList(); break;
                case "theme":
                    ThemeChanged?.Invoke(msg["name"]?.GetValue<string>());
                    break;
                case "setBackground": HandleSetBackground(msg); break;
                case "setAsio": HandleSetAsio(msg); break;
                // ---- 播放模式（列表循环 / 单曲循环 / 顺序 / 随机）----
                case "setRepeat": HandleSetRepeat(msg); break;
                case "setShuffle": HandleSetShuffle(msg); break;
                case "queue": HandleQueue(); break;
                case "playSelection": PlaySelection(msg); break;
                case "playNext":
                case "appendQueue":
                case "replay":
                    QueueTrack(cmd, msg);
                    break;
                case "removeNext":
                    _svc.Queue.RemoveNext(msg["path"]?.GetValue<string>());
                    HandleQueue();
                    break;
                case "clearQueue":
                    _customQueue = true;
                    _playlistId = null;
                    _queueMoods = Array.Empty<string>();
                    _svc.Queue.ClearUpcoming();
                    HandleQueue();
                    break;
                case "moveQueue":
                case "removeQueue":
                case "jumpQueue":
                    EditUpcoming(cmd, msg);
                    break;
                case "saveCollection": SaveCollection(msg); break;
                case "saveTagMerges": SaveTagMerges(msg); break;
                case "saveTrackArtists": SaveTrackArtists(msg); break;
                case "saveCover": SaveCover(msg); break;
                case "pickRoot":
                    var dialog = new Microsoft.Win32.OpenFolderDialog { Title = UiLanguage.T("选择音乐文件夹") };
                    if (dialog.ShowDialog() == true) HandleAddRoot(new JsonObject { ["path"] = dialog.FolderName });
                    break;
                case "addRoot": HandleAddRoot(msg); break;
                case "removeRoot": HandleRemoveRoot(msg); break;
                case "loadCustomCss": HandleLoadCustomCss(); break;
                case "saveCustomCss": HandleSaveCustomCss(msg); break;
                case "openConfigFolder": OpenFolder(_svc.DataDir); break;
                case "openPluginFolder": OpenFolder(_svc.PluginDir); break;
                case "listPlugins": HandleListPlugins(); break;
                case "log":
                    StartupLog.Write("[界面] " + (msg["text"]?.GetValue<string>() ?? ""));
                    break;
                default:
                    StartupLog.Write("未知命令: " + cmd);
                    break;
            }
        }

        // ================================================================
        // 处理
        // ================================================================

        private void HandleInit()
        {
            var cfg = _svc.LoadConfig();
            var collection = ReadCollection();
            _trackArtwork = collection["trackArtwork"] as JsonObject;
            _onlineOptions = collection["online"] as JsonObject;
            if (!_initialized)
            {
                _initialized = true;
                LoadTagMerges();
                LoadTrackArtists();
                _systemMedia = cfg.SystemMedia;
                UpdateSystemMedia();
                if (UseSession && cfg.RememberPlayback) RestorePlayback();
                // A WebView language reload must not reconfigure the active device.
                _svc.Engine.ExclusivePreferred = cfg.ExclusivePreferred;
                _svc.Engine.BitPerfectMode = cfg.BitPerfectMode;
                _svc.Engine.Volume = cfg.Volume;
                if (!string.IsNullOrEmpty(cfg.DeviceId)) _svc.Engine.DeviceId = cfg.DeviceId;
                // Remember the ASIO choice even when launching in WASAPI mode.
                // A later volume change saves both devices.
                if (!string.IsNullOrEmpty(cfg.AsioDriver))
                {
                    _svc.Engine.AsioDriver = cfg.AsioDriver;
                    if (cfg.Backend == "Asio") _svc.Engine.Backend = OutputBackend.Asio;
                }
                _svc.Engine.RestoreDopPreference(cfg.DopDevice, cfg.DopLimit);
            }

            Post("init", new JsonObject
            {
                ["appVersion"] = typeof(UiBridge).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0],
                ["lyricsFolder"] = cfg.LyricsFolder,
                ["collection"] = collection,
                ["tagMerges"] = TagMergeJson(),
                ["rememberPlayback"] = cfg.RememberPlayback,
                ["systemMedia"] = cfg.SystemMedia,
                ["roots"] = new JsonArray(_svc.Library.Roots
                    .Select(r => (JsonNode)JsonValue.Create(r)).ToArray()),
                ["trackCount"] = _svc.Library.Tracks.Count,
                ["sourceCheck"] = File.Exists(SourceCheckExe),
                ["scanning"] = _scanCts != null,
                // 曲库是否来自磁盘缓存。界面据此决定**要不要自动扫描**：
                // 有缓存就直接显示，没缓存才扫 —— 解决"每次进软件都重新扫描一遍"。
                ["fromCache"] = _svc.Library.Tracks.Count > 0,
                ["bitPerfectMode"] = cfg.BitPerfectMode,
                ["exclusivePreferred"] = cfg.ExclusivePreferred,
                ["volume"] = cfg.Volume,
                ["deviceId"] = cfg.DeviceId,
                ["theme"] = cfg.Theme,
                ["dataDir"] = _svc.DataDir,
                ["pluginDir"] = _svc.PluginDir,
                ["customCssPath"] = _svc.CustomCssPath,
                ["configPath"] = _svc.ConfigPath,
                ["backgroundImage"] = CoverUri(cfg.BackgroundImage),
                ["backgroundPath"] = cfg.BackgroundImage,
                ["backgroundOpacity"] = cfg.BackgroundOpacity,
            });

            HandleListDevices();
            HandleLoadCustomCss();
            HandleListPlugins();
            // ASIO 列表：这里**只枚举**，不做探测。
            // 原因：ProbeAll() 会为每个驱动创建+销毁 COM 实例，
            // 日志实证这会把驱动搞进坏状态（"No device is connected" / "ASE_NotPresent"），
            // 甚至干扰后续播放。枚举只读注册表，无副作用。
            PostAsioList(null);   // null = 只有驱动名，标注"待验证"

            PushState();
            if (_customQueue && _svc.Queue.Current == null) HandleQueue();
        }

        // A worker owns its roots, progress and result. Only the latest request may
        // commit to the live library. The initial detail upgrade never rebuilds a queue.
        private async void HandleScan(bool refresh = false)
        {
            _scanCts?.Cancel();
            var live = _svc.Library;
            if (live.Roots.Count == 0)
            {
                if (!refresh) Post("error", new JsonObject { ["text"] = UiLanguage.T("请先添加音乐文件夹") });
                return;
            }
            using var source = new CancellationTokenSource();
            _scanCts = source;
            var token = source.Token;
            bool Active() => !_disposed && !token.IsCancellationRequested && _scanCts == source;
            var prior = live.Tracks;
            var scanner = new LibraryScanner { CoverCacheDir = live.CoverCacheDir };
            foreach (var root in live.Roots) scanner.AddRoot(root);
            if (!refresh) scanner.Progress += (_, p) =>
            {
                if (token.IsCancellationRequested) return;
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Active()) Post("scanProgress", new JsonObject
                    {
                        ["found"] = p.FilesFound, ["parsed"] = p.FilesParsed,
                        ["current"] = p.CurrentFile, ["done"] = p.Done,
                    });
                }));
            };
            try
            {
                await Task.Run(() =>
                {
                    if (refresh) scanner.RefreshCached(prior, token);
                    else scanner.Scan(token);
                }, token);
                if (!Active()) return;
                live.AdoptTracks(scanner.Tracks, fromCache: false);
                if (!refresh && !_customQueue && _svc.Queue.Count > 0)
                    _svc.Queue.SetItems(live.Tracks, UiLanguage.T("全部曲目"), _svc.Engine.CurrentPath);
                Post(refresh ? "detailsReady" : "scanDone", new JsonObject { ["count"] = live.Tracks.Count });
                await Task.Run(() => TrackCache.Save(_svc.DataDir, scanner.Tracks, StartupLog.Write, token));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!Active()) return;
                if (refresh) StartupLog.Write("曲库资料更新失败 " + ex.GetType().Name);
                else Post("error", new JsonObject { ["text"] = UiLanguage.T("扫描失败: ") + ex.Message });
            }
            finally
            {
                if (_scanCts == source) _scanCts = null;
            }
        }


        private void HandleLibrary(JsonObject msg)
        {
            int offset = msg["offset"]?.GetValue<int>() ?? 0;
            int limit = msg["limit"]?.GetValue<int>() ?? 200;
            string filter = msg["filter"]?.GetValue<string>();

            var all = _svc.Library.Tracks;
            IEnumerable<TrackInfo> q = all;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                string f = filter.Trim();
                q = q.Where(t => Contains(t.DisplayTitle, f) ||
                    (!_trackArtists.ContainsKey(t.Path) && Contains(t.DisplayArtist, f)) ||
                    Contains(t.DisplayAlbum, f) || Contains(ArtistText(t), f) || Contains(AlbumName(t), f));
            }
            var list = q as List<TrackInfo> ?? q.ToList();
            var page = list.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 1000));

            var arr = new JsonArray();
            foreach (var t in page)
            {
                string source = AlbumSource(t);
                _albumMerges.TryGetValue(source, out var group);
                arr.Add(new JsonObject
                {
                    ["path"] = t.Path,
                    ["title"] = t.DisplayTitle,
                    ["artist"] = ArtistText(t),
                    ["artistCredits"] = ArtistCredits(t),
                    ["album"] = group?.Name ?? t.DisplayAlbum,
                    ["albumArtist"] = ArtistName(t.AlbumArtist),
                    ["originalArtist"] = t.DisplayArtist,
                    ["originalAlbumArtist"] = t.AlbumArtist,
                    ["originalAlbum"] = t.DisplayAlbum,
                    ["albumSource"] = source,
                    ["albumKey"] = group?.Id ?? source,
                    ["track"] = t.TrackNumber,
                    ["disc"] = t.DiscNumber,
                    ["year"] = t.Year,
                    ["fileSize"] = t.FileSize,
                    ["genre"] = t.Genre,
                    ["cover"] = CoverUri(t.CoverPath),
                    ["spec"] = SpecJson(t.CachedSpec),
                    ["bitPerfectCapable"] = t.CachedSpec?.Kind == SampleKind.Lossless,
                    ["metadataPending"] = t.NeedsRefresh,
                });
            }

            Post("library", new JsonObject
            {
                ["revision"] = msg["revision"]?.GetValue<int>(),
                ["total"] = list.Count,
                ["offset"] = offset,
                ["items"] = arr,
            });
        }

        private static bool Contains(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack)) return false;
            return haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void HandlePlayAt(JsonObject msg)
        {
            int index = msg["index"]?.GetValue<int>() ?? -1;
            var tracks = _svc.Library.Tracks;
            if (index < 0 || index >= tracks.Count) return;
            _playlistId = null;
            _queueMoods = Array.Empty<string>();
            _customQueue = false;
            _svc.Queue.SetItems(tracks, UiLanguage.T("全部曲目"), tracks[index].Path);
            LoadTrack(tracks[index].Path);
        }

        private void HandlePlayPath(JsonObject msg)
        {
            string path = msg["path"]?.GetValue<string>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            _queueMoods = Array.Empty<string>();
            _svc.SetCurrentPath(path);
            LoadTrack(path);
        }

        /// <summary>
        /// 上一首 / 下一首。
        ///
        /// 关键：顺序由 <see cref="PlayQueue"/> 决定，而不是在这里 index±1。
        /// 只有这样循环与随机才会生效（原实现直接在库列表上加减，绕过了所有模式）。
        /// </summary>
        private void HandleStep(int delta)
        {
            // Only create the default library queue when playback is requested.
            if (!_customQueue && _svc.Queue.Count == 0)
                _svc.Queue.SetItems(_svc.Library.Tracks, UiLanguage.T("全部曲目"), _svc.Engine.CurrentPath);
            var t = delta >= 0 ? _svc.Queue.Next() : _svc.Queue.Prev();
            if (t == null) return;
            LoadTrack(t.Path);
            PushState();
        }

        /// <summary>切换播放模式（All=列表循环 / One=单曲循环 / None=顺序播放）。</summary>
        private void HandleSetRepeat(JsonObject msg)
        {
            string name = msg["value"]?.GetValue<string>();
            RepeatMode m;
            if (string.Equals(name, "one", StringComparison.OrdinalIgnoreCase)) m = RepeatMode.One;
            else if (string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)) m = RepeatMode.None;
            else m = RepeatMode.All;
            _svc.Queue.Repeat = m;
            PushState();
        }

        private void HandleSetShuffle(JsonObject msg)
        {
            bool v = msg["value"] != null && msg["value"].GetValue<bool>();
            _svc.Queue.Shuffle = v;
            PushState();
        }

        /// <summary>把当前播放队列推给界面（界面需要知道"当前列表"是什么）。</summary>
        private string CollectionPath => Path.Combine(_svc.DataDir, "collection.json");
        private bool _collectionInvalid;
        private JsonObject ReadCollection()
        {
            try
            {
                if (!File.Exists(CollectionPath)) return new JsonObject();
                var data = JsonNode.Parse(File.ReadAllText(CollectionPath)).AsObject();
                if (data["playlists"] is not JsonArray || data["history"] is not JsonArray)
                    throw new InvalidDataException(UiLanguage.T("歌单文件格式不正确"));
                return data;
            }
            catch (Exception ex)
            {
                _collectionInvalid = true;
                Post("error", new JsonObject { ["text"] = UiLanguage.T("无法读取歌单，已保护原文件。") + ex.Message });
                return new JsonObject();
            }
        }

        // Each crop has its own key, so cached thumbnails and the previous collection
        // backup keep working. The original image never leaves the web view.
        private void SaveCover(JsonObject msg)
        {
            var result = new JsonObject { ["id"] = msg["id"]?.GetValue<string>() };
            try
            {
                if (_collectionInvalid) throw new InvalidDataException(UiLanguage.T("请先修复歌单文件"));
                var data = msg["jpeg"]?.GetValue<string>();
                if (string.IsNullOrEmpty(data) || data.Length > 2_000_000) throw new InvalidDataException(UiLanguage.T("封面数据过大"));
                var bytes = Convert.FromBase64String(data);
                if (bytes.Length < 4 || bytes[0] != 255 || bytes[1] != 216 || bytes[^2] != 255 || bytes[^1] != 217)
                    throw new InvalidDataException(UiLanguage.T("封面格式有误"));
                string key = Guid.NewGuid().ToString("N");
                File.WriteAllBytes(Path.Combine(_svc.PlaylistCovers, key + ".jpg"), bytes);
                result["key"] = key;
            }
            catch (Exception ex) { result["error"] = ex.Message; }
            Post("coverSaved", result);
        }

        private void SaveCollection(JsonObject msg)
        {
            try
            {
                if (_collectionInvalid) throw new InvalidDataException(UiLanguage.T("请检查配置目录里的 collection.json"));
                var data = msg["collection"].AsObject();
                if (data["playlists"] is not JsonArray || data["history"] is not JsonArray)
                    throw new InvalidDataException(UiLanguage.T("歌单格式不正确"));
                string temp = CollectionPath + ".tmp";
                File.WriteAllText(temp, data.ToJsonString());
                if (File.Exists(CollectionPath)) File.Replace(temp, CollectionPath, CollectionPath + ".bak");
                else File.Move(temp, CollectionPath);
                _trackArtwork = data["trackArtwork"] as JsonObject;
                _onlineOptions = data["online"] as JsonObject;
                _lyricMatches.Selected(_onlineOptions);
                if (_mediaPath != null && _mediaArtwork != ArtworkFor(_mediaPath)) UpdateSystemMedia();
            }
            catch (Exception ex)
            {
                Post("error", new JsonObject { ["text"] = UiLanguage.T("歌单或历史未保存。") + ex.Message });
            }
        }

        private string _playlistId;
        // Keep the rule that generated this queue even if its playlist is edited later.
        private string[] _queueMoods = Array.Empty<string>();
        private bool _customQueue;
        private void PlaySelection(JsonObject msg)
        {
            if (msg["paths"] is not JsonArray paths) return;
            var byPath = new Dictionary<string, TrackInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _svc.Library.Tracks) byPath[t.Path] = t;
            var items = new List<TrackInfo>();
            foreach (var p in paths)
                if (byPath.TryGetValue(p.GetValue<string>(), out var found)) items.Add(found);
            if (items.Count == 0) return;
            _playlistId = msg["playlistId"]?.GetValue<string>();
            _queueMoods = msg["moods"] is JsonArray moods
                ? moods.Select(m => m?.GetValue<string>())
                    .Where(m => m is "relaxed" or "aggressive" or "happy" or "positive" or "sad")
                    .Distinct().Take(2).ToArray()
                : Array.Empty<string>();
            _customQueue = true;
            bool random = msg["random"]?.GetValue<bool>() ?? false;
            var first = random && msg["path"] == null ? items[Random.Shared.Next(items.Count)]
                : items.Find(t => t.Path == msg["path"]?.GetValue<string>()) ?? items[0];
            _svc.Queue.Shuffle = random;
            _svc.Queue.SetItems(items, msg["name"]?.GetValue<string>() ?? UiLanguage.T("歌曲"), first.Path);
            LoadTrack(first.Path);
        }

        private void QueueTrack(string cmd, JsonObject msg)
        {
            var path = msg["path"]?.GetValue<string>();
            var track = _svc.Library.Tracks.Find(t => t.Path == path);
            if (track == null) return;
            var queue = _svc.Queue;
            if (!_customQueue && queue.Count == 0) queue.SetItems(null, UiLanguage.T("手动添加"));
            _customQueue = true;
            if (cmd == "appendQueue") queue.Append(track);
            else queue.PlayNext(track);
            if (cmd == "replay") HandleStep(1);
            else HandleQueue();
        }

        private void EditUpcoming(string cmd, JsonObject msg)
        {
            var queue = _svc.Queue;
            int from = msg["offset"]?.GetValue<int>() ?? -1;
            var (priority, following) = queue.Upcoming();
            int count = priority.Length + following.Length;
            // The playing track may have ended while a drag was in progress.
            string path = msg["path"]?.GetValue<string>();
            if (from >= 0 && from < count)
            {
                var item = from < priority.Length ? priority[from] : following[from - priority.Length];
                if (path == null || path == item.Path)
                {
                    if (cmd == "jumpQueue")
                    {
                        var next = queue.Jump(from);
                        if (next != null) LoadTrack(next.Path);
                        return;
                    }
                    _customQueue = true;
                    if (cmd == "removeQueue") queue.RemoveUpcoming(from);
                    else queue.MoveUpcoming(from, msg["to"]?.GetValue<int>() ?? -1);
                }
            }
            HandleQueue();
        }

        private void HandleQueue()
        {
            var (priority, rest) = _svc.Queue.Upcoming();
            var items = _svc.Queue.Items;
            var arr = new JsonArray();
            foreach (var t in items)
            {
                arr.Add(new JsonObject
                {
                    ["path"] = t.Path,
                    ["title"] = t.DisplayTitle,
                    ["artist"] = ArtistText(t),
                    ["album"] = AlbumName(t),
                    ["duration"] = 0,
                });
            }
            Post("queue", new JsonObject
            {
                ["priority"] = JsonSerializer.SerializeToNode(priority.Select(t => t.Path)),
                ["rest"] = JsonSerializer.SerializeToNode(rest.Select(t => t.Path)),
                ["name"] = _svc.Queue.Name,
                ["index"] = _svc.Queue.Index,
                ["items"] = arr,
            });
        }

        private void HandleSeek(JsonObject msg)
        {
            if (_resume is Bookmark pending && _svc.Engine.CurrentPath == null)
            {
                double seconds = msg["fraction"] is JsonNode fraction ? fraction.GetValue<double>() * pending.Duration
                    : msg["seconds"]?.GetValue<double>() ?? 0;
                _resume = pending with { Position = Math.Clamp(seconds, 0, Math.Max(0, pending.Duration - 0.05)) };
            }
            else if (msg.ContainsKey("fraction"))
            {
                _svc.Engine.SeekFraction(msg["fraction"]?.GetValue<double>() ?? 0);
            }
            else
            {
                double sec = msg["seconds"]?.GetValue<double>() ?? 0;
                _svc.Engine.Seek(TimeSpan.FromSeconds(sec));
            }
            PushState();
        }

        private void HandleListDevices()
        {
            Task.Run(() =>
            {
                try
                {
                    var devices = AudioDeviceProbe.Enumerate();
                    var arr = new JsonArray();
                    foreach (var d in devices)
                    {
                        var rates = new JsonArray();
                        foreach (int r in d.ExclusiveRates) rates.Add(r);
                        arr.Add(new JsonObject
                        {
                            ["id"] = d.Id,
                            ["name"] = d.Name,
                            ["isDefault"] = d.IsDefault,
                            ["mixFormat"] = d.MixFormat,
                            ["supportsExclusive"] = d.SupportsExclusive,
                            ["exclusiveRates"] = rates,
                            ["describe"] = d.Describe(),
                        });
                    }
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        Post("devices", new JsonObject { ["list"] = arr });
                    }));
                }
                catch (Exception ex)
                {
                    Post("error", new JsonObject { ["text"] = UiLanguage.T("枚举设备失败: ") + ex.Message });
                }
            });
        }

        private void HandleSetDevice(JsonObject msg)
        {
            string id = msg["deviceId"]?.GetValue<string>();
            _svc.Engine.DeviceId = string.IsNullOrEmpty(id) ? null : id;
            SaveVolumeAndFlags();
            PushState();
        }
        // 只枚举驱动名。打开设置时实际探测驱动会打断播放。
        private void PostAsioList(List<AsioDriverInfo> list = null)
        {
            // list 为 null 时：只枚举驱动名，不探测。
            // 枚举读注册表、无副作用；探测会创建/销毁 COM 实例，
            // 对全部驱动做一遍会把它们搞进坏状态（日志实证）。
            if (list == null)
            {
                list = new List<AsioDriverInfo>();
                foreach (string name in AsioOutput.EnumerateDrivers())
                {
                    list.Add(new AsioDriverInfo { Name = name, Probed = false });
                }
            }

            var arr = new JsonArray();
            foreach (var d in list)
            {
                var rates = new JsonArray();
                foreach (int r in d.SupportedRates) rates.Add(r);
                arr.Add(new JsonObject
                {
                    ["name"] = d.Name,
                    ["canOpen"] = d.CanOpen,
                    ["error"] = d.Error,
                    ["outputChannels"] = d.OutputChannels,
                    ["framesPerBuffer"] = d.FramesPerBuffer,
                    ["rates"] = rates,
                    ["probed"] = d.Probed,
                    ["describe"] = d.Describe(),
                });
            }
            Post("asio", new JsonObject
            {
                ["list"] = arr,
                ["is32Bit"] = !Environment.Is64BitProcess,
                ["current"] = _svc.Engine.AsioDriver,
                ["active"] = _svc.Engine.Backend == OutputBackend.Asio,
            });
        }

        /// <summary>
        /// 切换输出后端。
        /// driver 为空表示切回 WASAPI；否则切到 ASIO 并使用该驱动。
        /// </summary>
        private void HandleSetAsio(JsonObject msg)
        {
            string driver = msg["driver"]?.GetValue<string>();
            if (string.IsNullOrEmpty(driver))
            {
                _svc.Engine.Backend = OutputBackend.Wasapi;
            }
            else
            {
                _svc.Engine.AsioDriver = driver;
                _svc.Engine.Backend = OutputBackend.Asio;
            }
            SaveVolumeAndFlags();
            PushState();
            // 切换输出后只更新驱动名。
            // 每点一次就重新探测全部驱动，会反复创建/销毁 ASIO COM 对象，
            // 在正在播放时会造成明显爆音（用户实测反馈）。
            // 列表内容不会因为"选了哪个驱动"而变化，没必要重探。
            PostAsioList();
        }

        private void HandleAddRoot(JsonObject msg)
        {
            string path = msg["path"]?.GetValue<string>();
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            _scanCts?.Cancel();
            _svc.Library.AddRoot(path);
            RootsChanged();
        }


        private void HandleRemoveRoot(JsonObject msg)
        {
            string path = msg["path"]?.GetValue<string>();
            if (string.IsNullOrEmpty(path)) return;
            _scanCts?.Cancel();
            _svc.Library.Roots.Remove(path);
            if (_svc.Library.Roots.Count == 0)
            {
                _svc.Library.AdoptTracks(new List<TrackInfo>(), fromCache: false);
                TrackCache.Save(_svc.DataDir, _svc.Library.Tracks, StartupLog.Write);
                _svc.Queue.SetItems(_svc.Library.Tracks, UiLanguage.T("全部曲目"));
                _queueMoods = Array.Empty<string>();
                _playlistId = null;
                _resume = null;
                PushState();
            }
            RootsChanged();
        }

        private void RootsChanged()
        {
            var cfg = _svc.LoadConfig();
            cfg.LibraryRoots = _svc.Library.Roots.ToList();
            _svc.SaveConfig(cfg);
            Post("roots", new JsonObject
            {
                ["roots"] = new JsonArray(cfg.LibraryRoots.Select(r => (JsonNode)JsonValue.Create(r)).ToArray()),
                ["trackCount"] = _svc.Library.Tracks.Count,
            });
            // Start in the same UI turn as the folder change. A WebView round trip can
            // deliver an obsolete scan request after the last folder has been removed.
            if (cfg.LibraryRoots.Count > 0) HandleScan();
        }


        private void SaveVolumeAndFlags()
        {
            var cfg = _svc.LoadConfig();
            cfg.BitPerfectMode = _svc.Engine.BitPerfectMode;
            cfg.ExclusivePreferred = _svc.Engine.ExclusivePreferred;
            cfg.Volume = _svc.Engine.Volume;
            cfg.DeviceId = _svc.Engine.DeviceId;
            // 输出后端的选择也必须持久化。
            // 漏了这两行时：LoadConfig() 读不到，每次重载都回退 WASAPI，
            // 表现为"切成 ASIO 后左下角仍显示 WASAPI"（真实用户报过）。
            cfg.Backend = _svc.Engine.Backend == OutputBackend.Asio ? "Asio" : "Wasapi";
            cfg.AsioDriver = _svc.Engine.AsioDriver;
            cfg.DopLimit = _svc.Engine.DopLimit;
            cfg.DopDevice = _svc.Engine.DopDevice;
            _svc.SaveConfig(cfg);
        }

        /// <summary>
        /// 设置自定义背景图。
        /// path 为空 = 清除。图片用现有的 phonograph.file 虚拟主机显示，
        /// 所以不需要把图片复制到程序目录。
        /// </summary>
        private void HandleSetBackground(JsonObject msg)
        {
            try
            {
                string path = msg["path"]?.GetValue<string>();
                var cfg = _svc.LoadConfig();

                if (string.IsNullOrEmpty(path))
                {
                    cfg.BackgroundImage = null;
                }
                else if (File.Exists(path))
                {
                    cfg.BackgroundImage = Path.GetFullPath(path);
                }
                else
                {
                    Post("error", new JsonObject { ["text"] = UiLanguage.T("背景图不存在: ") + path });
                    return;
                }

                if (msg.ContainsKey("opacity"))
                {
                    float op = (float)(msg["opacity"]?.GetValue<double>() ?? 0.35);
                    cfg.BackgroundOpacity = Math.Max(0f, Math.Min(1f, op));
                }

                _svc.SaveConfig(cfg);
                Post("background", new JsonObject
                {
                    ["url"] = CoverUri(cfg.BackgroundImage),
                    ["path"] = cfg.BackgroundImage,
                    ["opacity"] = cfg.BackgroundOpacity,
                });
            }
            catch (Exception ex)
            {
                Post("error", new JsonObject { ["text"] = UiLanguage.T("设置背景失败: ") + ex.Message });
            }
        }

        private void HandleLoadCustomCss()
        {
            string css = null;
            try
            {
                if (File.Exists(_svc.CustomCssPath))
                    css = File.ReadAllText(_svc.CustomCssPath, System.Text.Encoding.UTF8);
            }
            catch { }
            Post("customCss", new JsonObject { ["css"] = css ?? "", ["path"] = _svc.CustomCssPath });
        }

        private void HandleSaveCustomCss(JsonObject msg)
        {
            try
            {
                string css = msg["css"]?.GetValue<string>() ?? "";
                File.WriteAllText(_svc.CustomCssPath, css, new System.Text.UTF8Encoding(false));
                Post("customCss", new JsonObject
                {
                    ["css"] = css,
                    ["path"] = _svc.CustomCssPath,
                    ["saved"] = true,
                });
            }
            catch (Exception ex)
            {
                Post("error", new JsonObject { ["text"] = UiLanguage.T("保存自定义样式失败: ") + ex.Message });
            }
        }

        private void HandleListPlugins()
        {
            var arr = new JsonArray();
            try
            {
                foreach (string f in Directory.GetFiles(_svc.PluginDir, "*.js"))
                {
                    arr.Add(new JsonObject
                    {
                        ["name"] = Path.GetFileName(f),
                        ["url"] = "https://phonograph.plugin/"
                                 + Uri.EscapeDataString(Path.GetFileName(f)),
                    });
                }
            }
            catch { }
            Post("plugins", new JsonObject { ["list"] = arr, ["dir"] = _svc.PluginDir });
        }

        private void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                Post("error", new JsonObject { ["text"] = UiLanguage.T("打开目录失败: ") + ex.Message });
            }
        }

        // ================================================================
        // 推送
        // ================================================================

        private void SampleListening()
        {
            if (_disposed || !_dispatcher.CheckAccess()) return;
            var engine = _svc.Engine;
            _stats.Sample(Volatile.Read(ref _trackLoad), engine.CurrentPath,
                engine.State == PlayerState.Playing, engine.Seeking, engine.Position.TotalSeconds,
                engine.Duration.TotalSeconds, (double)System.Diagnostics.Stopwatch.GetTimestamp() /
                System.Diagnostics.Stopwatch.Frequency, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        private void PushState()
        {
            SampleListening();
            var engine = _svc.Engine;
            var pending = engine.CurrentPath == null ? _resume : null;
            Post("state", new JsonObject
            {
                ["seeking"] = engine.Seeking,
                ["deviceId"] = engine.DeviceId,
                ["state"] = pending != null ? "Paused" : engine.State.ToString(),
                ["resumable"] = pending != null,
                ["position"] = pending?.Position ?? engine.Position.TotalSeconds,
                ["duration"] = pending?.Duration ?? engine.Duration.TotalSeconds,
                ["index"] = _svc.CurrentIndex,
                ["path"] = pending?.Path ?? engine.CurrentPath,
                ["spec"] = SpecJson(engine.CurrentSpec),
                ["bitPerfect"] = BitPerfectJson(engine.BitPerfect),
                ["volume"] = engine.Volume,
                ["bitPerfectMode"] = engine.BitPerfectMode,
                ["dopLimit"] = engine.DopLimit,
                ["dopDevice"] = engine.DopDevice,
                // ASIO 缓冲诊断：欠载次数、补静音字节、积压字节数。
                // 直接显示在界面上，这样"爆音是不是供给不足"一眼可见，不用猜。
                //
                // 为什么要给 asioBufferedMs 而不是原始字节：
                //   字节数用户无法判断"够不够"，毫秒数一眼就知道缓冲有多深。
                //
                // 为什么要给 asioPadded：
                //   欠载计数器只在"一个字节都取不到"时才 +1，会漏报
                //   "每次都差一点、一直在补静音"这种**持续爆音**。
                //   补静音字节数按量算，不会漏。
                ["asioUnderrun"] = engine.AsioUnderrunCount,
                ["asioPadded"] = engine.AsioPaddedBytes,
                ["asioPumped"] = engine.AsioPumpedBytes,
                ["asioBufferedMs"] = engine.AsioBufferedMs,
                ["asioRelayRate"] = engine.AsioRelayRate,
                ["exclusivePreferred"] = engine.ExclusivePreferred,
                // 播放模式：界面按钮的显示状态
                ["repeat"] = _svc.Queue.Repeat.ToString(),
                ["shuffle"] = _svc.Queue.Shuffle,
                ["queueName"] = _svc.Queue.Name,
                ["queueCount"] = _svc.Queue.Count,
            });
        }

        private JsonObject SpecJson(AudioSpec spec)
        {
            if (spec == null) return null;
            return new JsonObject
            {
                ["sampleRate"] = spec.SampleRate,
                ["bitDepth"] = spec.BitDepth,
                ["bitRateKbps"] = spec.BitRateKbps,
                ["variableBitRate"] = spec.VariableBitRate,
                ["channels"] = spec.Channels,
                ["kind"] = spec.Kind.ToString(),
                ["isHiRes"] = spec.IsHiRes,
                ["dsdMultiplier"] = spec.DsdMultiplier,
                ["dstCompressed"] = spec.DstCompressed,
                ["describe"] = spec.Describe(),
            };
        }

        private static JsonObject BitPerfectJson(BitPerfectStatus bp)
        {
            if (bp == null) return null;
            return new JsonObject
            {
                // 这个字段必须存在：JS 靠它区分显示 "ASIO" 还是 "WASAPI"。
                // 早期漏了它，导致状态点永远显示 WASAPI（真实用户困惑过）。
                ["backend"] = bp.Backend.ToString(),
                ["driverInUse"] = bp.AsioDriver,
                ["isBitPerfect"] = bp.IsBitPerfect,
                ["isDop"] = bp.IsDop,
                ["dopReason"] = bp.DopReason,
                ["exclusiveMode"] = bp.ExclusiveMode,
                ["rateMatches"] = bp.RateMatches,
                ["depthSufficient"] = bp.DepthSufficient,
                ["channelsMatch"] = bp.ChannelsMatch,
                ["noSoftwareProcessing"] = bp.NoSoftwareProcessing,
                ["sourceIsDsd"] = bp.SourceIsDsd,
                ["deviceName"] = bp.DeviceName,
                ["outputFormat"] = bp.OutputFormat,
                ["reason"] = bp.Reason,
                // Explain() 内部按 bp.Backend 措辞，所以也要用实际后端
                ["explain"] = bp.Explain(),
            };
        }

        /// <summary>
        /// 把本地封面文件转成 WebView2 能加载的 URL。
        ///
        /// 形式：https://phonograph.file/&lt;URL 编码的绝对路径&gt;
        /// 由 MainWindow 的 WebResourceRequested 拦截器负责读盘返回。
        ///
        /// 注意盘符前的斜杠处理：Uri 会把 "E:/音乐/x.jpg" 规范化成 "/E:/音乐/x.jpg"，
        /// 于是还原时会多出一个前导反斜杠。拦截器里必须去掉它，否则永远 404 ——
        /// 这个坑真实发生过（表现是"URL 看着对、封面全空白"）。
        /// </summary>
        private string CoverUri(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                string full = Path.GetFullPath(path);
                return "https://phonograph.file/" + Uri.EscapeDataString(full.Replace('\\', '/'));
            }
            catch { return null; }
        }

        /// <summary>供冒烟测试验证 URL 形态与往返还原（不影响正常运行）。</summary>
        public string BuildCoverUriForTest(string path) => CoverUri(path);

        /// <summary>底层 WebView2 实例（供冒烟测试执行脚本，验证浏览器侧行为）。</summary>
        public WebView2 WebView => _web;

        /// <summary>在界面里执行一段 JS 并取回结果（供冒烟测试做浏览器侧验证）。</summary>
        public async Task<string> RunScriptAsync(string script)
        {
            try
            {
                if (_web?.CoreWebView2 == null) return null;
                return await _web.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                StartupLog.Write("执行脚本失败: " + ex.Message);
                return null;
            }
        }

        private void Post(string type, JsonObject payload)
        {
            if (_disposed) return;
            try
            {
                var envelope = new JsonObject
                {
                    ["type"] = type,
                    ["data"] = payload,
                };
                // 测试钩子：让冒烟测试能在不解析 WebView 消息的前提下拿到同样的数据
                try { SmokeMessage?.Invoke(type, payload); } catch { }

                string json = envelope.ToJsonString();
                if (_dispatcher.CheckAccess()) Send(json);
                else _dispatcher.BeginInvoke(new Action(() => Send(json)));
            }
            catch (Exception ex)
            {
                StartupLog.Write("推送 " + type + " 失败: " + ex.Message);
            }
        }

        private void Send(string json)
        {
            try
            {
                if (_web?.CoreWebView2 == null) return;
                _web.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_initialized && UseSession) SavePlayback();
            SampleListening();
            _stats.Save();
            _disposed = true;
            _analysis.Dispose();
            foreach (string key in _onlineRequests.Keys.ToArray()) CancelOnline(key);
            _catalog?.Dispose();
            _asking?.Cancel();
            ReleaseSystemMedia();
            _positionTimer.Stop();
            _scanCts?.Cancel();
            try { _web.CoreWebView2.WebMessageReceived -= OnWebMessage; } catch { }
        }
    }
}
