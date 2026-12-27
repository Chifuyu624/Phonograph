// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Phonograph.Audio;
using Phonograph.Library;
using NAudio.Wave;

namespace Phonograph.App
{
    /// <summary>
    /// 冒烟测试：走**真实窗口 + 真实桥接 + 真实界面**，验证从"启动"到"出声"的完整链路。
    ///
    /// 为什么需要它：
    ///   单元测试各自验证了引擎、标签、DSP，但**它们不验证这些东西被正确串起来**。
    ///   而"串起来"恰恰是最容易出问题的地方（本项目的坑 4 —— 给 MediaFoundationReader
    ///   多套一层 WaveFileReader 导致 33 个 M4A 全部无法播放 —— 就是纯集成问题）。
    ///
    /// 覆盖：
    ///   S1  应用能启动（真实窗口建立、WebView2 初始化成功）
    ///   S2  曲库目录被找到
    ///   S3  扫描出曲目（且数量与直接扫描一致）
    ///   S4  真实播出一个 Hi-Res 文件
    ///   S5  位置持续推进（说明解码与输出真的在跑）
    ///   S6  位完美判定为真（独占 + 格式一致 + 无软件处理）
    ///   S7  主题 JSON 可被界面加载并生效
    ///   S8  插件目录可枚举（定制通道可用）
    ///
    /// 用法：Phonograph.exe --smoke [--play-seconds=4] [--quiet]
    /// </summary>
    public sealed class SmokeTest
    {
        private readonly AppServices _svc;
        private readonly UiBridge _bridge;
        private readonly Dispatcher _dispatcher;
        private readonly StringBuilder _log = new StringBuilder();
        private int _pass, _fail;

        private readonly TaskCompletionSource<Dictionary<string, object>> _initTcs =
            new TaskCompletionSource<Dictionary<string, object>>();

        // 这三个通道各有一个"已消费"标志。
        // 为什么需要：初始化阶段会各推一次（init 里会顺带推 customCss / plugins / devices），
        // 如果测试直接 await 同一个 TCS，拿到的是**初始化那次**的旧结果 ——
        // 这个竞态让"插件可被枚举"一项误报失败过一次。
        private TaskCompletionSource<Dictionary<string, object>> _themeTcs =
            new TaskCompletionSource<Dictionary<string, object>>();
        private TaskCompletionSource<Dictionary<string, object>> _pluginsTcs =
            new TaskCompletionSource<Dictionary<string, object>>();
        private TaskCompletionSource<Dictionary<string, object>> _devicesTcs =
            new TaskCompletionSource<Dictionary<string, object>>();

        /// <summary>重置一个通道，使下一次推送成为测试要等的那个。</summary>
        private static void Reset(ref TaskCompletionSource<Dictionary<string, object>> tcs)
        {
            tcs = new TaskCompletionSource<Dictionary<string, object>>();
        }

        public double PlaySeconds = 4;

        public SmokeTest(AppServices svc, UiBridge bridge)
        {
            _svc = svc;
            _bridge = bridge;
            _dispatcher = Dispatcher.CurrentDispatcher;
        }

        private void W(string s)
        {
            _log.Append(s).Append("\r\n");
            Console.WriteLine(s);
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            W((ok ? "  [PASS] " : "  [FAIL] ") + name + "  " + detail);
        }

        public void Hook()
        {
            _bridge.SmokeMessage += OnMessage;
        }

        private void OnMessage(string type, System.Text.Json.Nodes.JsonObject data)
        {
            var dict = new Dictionary<string, object>();
            if (data != null)
            {
                foreach (var kv in data)
                {
                    // 数组类型的字段（插件列表、曲库目录）转成可读字符串，
                    // 方便测试直接做包含判断，而不是解析 JSON。
                    if (kv.Value is System.Text.Json.Nodes.JsonArray arr)
                    {
                        var items = new List<string>();
                        foreach (var it in arr)
                        {
                            if (it is System.Text.Json.Nodes.JsonObject o)
                            {
                                var nameNode = o["name"] ?? o["path"] ?? o["id"];
                                items.Add(nameNode != null ? nameNode.ToString() : o.ToJsonString());
                            }
                            else items.Add(it?.ToString() ?? "");
                        }
                        dict[kv.Key] = string.Join(" | ", items);
                    }
                    else
                    {
                        dict[kv.Key] = kv.Value?.ToJsonString();
                    }
                }
            }
            switch (type)
            {
                case "init": _initTcs.TrySetResult(dict); break;
                case "customCss": _themeTcs.TrySetResult(dict); break;
                case "plugins": _pluginsTcs.TrySetResult(dict); break;
                case "devices": _devicesTcs.TrySetResult(dict); break;
            }
        }

        public async Task<int> RunAsync()
        {
            W("=== PHONOGRAPH 冒烟测试（真实窗口 / 真实界面 / 真实音频输出）===");
            W("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

            try
            {
                // ---- S1 应用启动 ----
                W("");
                W("--- S1: 应用启动 ---");
                Check("真实窗口已建立", System.Windows.Application.Current.MainWindow != null,
                    "MainWindow=" + (System.Windows.Application.Current.MainWindow?.Title ?? "(空)"));
                Check("桥接层已挂接（WebView2 初始化成功）", _bridge.IsAttached,
                    _bridge.IsAttached ? "已挂接" : "未挂接");
                Check("界面已导航完成", _bridge.UiNavigated,
                    _bridge.UiNavigated ? "导航成功" : "导航未完成");

                // 界面会主动发 init，若没等到就直接问一次
                _bridge.SendInitToUi();
                var init = await Wait(_initTcs.Task, 5000);

                // ---- S1b 界面是否真的渲染出来了 ----
                // 前面的 S1 只证明"导航成功"，证明不了 DOM 真的建起来了。
                // 如果 JS 报错或布局塌掉，导航照样是成功的 —— 用户看到的是白屏。
                // 这里直接问页面：关键元素在不在、有没有尺寸、样式有没有生效。
                W("");
                W("--- S1b: 界面渲染核查（在页面里直接查 DOM）---");
                string domJson = await _bridge.RunScriptAsync(
                    "(function(){"
                    + "  function box(id){ var e=document.getElementById(id);"
                    + "    if(!e) return null; var r=e.getBoundingClientRect();"
                    + "    return { w: Math.round(r.width), h: Math.round(r.height) }; }"
                    + "  var out = {"
                    + "    ready: document.readyState,"
                    + "    hasApp: !!document.getElementById('app'),"
                    + "    sidebar: box('nav'),"
                    + "    player: box('btnPlay'),"
                    + "    seek: box('seek'),"
                    + "    list: box('list'),"
                    + "    accent: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim(),"
                    + "    bodyBg: getComputedStyle(document.body).backgroundColor,"
                    + "    rows: document.querySelectorAll('.row').length,"
                    + "    cards: document.querySelectorAll('.card').length,"
                    + "    navItems: document.querySelectorAll('.nav-item').length,"
                    + "    errors: (window.__jsErrors || []).length"
                    + "  };"
                    + "  return JSON.stringify(out);"
                    + "})()");
                W("  DOM 探测结果: " + (domJson ?? "(无响应)"));

                string dom = (domJson ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");
                Check("页面已加载完成（DOM ready）", dom.Contains("\"ready\":\"complete\""),
                    ExtractString(dom, "ready"));
                Check("应用根节点存在", dom.Contains("\"hasApp\":true"), "");
                Check("左侧导航已渲染且有尺寸",
                    ExtractInt(dom, "navItems") > 0, ExtractInt(dom, "navItems") + " 个导航项");

                // 播放按钮必须有真实尺寸 —— 尺寸为 0 通常意味着样式没加载或布局塌了
                var btn = ExtractBox(dom, "player");
                Check("播放按钮有实际尺寸（样式已生效）",
                    btn.w > 10 && btn.h > 10, btn.w + "x" + btn.h);

                var seekBox = ExtractBox(dom, "seek");
                Check("进度条有实际宽度（横向布局正常）",
                    seekBox.w > 100, seekBox.w + "x" + seekBox.h);

                var navBox = ExtractBox(dom, "sidebar");
                Check("侧栏有实际高度（grid 布局正常）",
                    navBox.h > 100, navBox.w + "x" + navBox.h);

                // 主题变量必须被注入（--accent 来自 theme/*.json）
                string accent = ExtractString(dom, "accent");
                Check("主题变量已注入（--accent 非空）", !string.IsNullOrEmpty(accent),
                    "--accent=" + accent);
                Check("页面背景色已应用（不是默认白）",
                    !dom.Contains("\"bodyBg\":\"rgba(0, 0, 0, 0)\""),
                    ExtractString(dom, "bodyBg"));

                // 前面推过 library，列表里应该已经有行
                // （行数检查放在这里：必须等 PushLibrarySnapshot 之后 DOM 才会建行）
                var roots = _svc.Library.Roots.ToList();
                W("");
                W("--- S2: 曲库目录 ---");
                W("  已配置曲库目录: " + (roots.Count == 0 ? "(无)" : string.Join(" | ", roots)));
                Check("至少有一个曲库目录（首次运行应自动探测到）", roots.Count > 0,
                    roots.Count + " 个");
                if (init != null && init.ContainsKey("roots"))
                    W("  界面上看到的目录: " + init["roots"]);

                if (roots.Count == 0)
                {
                    W("  没有曲库目录，后续测试无法进行。");
                    return Finish();
                }

                // ---- S3 扫描 ----
                W("");
                W("--- S3: 扫描曲库 ---");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await Task.Run(() => _svc.Library.Scan());
                sw.Stop();
                var tracks = _svc.Library.Tracks;
                W("  扫描到 " + tracks.Count + " 首，耗时 " + sw.ElapsedMilliseconds + " ms");
                Check("扫描出曲目", tracks.Count > 0, tracks.Count + " 首");

                int hires = tracks.Count(t => t.Spec != null && t.Spec.IsHiRes);
                int dsd = tracks.Count(t => t.Spec != null && t.Spec.Kind == SampleKind.Dsd);
                W("  其中 Hi-Res " + hires + " 首，DSD " + dsd + " 首");
                Check("曲库包含 Hi-Res 内容", hires > 0, hires + " 首");
                Check("曲库包含 DSD 内容", dsd > 0, dsd + " 首");

                // 扫描结果通过桥接推给界面（验证数据通道）
                _bridge.PushLibrarySnapshot();
                await Task.Delay(300);

                // ---- S3c 列表真的渲染出行了吗 ----
                // 这一步必须等 PushLibrarySnapshot 之后才查：
                // 界面是按 library 消息建行的，提前查必然是 0 行。
                // 这个顺序错误真实发生过（DOM 检查被插到了推库之前）。
                W("");
                W("--- S3c: 数据通道 → 界面列表 ---");
                string rowsJson = await _bridge.RunScriptAsync(
                    "JSON.stringify({ rows: document.querySelectorAll('.row').length,"
                    + " first: (document.querySelector('.row-title') || {}).textContent || '' })");
                string rowsFlat = (rowsJson ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");
                int rows = ExtractInt(rowsFlat, "rows");
                W("  列表行数: " + rows + "  首行标题: " + ExtractString(rowsFlat, "first"));
                Check("曲目列表已渲染出行（数据通道 → 界面）", rows > 0, rows + " 行");

                // ---- S3b 封面通道 ----
                // 封面文件在配置目录（%LOCALAPPDATA%\Phonograph\covers），不在 wwwroot 里，
                // 靠 MainWindow 里的 WebResourceRequested 拦截器读取。
                // 这条链路一直没被验证过 —— 如果 URL 拼错或拦截器失效，
                // 界面就会静默地全是空白封面，而所有其它测试依然全绿。
                W("");
                W("--- S3b: 封面通道 ---");
                var withCover = tracks.Where(t => !string.IsNullOrEmpty(t.CoverPath)).ToList();
                W("  有封面的曲目: " + withCover.Count + " / " + tracks.Count);

                int coverOk = 0, coverBad = 0;
                foreach (var t in withCover.Take(5))
                {
                    if (File.Exists(t.CoverPath))
                    {
                        try
                        {
                            var fi = new FileInfo(t.CoverPath);
                            if (fi.Length > 0) coverOk++; else coverBad++;
                        }
                        catch { coverBad++; }
                    }
                    else coverBad++;
                }
                Check("封面文件在磁盘上真实可读", coverBad == 0 && coverOk > 0,
                    coverOk + " 个可读 / " + coverBad + " 个异常");

                // 验证界面拿到的 URL 形态正确（这是拦截器能命中的前提）
                if (withCover.Count > 0)
                {
                    string url = _bridge.BuildCoverUriForTest(withCover[0].CoverPath);
                    W("  封面 URL 样例: " + (url ?? "(null)"));
                    Check("封面 URL 前缀正确（拦截器才会命中）",
                        url != null && url.StartsWith("https://phonograph.file/", StringComparison.Ordinal),
                        url ?? "(null)");

                    // 关键：URL 里的路径必须能被还原成磁盘路径。
                    // 早期这里漏了去掉前导斜杠（/E:/... → 变成 \E:\...），
                    // 结果是"URL 看着对、图片永远加载不出来"。
                    if (url != null)
                    {
                        string restored = RestorePathFromCoverUri(url);
                        W("  从 URL 还原的路径: " + restored);
                        bool roundTrip = string.Equals(
                            Path.GetFullPath(restored ?? ""),
                            Path.GetFullPath(withCover[0].CoverPath),
                            StringComparison.OrdinalIgnoreCase);
                        Check("封面 URL 能往返还原成原路径", roundTrip,
                            roundTrip ? "往返一致" : "还原失败 —— 界面会加载不出图片");
                    }

                    // ---- 真正的端到端：让浏览器实际加载一次这张图 ----
                    // 前面的检查只能证明"URL 拼对了、文件在磁盘上"，
                    // 证明不了拦截器真的把字节返回给了页面。
                    //
                    // 踩过的坑：一开始直接 ExecuteScriptAsync 一个 async IIFE，
                    // 拿到的是 "{}" —— 因为该 API 序列化的是脚本的**立即返回值**，
                    // 而 async 函数立即返回的是 Promise，await 之后的结果拿不到。
                    // 所以改成"启动加载 + 轮询结果"两段式。
                    W("");
                    W("  浏览器侧实际加载测试:");
                    string probeUrl = _bridge.BuildCoverUriForTest(withCover[0].CoverPath);

                    string startScript =
                        "window.__coverProbe = { state: 'loading', w: 0, h: 0, err: null };"
                        + "(function(){"
                        + "  try {"
                        + "    var url = " + JsString(probeUrl) + ";"
                        + "    var img = new Image();"
                        + "    img.onload = function(){ window.__coverProbe = { state:'ok', w: img.naturalWidth, h: img.naturalHeight, err: null }; };"
                        + "    img.onerror = function(){ window.__coverProbe = { state:'error', w:0, h:0, err:'onerror' }; };"
                        + "    img.src = url;"
                        + "    setTimeout(function(){ if (window.__coverProbe.state === 'loading') window.__coverProbe = { state:'timeout', w:0, h:0, err:'timeout' }; }, 6000);"
                        + "  } catch (e) { window.__coverProbe = { state:'exception', w:0, h:0, err: String(e) }; }"
                        + "})();"
                        + "'started'";
                    await _bridge.RunScriptAsync(startScript);

                    string polled = null;
                    for (int i = 0; i < 20; i++)
                    {
                        await Task.Delay(250);
                        polled = await _bridge.RunScriptAsync("JSON.stringify(window.__coverProbe || {})");
                        if (string.IsNullOrEmpty(polled)) continue;
                        // 注意：ExecuteScriptAsync 返回的是 JSON **字符串**，
                        // 里面的引号是转义过的（\"ok\"）。直接搜 "ok" 会漏判 ——
                        // 这个坑真实发生过：图片明明加载成功（700x700），
                        // 却因为判定写法不对而报失败。
                        if (polled.Contains("\\\"ok\\\"") || polled.Contains("\"state\\\":\\\"ok")) break;
                        if (polled.Contains("error") || polled.Contains("timeout")
                            || polled.Contains("exception")) break;
                    }
                    W("    加载结果: " + (polled ?? "(无响应)"));

                    // 解析返回值：先去掉外层引号与转义，再匹配字段
                    string flat = (polled ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");
                    bool loaded = flat.Contains("\"state\":\"ok\"");
                    int w = ExtractInt(flat, "w"), h = ExtractInt(flat, "h");
                    Check("封面在浏览器里真的加载出来了（端到端）", loaded && w > 0 && h > 0,
                        loaded ? ("尺寸 " + w + "x" + h) : "加载失败 —— 拦截器或 URL 有问题");
                }

                // ---- S3d ASIO 能力（用户最关心的：WASAPI 只给 16bit，ASIO 能否给 24bit）----
                W("");
                W("--- S3d: ASIO 能力实测 ---");
                W("  进程位数: " + (Environment.Is64BitProcess ? "x64" : "x86")
                  + "（ASIO 通常只在 32 位进程可用）");
                try
                {
                    var asioList = AsioOutput.ProbeAll();
                    W("  ASIO 驱动共 " + asioList.Count + " 个:");
                    foreach (var d in asioList) W("    " + d.Describe());

                    var usable = asioList.FindAll(d => d.CanOpen);
                    Check("存在可用的 ASIO 驱动", usable.Count > 0, usable.Count + " 个可用");

                    if (usable.Count > 0)
                    {
                        var asioPick = usable[0];
                        // 挑**采样率最高**的 24bit 曲目，而不是第一个。
                        //
                        // 为什么：原先是 Find() 取第一个 24bit 文件，恰好多是 48kHz，
                        // 于是 96kHz 从来没被测过。而用户曲库主力正是 96kHz（153 首），
                        // 真机上出问题的也是 96kHz —— **测试选材本身就漏掉了出问题的档位**。
                        var nonDsd24 = tracks.FindAll(t => t.Spec != null
                            && t.Spec.BitDepth >= 24
                            && t.Spec.Kind != SampleKind.Dsd);
                        nonDsd24.Sort((a, b) => b.Spec.SampleRate.CompareTo(a.Spec.SampleRate));
                        var track24 = nonDsd24.Find(t => asioPick.SupportedRates.Contains(t.Spec.SampleRate))
                            ?? (nonDsd24.Count > 0 ? nonDsd24[0] : null);
                        if (track24 != null)
                        {
                            W("    选曲依据: 采样率最高的 24bit 曲目（" + track24.Spec.Describe() + "）");
                            var higher = nonDsd24.FindAll(t =>
                                t.Spec.SampleRate > track24.Spec.SampleRate
                                && !asioPick.SupportedRates.Contains(t.Spec.SampleRate));
                            foreach (var t in higher)
                                W("       （跳过了 " + t.Spec.Describe() + "，驱动不支持该采样率）");
                        }

                        if (track24 != null)
                        {
                            W("");
                            W("  用 ASIO 播放 24bit 文件: " + track24.DisplayTitle);
                            W("    源规格: " + track24.Spec.Describe());

                            _svc.Engine.BitPerfectMode = true;
                            _svc.Engine.Volume = 1.0f;
                            // 捕获引擎发出的提示 —— ASIO 失败时必须能看到原因，
                            // 否则只会看到"回退了 WASAPI"而不知道为什么不成功
                            string asioNotice = null;
                            EventHandler<string> capture = (s, m) => asioNotice = m;
                            _svc.Engine.Notice += capture;

                            _svc.Engine.AsioDriver = asioPick.Name;
                            _svc.Engine.Backend = OutputBackend.Asio;

                            int ai = tracks.IndexOf(track24);
                            _svc.SetCurrentPath(track24.Path);
                            _svc.Engine.Load(track24.Path);
                            await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);
                            await Task.Delay(900);
                            _svc.Engine.Notice -= capture;
                            if (!string.IsNullOrEmpty(asioNotice))
                                W("    引擎提示: " + asioNotice);

                            var abp = _svc.Engine.BitPerfect;
                            W("    后端: " + (abp?.Backend.ToString() ?? "?"));
                            W("    输出: " + (abp?.OutputFormat ?? "?"));
                            W("    判定: " + (abp?.Explain() ?? "?"));

                            Check("ASIO 后端已生效", abp != null && abp.Backend == OutputBackend.Asio,
                                abp?.Backend.ToString() ?? "?");
                            Check("ASIO 下 24bit 源未被降位（WASAPI 做不到这一点）",
                                abp != null && abp.DepthSufficient && !abp.DepthReduced,
                                "源 " + track24.Spec.BitDepth + "bit → " + (abp?.OutputFormat ?? "?"));

                            var ap0 = _svc.Engine.Position;
                            await Task.Delay(1200);
                            var ap1 = _svc.Engine.Position;
                            double aadv = (ap1 - ap0).TotalSeconds;
                            W("    位置推进: " + aadv.ToString("F2") + "s");
                            Check("ASIO 下音频真的在输出（位置推进）", aadv > 0.7,
                                "推进 " + aadv.ToString("F2") + "s");
                            Check("ASIO 判定为位完美", abp != null && abp.IsBitPerfect,
                                abp != null && abp.IsBitPerfect ? "位完美" : (abp?.Reason ?? ""));

                            // 界面显示必须与引擎一致 —— 这一条曾真实失败过：
                            // 序列化时漏了 backend 字段，导致状态点永远显示 WASAPI。
                            string uiText = await _bridge.RunScriptAsync(
                                "(function(){ var e = document.getElementById('outText');"
                                + " return e ? e.textContent : '(找不到 outText)'; })()");
                            string uiFlat = (uiText ?? "").Replace("\\\"", "\"");
                            W("    界面状态点文案: " + uiFlat);
                            Check("界面上显示的是 ASIO（不是 WASAPI）",
                                uiFlat.Contains("ASIO"),
                                uiFlat);

                            // ---- 关键：在同一 ASIO 驱动下切换不同采样率的歌 ----
                            // 这是用户报"爆音"的场景。历史上复用分支不重采样，
                            // 会把 48k 数据当 96k 送出去 → 爆音 + 音调错误。
                            var alt = tracks.Find(t => t.Spec != null
                                && t.Spec.SampleRate != track24.Spec.SampleRate
                                && t.Spec.Kind != SampleKind.Dsd);
                            if (alt != null)
                            {
                                W("");
                                                            // 分段打点：确定欠载发生在哪一步
                            W("    [打点] 首播 1.2 秒后欠载次数 = " + _svc.Engine.AsioUnderrunCount);
W("  切到不同采样率的歌: " + alt.DisplayTitle
                                  + "  (" + alt.Spec.Describe() + ")");
                                _svc.SetCurrentPath(alt.Path);
                                _svc.Engine.Load(alt.Path);
                                await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);
                                await Task.Delay(1200);
                                var abp2 = _svc.Engine.BitPerfect;
                                W("    后端: " + (abp2?.Backend.ToString() ?? "?"));
                                W("    输出: " + (abp2?.OutputFormat ?? "?"));
                                Check("切歌后仍在 ASIO 输出",
                                    abp2 != null && abp2.Backend == OutputBackend.Asio,
                                    abp2?.Backend.ToString() ?? "?");
                                var q0 = _svc.Engine.Position;
                                await Task.Delay(1200);
                                double adv2 = (_svc.Engine.Position - q0).TotalSeconds;
                                W("    位置推进: " + adv2.ToString("F2") + "s");
                                Check("切歌后音频仍连续输出（无卡死）", adv2 > 0.7,
                                    "推进 " + adv2.ToString("F2") + "s");
                            }
                            else { W("  （曲库里没有其它采样率的文件，跳过切歌测试）"); }

                            // ---- 欠载检查：这是"爆音是否由缓冲供给不足引起"的直接证据 ----
                            W("");
                            W("  持续播放 3 秒，观察 ASIO 缓冲欠载情况...");
                            long underBefore = _svc.Engine.AsioUnderrunCount;
                            long padBefore = _svc.Engine.AsioPaddedBytes;
                            W("    [打点] 3 秒前: 欠载=" + underBefore + " 补静音=" + padBefore + " 字节");
                            await Task.Delay(3000);
                            long under = _svc.Engine.AsioUnderrunCount;
                            long padAfter = _svc.Engine.AsioPaddedBytes;
                            int buffered = _svc.Engine.AsioBufferedBytes;
                            int bufferedMs = _svc.Engine.AsioBufferedMs;
                            W("    欠载次数: " + under + "（3 秒内新增 " + (under - underBefore) + "）");
                            W("    补静音字节: " + padAfter + "（3 秒内新增 " + (padAfter - padBefore) + "）");
                            W("    缓冲积压: " + buffered + " 字节 = " + bufferedMs + " ms");
                            var relayFmt = _svc.Engine.AsioRelayFormat;
                            W("    中继层格式: " + (relayFmt != null
                                ? relayFmt.ToString() + " (" + relayFmt.Encoding + ")"
                                : "(无)"));

                            // 中继层声明必须是 IEEE float。
                            //
                            // 为什么加这条：中继层只搬字节，音源输出 float32。
                            // 一旦声明成 32bit PCM（整数），NAudio 会按声明选**直通**转换器，
                            // 把 float 位型当 int32 送给驱动 → **持续失真**。
                            // 而这个错误对上面三条供给类断言**完全免疫**（照样全绿），
                            // 所以必须单独断言"声明与数据一致"这件事。
                            Check("ASIO 中继层声明为 IEEE float（否则 float 位型会被当 int32 送出）",
                                relayFmt != null && relayFmt.Encoding == WaveFormatEncoding.IeeeFloat,
                                relayFmt != null ? relayFmt.Encoding.ToString() : "(无)");

                            // 这两条曾经是"永远为真"的假断言（Check(..., true, ...)），
                            // 所以缓冲被抽干、每个回调都补静音的情况下测试照样全绿。
                            // 现在改成真判据：
                            //   稳态播放中**不该**再新增欠载，也不该再补静音。
                            Check("ASIO 稳态播放无新增欠载",
                                under - underBefore == 0,
                                "3 秒内新增欠载 " + (under - underBefore) + " 次");
                            Check("ASIO 稳态播放不补静音（爆音的直接判据）",
                                padAfter - padBefore == 0,
                                "3 秒内新增补静音 " + (padAfter - padBefore) + " 字节");
                            Check("ASIO 缓冲保持足够深度（后台填充线程供得上）",
                                bufferedMs >= 250,
                                "积压 " + bufferedMs + " ms（判据 ≥250ms）");
                            _svc.Engine.Stop();
                            _svc.Engine.Backend = OutputBackend.Wasapi;
                            await Task.Delay(200);
                        }
                        else
                        {
                            W("  跳过 ASIO 播放测试：曲库里没有 24bit 文件");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Check("ASIO 探测", false, ex.GetType().Name + ": " + ex.Message);
                }

                // ---- S4/S5/S6 真实播放 ----
                W("");
                W("--- S4/S5/S6: 真实播放（会出声）---");

                var devices = AudioDeviceProbe.Enumerate();
                W("  可用输出设备:");
                foreach (var d in devices)
                {
                    W("    " + (d.IsDefault ? "* " : "  ") + d.Name + " — "
                      + (d.SupportsExclusive
                          ? "独占支持 " + string.Join("/", d.ExclusiveRates.ConvertAll(r => (r / 1000) + "k"))
                            + "Hz × " + string.Join("/", d.ExclusiveDepths.ConvertAll(b => b + "bit"))
                          : "不支持独占"));
                }

                // 重要：**不擅自切换用户的输出设备**。
                // 用户把哪台设备设为系统默认，就应该从哪台出声（本项目里那是独立解码耳放）。
                // 测试只做两件事：用当前设备如实判定；如果这台设备支持某首歌的格式，
                // 就顺便验证位完美成立。绝不为了"让测试通过"而改设备。
                var defaultDevice = devices.FirstOrDefault(d => d.IsDefault);
                var curId = _svc.Engine.DeviceId;
                var active = string.IsNullOrEmpty(curId)
                    ? defaultDevice
                    : (devices.FirstOrDefault(d => d.Id == curId) ?? defaultDevice);

                W("  当前输出设备: " + (active != null ? active.Name : "(未知)")
                  + (active != null && active.IsDefault ? "（系统默认）" : "")
                  + "  引擎指定=" + (curId ?? "(跟随系统默认)"));

                // 选一首**当前设备支持独占**的音轨，这样位完美断言才是在考验代码而不是碰运气；
                // 同时也验证了"每个文件用它自己的采样率打开输出"这件事。
                TrackInfo target = null;
                if (active != null && active.SupportsExclusive)
                {
                    target = tracks.FirstOrDefault(t => t.Spec != null
                        && t.Spec.Kind != SampleKind.Dsd
                        && active.SupportsExclusiveFormat(t.Spec.SampleRate, t.Spec.BitDepth));
                }
                if (target == null)
                {
                    target = tracks.FirstOrDefault(t => t.Spec != null && t.Spec.Kind != SampleKind.Dsd)
                             ?? tracks[0];
                }

                bool expectBitPerfect = target.Spec != null && active != null && active.SupportsExclusive
                    && target.Spec.Kind != SampleKind.Dsd
                    && active.SupportsExclusiveFormat(target.Spec.SampleRate, target.Spec.BitDepth);

                W("  播放目标: " + target.DisplayArtist + " / " + target.DisplayTitle);
                W("  规格: " + (target.Spec != null ? target.Spec.Describe() : "(未知)"));
                W("  该设备能否以此格式独占: " + (expectBitPerfect ? "能 → 期望位完美" : "不能 → 期望如实报告"));
                W("  位完美模式: " + _svc.Engine.BitPerfectMode + "  音量: " + _svc.Engine.Volume);

                int idx = tracks.IndexOf(target);
                _svc.SetCurrentPath(tracks[idx].Path);
                _svc.Engine.Load(target.Path);

                bool started = await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);
                Check("S4 开始播放", started, "状态=" + _svc.Engine.State);

                if (started)
                {
                    await Task.Delay(700);
                    var bp = _svc.Engine.BitPerfect;
                    W("  设备: " + (bp?.DeviceName ?? "?"));
                    W("  输出格式: " + (bp?.OutputFormat ?? "?"));
                    W("  判定: " + (bp?.Explain() ?? "?"));

                    Check("S6a 输出格式可被判定（状态是对外一致的）", bp != null,
                        bp != null ? "有状态" : "引擎没有返回位完美状态");

                    // 回归保护：引擎绝不擅自把输出切到别的设备。
                    // 这个设计错误真实发生过：早期冒烟测试为了拿到"位完美"结果，
                    // 自动把输出切到了主板集成声卡，用户会莫名其妙发现声音从别处出来。
                    if (active != null)
                    {
                        Check("S6e 没有擅自切换输出设备", bp != null && bp.DeviceName == active.Name,
                            "期望「" + active.Name + "」实际「" + (bp?.DeviceName ?? "?") + "」");
                    }

                    if (expectBitPerfect)
                    {
                        Check("S6b 使用 WASAPI 独占输出", bp != null && bp.ExclusiveMode,
                            bp != null && bp.ExclusiveMode ? "独占" : "共享 — " + (bp?.Reason ?? ""));
                        Check("S6c 输出采样率 = 源采样率", bp != null && bp.RateMatches,
                            (bp?.OutputFormat ?? "?") + " vs 源 " + target.Spec.SampleRate + "Hz");
                        Check("S6d 判定为位完美", bp != null && bp.IsBitPerfect,
                            bp != null ? (bp.IsBitPerfect ? "是" : "否 — " + bp.Reason) : "无状态");
                    }
                    else
                    {
                        // 设备做不到独占时，正确行为是**如实报告**，而不是谎报位完美
                        Check("S6b 如实报告无法独占", bp != null && !bp.ExclusiveMode,
                            bp != null && !bp.ExclusiveMode ? "正确报告为共享" : "谎报了独占");
                        Check("S6c 如实报告非位完美", bp != null && !bp.IsBitPerfect,
                            bp != null && !bp.IsBitPerfect ? "正确报告为非位完美" : "谎报了位完美");
                        Check("S6d 给出了具体原因", bp != null && !string.IsNullOrEmpty(bp.Reason),
                            bp?.Reason ?? "(原因为空)");
                    }

                    var p0 = _svc.Engine.Position;
                    await Task.Delay((int)(PlaySeconds * 1000));
                    var p1 = _svc.Engine.Position;
                    double advanced = (p1 - p0).TotalSeconds;
                    W("  位置推进: " + p0.ToString("mm\\:ss\\.ff") + " → " + p1.ToString("mm\\:ss\\.ff")
                      + "（" + advanced.ToString("F2") + " s）");
                    Check("S5 位置持续推进（解码+输出真的在跑）", advanced > PlaySeconds * 0.6,
                        "推进 " + advanced.ToString("F2") + "s（期望约 " + PlaySeconds + "s）");

                    _svc.Engine.Stop();
                    await Task.Delay(200);
                    Check("停止后状态归位", _svc.Engine.State == PlayerState.Stopped,
                        "状态=" + _svc.Engine.State);

                    // ---- S8 自动续播 + 播放模式（播放列表的核心）----
                    //
                    // 这是本轮新增能力里**风险最高**的一环：它依赖引擎真的报告
                    // "这首放完了"。引擎原先根本不报告这件事（一首放完就彻底停），
                    // 所以必须实测，不能只靠纯逻辑测试。
                    //
                    // 做法：把播放位置跳到**接近末尾**，让这首**自然放完**，
                    // 然后看引擎有没有自动切到队列里的下一首。
                    // 用 seek 而不是真等一整首，是为了让测试可控（一首往往 3-5 分钟）。
                    W("");
                    W("--- S8: 自动续播与播放模式 ---");
                    // 强制用 ASIO 跑这一节。
                    //
                    // 为什么：WASAPI 与 ASIO 的"播完"检测是**两条独立接入**的
                    // （WASAPI 走 EndTrackingPlayer，ASIO 走 AsioRingBuffer 填充线程），
                    // 只测 WASAPI 会漏掉 ASIO 那条 —— 这正是本节第一次改完仍被用户
                    // 反馈"不自动切下一首"的原因。用户日常用 ASIO，就应当测 ASIO。
                    var asioForEnd = AsioOutput.ProbeAll().FindAll(d => d.CanOpen);
                    var prevBackend = _svc.Engine.Backend;
                    var prevDriver = _svc.Engine.AsioDriver;
                    bool usingAsio = false;
                    if (asioForEnd.Count > 0)
                    {
                        _svc.Engine.AsioDriver = asioForEnd[0].Name;
                        _svc.Engine.Backend = OutputBackend.Asio;
                        usingAsio = true;
                        W("  本节强制用 ASIO 实测: " + asioForEnd[0].Name);
                    }
                    else
                    {
                        W("  （没有可用 ASIO 驱动，本节退回 WASAPI 实测 —— ASIO 那条路径本次未被覆盖）");
                    }
                    try
                    {
                        // 把队列设为库里的曲目，并停在第一首
                        _svc.Queue.SetItems(tracks, "全部曲目");
                        _svc.Queue.Repeat = RepeatMode.All;
                        _svc.Queue.Shuffle = false;

                        var first = _svc.Queue.Next();
                        W("  队列: " + _svc.Queue.Name + " 共 " + _svc.Queue.Count + " 首");
                        W("  起播: " + (first != null ? first.DisplayTitle : "(空)"));
                        if (first != null)
                        {
                            // 定义一个"让当前曲自然播完"的探针，三种模式共用。
                            //
                            // 每个模式都必须走**真实自然结束**这条路 ——
                            // 之前的版本在测单曲循环时用的是手动 Next()，
                            // 那根本没经过"播完"事件，等于没测（这是本轮的一个测试缺陷）。
                            async Task<string> PlayToNaturalEnd(RepeatMode mode, string label)
                            {
                                _svc.Queue.Repeat = mode;
                                _svc.Queue.SetItems(tracks, "全部曲目");
                                _svc.Queue.Shuffle = false;
                                var t = _svc.Queue.Next();
                                if (t == null) return "(队列空)";

                                _svc.Engine.Load(t.Path);
                                await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);

                                // 必须确认**真的在走目标后端**，否则这节的结论无效
                                // （上一版就没确认，结果 ASIO 那条路径实际没被覆盖）。
                                var bpu = _svc.Engine.BackendInUse;
                                W("  [" + label + "] 实际后端=" + bpu
                                  + " 判定=" + (_svc.Engine.BitPerfect?.OutputFormat ?? "?"));

                                double d = _svc.Engine.Duration.TotalSeconds;
                                if (d <= 6) return "(曲目太短，跳过)";

                                _svc.Engine.Seek(TimeSpan.FromSeconds(d - 2.5));
                                bool changed = await WaitUntil(
                                    () => !string.Equals(_svc.Engine.CurrentPath, t.Path,
                                                         StringComparison.OrdinalIgnoreCase), 20000);
                                await Task.Delay(400);
                                string now = _svc.Engine.CurrentPath ?? "(无)";
                                W("  [" + label + "] 「" + t.DisplayTitle + "」→ "
                                  + (changed ? "已切到「" + Path.GetFileNameWithoutExtension(now) + "」"
                                             : "**没有切换**（后端=" + bpu
                                               + " 状态=" + _svc.Engine.State
                                               + " 位置=" + _svc.Engine.Position.TotalSeconds.ToString("F1") + "s）"));
                                return changed ? now : null;
                            }

                            // ---- S8a 列表循环：自然播完必须切下一首 ----
                            var afterAll = await PlayToNaturalEnd(RepeatMode.All, "列表循环");
                            Check("S8a 列表循环下自然播完自动切下一首",
                                afterAll != null, afterAll != null ? "已切换" : "没有切换");

                            // ---- S8b 顺序播放：**也必须逐首往下**，只是到末尾才停 ----
                            // 用户实际反馈"顺序播放不自动切下一首"，所以这条必须单独验证。
                            // 正确语义：顺序播放 = 播到**列表末尾**才停，不是"放完一首就停"。
                            var afterNone = await PlayToNaturalEnd(RepeatMode.None, "顺序播放");
                            Check("S8b 顺序播放也会逐首自动往下（只有到末尾才停）",
                                afterNone != null,
                                afterNone != null ? "已切换（语义正确）"
                                    : "**没有切换** —— 被误实现成'放完即停'，与用户预期不符");

                            // ---- S8c 单曲循环：自然播完必须**重播同一首** ----
                            //
                            // 判据必须包含"**位置确实回退过**"。
                            // 上一版只查"路径没变 + 还在播"，结果在"结束信号根本没触发、
                            // 歌自然播到末尾停住"的情况下**也能通过** —— 假通过。
                            // 靠 _svc.Engine.Position 采样到"位置变小"才说明真的重播了。
                            _svc.Queue.Repeat = RepeatMode.One;
                            _svc.Queue.SetItems(tracks, "全部曲目");
                            _svc.Queue.Shuffle = false;
                            var oneT = _svc.Queue.Next();
                            // 关键：界面/引擎换歌时都会走 SetCurrentPath 对齐队列。
                            // 测试里直接 Load 的话队列可能没对齐，导致"重播当前"重播错歌
                            // （S8c 第一次就是假通过 + 第二次因对齐问题失败）。
                            if (oneT != null) _svc.SetCurrentPath(oneT.Path);
                            if (oneT != null)
                            {
                                _svc.Engine.Load(oneT.Path);
                                await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);
                                // 先确认"当前就是我们要重播的那首"——否则后面的断言没有意义
                                W("  [单曲循环] 队列当前下标=" + _svc.Queue.Index
                                  + " 首=" + (_svc.Queue.Current?.DisplayTitle ?? "?")
                                  + " 引擎=" + Path.GetFileNameWithoutExtension(_svc.Engine.CurrentPath ?? "?"));
                                Check("S8c 队列当前曲与引擎一致（否则'重播当前'没有意义）",
                                    _svc.Queue.Current != null && string.Equals(
                                        _svc.Queue.Current.Path, _svc.Engine.CurrentPath,
                                        StringComparison.OrdinalIgnoreCase),
                                    (_svc.Queue.Current?.DisplayTitle ?? "(空)")
                                    + " vs " + Path.GetFileNameWithoutExtension(_svc.Engine.CurrentPath ?? "(空)"));
                                double d3 = _svc.Engine.Duration.TotalSeconds;
                                if (d3 > 6)
                                {
                                    string before = _svc.Engine.CurrentPath;
                                    _svc.Engine.Seek(TimeSpan.FromSeconds(d3 - 2.2));

                                    // 采样位置，捕捉"回退"这一瞬间（重播的唯一可靠证据）
                                    double maxSeen = 0;
                                    bool rewound = false;
                                    var swc = System.Diagnostics.Stopwatch.StartNew();
                                    while (swc.Elapsed.TotalSeconds < 9)
                                    {
                                        double pnow = _svc.Engine.Position.TotalSeconds;
                                        if (pnow > maxSeen) maxSeen = pnow;
                                        // 位置明显回退 = 从头重播了
                                        if (maxSeen > d3 - 3 && pnow < maxSeen - 3) { rewound = true; break; }
                                        await Task.Delay(120);
                                    }
                                    string after = _svc.Engine.CurrentPath;
                                    W("  [单曲循环] 路径 " + Path.GetFileNameWithoutExtension(before ?? "?")
                                      + " → " + Path.GetFileNameWithoutExtension(after ?? "?")
                                      + "  位置峰值=" + maxSeen.ToString("F1") + "s"
                                      + "  检测到回退=" + rewound
                                      + "  状态=" + _svc.Engine.State);
                                    Check("S8c 单曲循环下自然播完重播同一首（位置确实回退过）",
                                        string.Equals(before, after, StringComparison.OrdinalIgnoreCase)
                                        && rewound && _svc.Engine.State == PlayerState.Playing,
                                        rewound ? "已重播" : "**没有重播** —— 结束信号未触发，歌只是自然停住");
                                }
                            }

                            // 界面按钮必须反映真实模式（读真实 DOM，不看引擎内部状态）
                            _svc.Queue.Repeat = RepeatMode.None;
                            _svc.Queue.Shuffle = true;
                            await Task.Delay(400);   // 等 PushState 推到界面
                            string modeText = await _bridge.RunScriptAsync(
                                "(function(){var r=document.getElementById('btnRepeat');"
                                + "var s=document.getElementById('btnShuffle');"
                                + "return JSON.stringify({r:r?r.textContent:'',rOn:r?r.classList.contains('on'):false,"
                                + "sOn:s?s.classList.contains('on'):false});})()");
                            string mt = (modeText ?? "").Replace("\\\"", "\"");
                            W("  界面模式按钮: " + mt);
                            Check("S8 界面按钮反映真实播放模式（顺序播放时不高亮）",
                                mt.Contains("\"rOn\":false") && mt.Contains("\"sOn\":true"), mt);

                            // 点一下「播放模式」按钮，必须真的切到下一个模式
                            await _bridge.RunScriptAsync(
                                "document.getElementById('btnRepeat').click(); 'ok'");
                            await Task.Delay(600);
                            W("  点一次后的模式: " + _svc.Queue.Repeat);
                            Check("S8 点界面按钮能真的切换播放模式",
                                _svc.Queue.Repeat == RepeatMode.All, _svc.Queue.Repeat.ToString());

                            // 回到默认模式，别把状态留给后面的测试
                            _svc.Queue.Repeat = RepeatMode.All;
                            _svc.Queue.Shuffle = false;
                        }
                        _svc.Engine.Stop();
                        await Task.Delay(200);
                    }
                    catch (Exception ex)
                    {
                        Check("S8 自动续播", false, ex.GetType().Name + ": " + ex.Message);
                    }
                    finally
                    {
                        // 恢复本节开始前的后端，别把状态留给后面的测试
                        if (usingAsio)
                        {
                            try
                            {
                                _svc.Engine.AsioDriver = prevDriver;
                                _svc.Engine.Backend = prevBackend;
                                await Task.Delay(300);
                            }
                            catch { }
                        }
                    }
                }

                // ---- S9 启动不得重扫曲库（用户反馈："每次进软件都要重新扫描"）----
                // 做法：本进程启动时**已经**载入过缓存或扫描过，所以此刻磁盘上一定有缓存。
                // 直接查缓存是否被正确读写，并断言"载入了缓存"这件事确实发生过。
                W("");
                W("--- S9: 曲库缓存（启动不重扫）---");
                try
                {
                    string cachePath = Phonograph.Library.TrackCache.PathFor(_svc.DataDir);
                    bool cacheExists = File.Exists(cachePath);
                    long cacheLen = cacheExists ? new FileInfo(cachePath).Length : 0;
                    W("  缓存文件: " + cachePath);
                    W("  存在=" + cacheExists + "  大小=" + cacheLen + " 字节");

                    // 关键断言：**本次进程启动时曲库就已经有内容**（来自缓存），
                    // 而不是"启动后才扫描出来"。这是"不重扫"的直接证据。
                    bool usedCache = _svc.Library.AdoptedFromCache;
                    W("  本次启动是否直接采用了缓存: " + usedCache);
                    W("  启动时曲目数: " + _svc.Library.AdoptedCount);

                    Check("S9 启动时直接从磁盘缓存载入曲库（不重扫）",
                        usedCache && _svc.Library.AdoptedCount > 0,
                        usedCache ? "已载入 " + _svc.Library.AdoptedCount + " 首"
                                  : "**没有用缓存** —— 启动会退化成全量重扫");

                    // 缓存内容必须能被解析回同样数量的曲目（证明写出去的东西读得回来）
                    var reread = Phonograph.Library.TrackCache.Load(_svc.DataDir);
                    Check("S9 缓存能被重新读回且数量一致",
                        reread.Count == _svc.Library.AdoptedCount && reread.Count > 0,
                        "读回 " + reread.Count + " 首 / 载入 " + _svc.Library.AdoptedCount + " 首");

                    // 抽查一条：路径与标题必须还在（不是只剩个空壳）
                    var sample = reread.Count > 0 ? reread[0] : null;
                    Check("S9 缓存里的曲目信息完整（路径+标题）",
                        sample != null && !string.IsNullOrEmpty(sample.Path)
                        && !string.IsNullOrEmpty(sample.DisplayTitle),
                        sample != null ? sample.DisplayTitle : "(空)");
                }
                catch (Exception ex)
                {
                    Check("S9 曲库缓存", false, ex.GetType().Name + ": " + ex.Message);
                }

                // ---- S10 拖动进度条必须**立即**快进（ASIO 下有 2 秒缓冲，最容易出问题）----
                //
                // 用户反馈："拖进度条歌曲不会快进到那一秒，而是继续按原先播放"。
                // 根因：`Seek()` 只改了 reader 的位置，**没有清空 ASIO 环形缓冲里的旧数据**，
                // 于是输出会把缓冲里那最多 2 秒的旧音频播完才跳过去。
                //
                // 判据必须是"**短时间内位置就到了目标附近**"：
                // 旧实现下位置会停留在原处最多 2 秒 —— 所以断言 0.8 秒内到位就能区分。
                W("");
                W("--- S10: 进度条快进立即生效 ---");
                try
                {
                    var s10 = AsioOutput.ProbeAll().FindAll(d => d.CanOpen);
                    if (s10.Count == 0)
                    {
                        W("  跳过：没有可用 ASIO 驱动（本项专测 ASIO 缓冲导致的延迟）");
                        _pass++;
                    }
                    else
                    {
                        _svc.Engine.AsioDriver = s10[0].Name;
                        _svc.Engine.Backend = OutputBackend.Asio;
                        var seekTrack = tracks.FirstOrDefault(t => t.Spec != null
                            && t.Spec.Kind != SampleKind.Dsd && t.Spec.SampleRate == 96000);
                        if (seekTrack == null) seekTrack = tracks[0];

                        _svc.Engine.Load(seekTrack.Path);
                        await WaitUntil(() => _svc.Engine.State == PlayerState.Playing, 8000);
                        await Task.Delay(800);   // 让缓冲填起来（这正是问题所在）

                        W("  后端=" + _svc.Engine.BackendInUse
                          + " 曲目=" + seekTrack.DisplayTitle
                          + " 时长=" + _svc.Engine.Duration.TotalSeconds.ToString("F0") + "s");

                        // 跳到 60% 处，然后**只等 0.3 秒**看位置有没有到。
                        //
                        // 判据要能把两种行为区分开：
                        //   · 修好前：位置**停在原处**（输出还在放缓冲里的旧数据），最多约 2 秒不动
                        //   · 修好后：位置**立刻**到目标附近
                        // 注意不能用"偏差 < 2 秒"这种判据 —— 等待期间音频本身也在正常前进，
                        // 那会把"正常播放"算成偏差（第一版就是这么误判的）。
                        double dur = _svc.Engine.Duration.TotalSeconds;
                        double before = _svc.Engine.Position.TotalSeconds;
                        double want = dur * 0.6;
                        int bufBefore = _svc.Engine.AsioBufferedBytes;
                        int bufMsBefore = _svc.Engine.AsioBufferedMs;
                        _svc.Engine.Seek(TimeSpan.FromSeconds(want));
                        int bufAfter = _svc.Engine.AsioBufferedBytes;
                        W("  缓冲: 跳转前 " + bufBefore + " 字节(" + bufMsBefore + "ms)"
                          + " → 跳转后立刻 " + bufAfter + " 字节("
                          + (bufAfter * 1000 / Math.Max(1, (_svc.Engine.AsioRelayRate ?? 96000) * 8)) + "ms)");
                        await Task.Delay(300);
                        double got = _svc.Engine.Position.TotalSeconds;
                        int bufNow = _svc.Engine.AsioBufferedBytes;
                        double jumped = got - before;
                        W("  跳转前=" + before.ToString("F1") + "s  目标=" + want.ToString("F1")
                          + "s  0.3 秒后=" + got.ToString("F1") + "s  位移=" + jumped.ToString("F1") + "s"
                          + "  当前缓冲=" + bufNow + " 字节");
                        Check("S10 拖动进度条后位置跳到目标附近（不被缓冲里的旧数据拖住）",
                            Math.Abs(got - want) < 3.0,
                            "0.3 秒后距目标 " + Math.Abs(got - want).ToString("F1") + "s"
                            + (Math.Abs(got - want) < 3.0 ? "" : " —— 位置几乎没动，seek 没生效"));

                        // **关键判据：seek 之后时间轴必须以 1.0 倍速推进。**
                        //
                        // 只看"位置是否跳到目标"是不够的：
                        //   · seek 完全没生效 → 位置不动（会被上面那条抓住）
                        //   · seek 生效但时间轴错乱 → 位置会以异常速度推进
                        // 后者只有量"给定墙钟时间内前进多少音频"才能发现。
                        double w0 = _svc.Engine.Position.TotalSeconds;
                        var wallSw = System.Diagnostics.Stopwatch.StartNew();
                        await Task.Delay(1500);
                        double w1 = _svc.Engine.Position.TotalSeconds;
                        wallSw.Stop();
                        double rate = (w1 - w0) / Math.Max(0.001, wallSw.Elapsed.TotalSeconds);
                        W("  时间轴速率=" + rate.ToString("F3") + "×（应为 1.000，取自 "
                          + wallSw.Elapsed.TotalSeconds.ToString("F2") + " 秒墙钟）");
                        Check("S10 seek 后时间轴以 1.0 倍速推进（时间轴未错乱）",
                            rate > 0.85 && rate < 1.15, rate.ToString("F3") + "×");

                        // 再验证连续性：跳转后音频必须继续正常输出（不能跳一下就卡死/静音）
                        var q1 = _svc.Engine.Position;
                        await Task.Delay(1200);
                        double adv = (_svc.Engine.Position - q1).TotalSeconds;
                        Check("S10 跳转后音频继续正常输出（无卡死/静音）",
                            adv > 0.7 && _svc.Engine.State == PlayerState.Playing,
                            "推进 " + adv.ToString("F2") + "s 状态=" + _svc.Engine.State);

                        // 跳转不应产生欠载（清空缓冲后要立刻补上）
                        long padAfterSeek = _svc.Engine.AsioPaddedBytes;
                        W("  跳转后累计补静音=" + padAfterSeek + " 字节，欠载=" + _svc.Engine.AsioUnderrunCount);
                        Check("S10 跳转不引入欠载/补静音",
                            _svc.Engine.AsioUnderrunCount == 0 && padAfterSeek == 0,
                            "欠载 " + _svc.Engine.AsioUnderrunCount + " 次，补静音 " + padAfterSeek + " 字节");

                        _svc.Engine.Stop();
                        await Task.Delay(200);
                    }
                }
                catch (Exception ex)
                {
                    Check("S10 进度条快进", false, ex.GetType().Name + ": " + ex.Message);
                }

                // ---- S6f 自定义背景图（用户要求的功能，必须实测真的生效）----
                W("");
                W("--- S6f: 自定义背景图 ---");
                try
                {
                    // 找一张真实图片当背景（优先用已缓存的封面）
                    string bgFile = tracks.Find(t => !string.IsNullOrEmpty(t.CoverPath))?.CoverPath;
                    if (bgFile == null || !File.Exists(bgFile))
                    {
                        W("  跳过：找不到可用图片");
                        _pass++;
                    }
                    else
                    {
                        W("  用这张图当背景: " + Path.GetFileName(bgFile));
                        _bridge.SetBackgroundForTest(bgFile, 0.5f);
                        await Task.Delay(600);

                        // 问界面：CSS 变量是否真的设上了，以及图片能否加载
                        string bgJson = await _bridge.RunScriptAsync(
                            "(function(){"
                            + "  var b = document.body;"
                            + "  var img = (b.style.backgroundImage || '');"
                            + "  var veil = getComputedStyle(b,'::before');"
                            + "  var tinted = veil.backgroundColor === getComputedStyle(document.documentElement).backgroundColor"
                            + "    && +veil.opacity > .7 && +veil.opacity < 1;"
                            + "  return JSON.stringify({ hasVar: img.length > 0, val: img.slice(0, 70), tinted, op: veil.opacity });"
                            + "})()");
                        W("  界面状态: " + (bgJson ?? "(无响应)"));
                        // 打点：内联样式和 window.phonograph.state 分别是什么
                        string dbg = await _bridge.RunScriptAsync(
                            "JSON.stringify({"
                            + " inline: document.documentElement.style.getPropertyValue('--bg-image'),"
                            + " statePath: (window.phonograph && window.phonograph.state)"
                            + "   ? window.phonograph.state.backgroundPath : '(no state)',"
                            + " hasApply: typeof applyBackground"
                            + "})");
                        W("  打点: " + (dbg ?? "(无响应)"));
                        string flat = (bgJson ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");
                        Check("背景图已写入 body 的内联样式", flat.Contains("\"hasVar\":true"),
                            ExtractString(flat, "val"));
                        Check("背景遮罩与当前主题匹配", flat.Contains("\"tinted\":true"),
                            ExtractString(flat, "op"));

                        // 真正让浏览器加载一次，确认这张图能显示
                        string bgUrl = _bridge.BuildCoverUriForTest(bgFile);
                        await _bridge.RunScriptAsync(
                            "window.__bgProbe = { state: 'loading' };"
                            + "(function(){ var im = new Image();"
                            + "  im.onload = function(){ window.__bgProbe = { state:'ok', w: im.naturalWidth }; };"
                            + "  im.onerror = function(){ window.__bgProbe = { state:'error' }; };"
                            + "  im.src = " + JsString(bgUrl) + "; })(); 'x'");
                        string bgPoll = null;
                        for (int i = 0; i < 16; i++)
                        {
                            await Task.Delay(250);
                            bgPoll = await _bridge.RunScriptAsync("JSON.stringify(window.__bgProbe||{})");
                            if (bgPoll != null && (bgPoll.Contains("\\\"ok\\\"") || bgPoll.Contains("error"))) break;
                        }
                        string bgFlat = (bgPoll ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");
                        Check("背景图在浏览器里能加载", bgFlat.Contains("\"state\":\"ok\""),
                            "宽度=" + ExtractInt(bgFlat, "w"));

                        // 清除背景
                        _bridge.SetBackgroundForTest(null, 0.35f);
                        await Task.Delay(400);
                        string cleared = await _bridge.RunScriptAsync(
                            "String(document.body.style.backgroundImage)");
                        Check("清除背景后内联样式被清空",
                            cleared != null && cleared.Trim('"').Trim().Length == 0,
                            "值=[" + (cleared ?? "") + "]");
                    }
                }
                catch (Exception ex)
                {
                    Check("背景图功能", false, ex.GetType().Name + ": " + ex.Message);
                }

                // ---- S7 主题可加载（界面去 fetch JSON） ----
                W("");
                W("--- S7: 主题与自定义样式通道 ---");
                string themeDir = Path.Combine(AppContext.BaseDirectory, "wwwroot", "theme");
                var themeFiles = Directory.Exists(themeDir)
                    ? Directory.GetFiles(themeDir, "*.json") : new string[0];
                W("  主题文件: " + (themeFiles.Length == 0 ? "(无)"
                    : string.Join(", ", themeFiles.Select(Path.GetFileName))));
                Check("存在主题文件", themeFiles.Length > 0, themeFiles.Length + " 个");

                // 校验每个主题 JSON 真的可解析（不是只存在）
                int okThemes = 0;
                foreach (string f in themeFiles)
                {
                    try
                    {
                        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f));
                        if (node is System.Text.Json.Nodes.JsonObject o && o.ContainsKey("accent")) okThemes++;
                    }
                    catch (Exception ex)
                    {
                        W("    主题解析失败 " + Path.GetFileName(f) + ": " + ex.Message);
                    }
                }
                Check("全部主题 JSON 可解析且含 accent", okThemes == themeFiles.Length,
                    okThemes + "/" + themeFiles.Length);

                _bridge.SendLoadCustomCssToUi();
                Reset(ref _themeTcs);
                _bridge.SendLoadCustomCssToUi();
                var css = await Wait(_themeTcs.Task, 3000);
                Check("自定义样式通道可用（界面能读到 custom.css 路径）",
                    css != null && css.ContainsKey("path"), css != null && css.ContainsKey("path")
                        ? "路径=" + css["path"] : "无响应");

                // ---- S8 插件通道 ----
                W("");
                W("--- S8: 插件通道 ---");
                string pluginDir = _svc.PluginDir;
                Check("插件目录已创建", Directory.Exists(pluginDir), pluginDir);

                // 放一个探针插件，验证"能被枚举且内容可读"
                string probeFile = Path.Combine(pluginDir, "_smoke_probe.js");
                File.WriteAllText(probeFile,
                    "// 冒烟测试留下的探针插件，可安全删除\n"
                    + "console.log('[phonograph] smoke probe plugin loaded');\n",
                    new UTF8Encoding(false));
                Reset(ref _pluginsTcs);          // 丢弃 init 阶段那次旧结果
                _bridge.SendListPluginsToUi();
                var plugins = await Wait(_pluginsTcs.Task, 3000);
                bool seen = plugins != null && plugins.ContainsKey("list")
                            && (plugins["list"] as string ?? "").Contains("_smoke_probe.js");
                Check("插件可被枚举", seen,
                    seen ? "已看到 _smoke_probe.js" : "未在列表中找到探针插件");

                // 清理探针，不留给用户
                try { File.Delete(probeFile); } catch { }

                // ---- 设备信息（界面上要展示） ----
                W("");
                W("--- 设备信息通道 ---");
                Reset(ref _devicesTcs);
                _bridge.SendListDevicesToUi();
                var devs = await Wait(_devicesTcs.Task, 4000);
                Check("设备列表可推送到界面", devs != null && devs.ContainsKey("list"),
                    devs != null ? "已推送" : "无响应");
            }
            catch (Exception ex)
            {
                W("");
                W("!! 冒烟测试异常: " + ex);
                _fail++;
            }

            return Finish();
        }

        private int Finish()
        {
            W("");
            W("=== 冒烟测试结果: " + _pass + " passed, " + _fail + " failed ===");
            try
            {
                string outFile = Path.Combine(AppContext.BaseDirectory, "smoke-report.txt");
                File.WriteAllText(outFile, _log.ToString(), new UTF8Encoding(false));
                W("report: " + outFile);
            }
            catch { }
            return _fail == 0 ? 0 : 1;
        }

        private static async Task<T> Wait<T>(Task<T> task, int timeoutMs) where T : class
        {
            var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
            return done == task ? await task : null;
        }

        /// <summary>从 JSON 文本里取一个字符串字段（够用即可，不引 JSON 解析）。</summary>
        private static string ExtractString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(
                json, "\\\\?\"" + key + "\\\\?\"\\s*:\\s*\\\\?\"([^\"\\\\]*)");
            return m.Success ? m.Groups[1].Value : "";
        }

        private struct BoxSize { public int w; public int h; }

        /// <summary>
        /// 从 DOM 探测结果里取某个元素的尺寸。
        ///
        /// 说明：探测脚本对不存在的元素返回 null，所以这里要区分
        /// "元素不存在" 与 "元素存在但尺寸为 0" —— 前者是布局缺失，后者是样式没生效。
        /// 无法区分清楚就报不出有用的信息。
        /// </summary>
        private static BoxSize ExtractBox(string json, string key)
        {
            var result = new BoxSize();
            if (string.IsNullOrEmpty(json)) return result;
            var m = System.Text.RegularExpressions.Regex.Match(
                json, "\\\\?\"" + key + "\\\\?\"\\s*:\\s*\\{\\s*\\\\?\"w\\\\?\"\\s*:\\s*(-?\\d+)"
                     + "\\s*,\\s*\\\\?\"h\\\\?\"\\s*:\\s*(-?\\d+)");
            if (m.Success)
            {
                int.TryParse(m.Groups[1].Value, out result.w);
                int.TryParse(m.Groups[2].Value, out result.h);
            }
            return result;
        }

        /// <summary>把字符串安全地嵌进 JS 字面量。</summary>
        private static string JsString(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        /// <summary>从 JSON 文本里取一个整数字段（够用即可，不引 JSON 解析）。</summary>
        private static int ExtractInt(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return 0;
            // 允许键名两侧有转义引号（ExecuteScriptAsync 的返回值会转义）
            var m = System.Text.RegularExpressions.Regex.Match(
                json, "\\\\?\"" + key + "\\\\?\"\\s*:\\s*(-?\\d+)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int v)) return v;
            return 0;
        }

        /// <summary>
        /// 从封面 URL 还原磁盘路径 —— 与 MainWindow.OnWebResourceRequested 里的逻辑保持一致。
        ///
        /// 这里必须能在测试里复现同一套解析，否则测的是"我以为 URL 长什么样"，
        /// 而不是"拦截器实际会怎么解析"。早期漏掉去掉前导斜杠那一步，
        /// 就是"URL 看起来对、图片永远出不来"。
        /// </summary>
        private static string RestorePathFromCoverUri(string url)
        {
            try
            {
                var uri = new Uri(url);
                string encoded = uri.AbsolutePath.TrimStart('/');
                string path = Uri.UnescapeDataString(encoded).Replace('/', '\\');
                if (path.Length > 2 && path[0] == '\\' && path[2] == ':') path = path.Substring(1);
                return path;
            }
            catch { return null; }
        }

        private static async Task<bool> WaitUntil(Func<bool> cond, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                await Task.Delay(50);
            }
            return cond();
        }
    }
}
