// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Phonograph.Audio;

namespace Phonograph.App
{
    /// <summary>
    /// 界面截图：把 WebView2 渲染出的画面存成 PNG。
    ///
    /// 用法：Phonograph.exe --screenshot[=文件名.png] [--shot-delay=毫秒]
    ///   默认输出到程序目录下的 ui-screenshot.png。
    ///
    /// 实现要点：
    ///   · CapturePreviewAsync 接收的是 .NET Stream，直接给 MemoryStream 即可
    ///     （WebView2 会处理成 WinRT 流）。
    ///   · 截图前必须等界面稳定：导航完成 ≠ 渲染完成，
    ///     而且曲库是异步扫描后推送的，太早截图会拍到空列表。
    ///   · 截图时窗口必须在屏幕上真实可见，否则可能拍到空白。
    /// </summary>
    public static class UiScreenshot
    {
        /// <summary>
        /// 等待界面进入"有内容"的状态，然后截图。
        /// </summary>
        public static async Task<string> CaptureAsync(
            UiBridge bridge, string outputPath, int settleMs, Action<string> log,
            AppServices preview = null)
        {
            try
            {
                // 先请界面把数据铺开：请求初始状态 + 曲库
                bridge.SendInitToUi();
                await Task.Delay(600);
                bridge.PushLibrarySnapshot();
                await Task.Delay(300);

                // ---- 预览模式：真的播一首，让截图能反映"正在播放"的样子 ----
                // 目的：验证底栏（当前曲目、进度、位完美状态）在真实播放时是否正常。
                // 音量压到 0，避免自动测试出声。
                if (preview != null)
                {
                    try
                    {
                        preview.Engine.Volume = 0f;
                        var tracks = preview.Library.Tracks;
                        if (tracks.Count > 0)
                        {
                            // 优先挑一首有封面的，这样截图里能看到封面渲染
                            var pick = tracks.Find(t => !string.IsNullOrEmpty(t.CoverPath))
                                       ?? tracks[0];
                            int idx = tracks.IndexOf(pick);
                            preview.SetCurrentPath(tracks[idx].Path);
                            log("预览播放: " + pick.DisplayArtist + " / " + pick.DisplayTitle);

                            // 用界面自身的命令走一遍，等于顺便验证 playAt 通道
                            bridge.PlayAtForTest(idx);

                            for (int i = 0; i < 40 && preview.Engine.State != PlayerState.Playing; i++)
                            {
                                await Task.Delay(100);
                            }
                            // 往里跳一点，让进度条不停在 0:00
                            await Task.Delay(400);
                            try { preview.Engine.SeekFraction(0.42); } catch { }
                            await Task.Delay(600);
                        }
                    }
                    catch (Exception ex) { log("预览播放失败: " + ex.Message); }
                }

                // 轮询等待列表真的有行了再截图，避免拍到空列表
                int waited = 0;
                while (waited < 8000)
                {
                    string probe = await bridge.RunScriptAsync(
                        "String(document.querySelectorAll('.row').length)");
                    string n = (probe ?? "").Trim('"');
                    if (int.TryParse(n, out int rows) && rows > 0)
                    {
                        log("界面已渲染 " + rows + " 行曲目，准备截图");
                        break;
                    }
                    await Task.Delay(300);
                    waited += 300;
                }

                // ---- 封面诊断：前 20 行里有多少真的设了 src、多少真的加载出来了 ----
                // 截图里全是空方块，但要区分三种可能：
                //   a) 这些专辑本来就没封面（数据为空）
                //   b) 有 URL 但图片加载失败（拦截器/路径问题）
                //   c) 有 URL 但 CSS 尺寸为 0
                // 只有分开统计才能判断该修哪一层。
                string coverDiag = await bridge.RunScriptAsync(
                    "(function(){"
                    + "  var out = { rows:0, withSrc:0, loaded:0, broken:0, zeroSize:0, sample:'' };"
                    + "  var imgs = document.querySelectorAll('img.row-cover');"
                    + "  out.rows = document.querySelectorAll('.row').length;"
                    + "  for (var i = 0; i < Math.min(imgs.length, 20); i++) {"
                    + "    var im = imgs[i];"
                    + "    if (!im.getAttribute('src')) continue;"
                    + "    out.withSrc++;"
                    + "    if (!out.sample) out.sample = im.getAttribute('src').slice(0, 80);"
                    + "    if (im.naturalWidth > 0) out.loaded++;"
                    + "    else if (im.complete) out.broken++;"
                    + "    var r = im.getBoundingClientRect();"
                    + "    if (r.width < 5 || r.height < 5) out.zeroSize++;"
                    + "  }"
                    + "  out.totalCoverUrls = document.querySelectorAll('img.row-cover[src]').length;"
                    + "  return JSON.stringify(out);"
                    + "})()");
                log("封面诊断: " + (coverDiag ?? "(无响应)"));

                // ---- 背景图运行时真值探测 ----
                // 与其推理"为什么背景没显示"，不如把浏览器算出来的值直接打出来
                try
                {
                    string bgProbe = await bridge.RunScriptAsync(
                        "(function(){"
                        + " var root=document.documentElement;"
                        + " var cs=getComputedStyle(root);"
                        + " var b4=getComputedStyle(document.body,'::before');"
                        + " var b4img=b4.backgroundImage;"
                        + " var app=document.getElementById('app');"
                        + " var main=document.querySelector('.main');"
                        + " return JSON.stringify({"
                        + "   bodyBgImg: (document.body.style.backgroundImage||'').slice(0,70),"
                        + "   bodyBgColor: document.body.style.backgroundColor,"
                        + "   beforeImg: (b4img||'').slice(0,80),"
                        + "   beforeOpacity: b4.opacity,"
                        + "   appBg: getComputedStyle(app).backgroundColor,"
                        + "   mainBg: main ? getComputedStyle(main).backgroundColor : 'n/a',"
                        + "   contentBg: getComputedStyle(document.querySelector('.content')).backgroundColor"
                        + " }); })()");
                    log("背景探测: " + (bgProbe ?? "(无响应)"));

                    // 再问一层：界面实际收到的 init 数据里背景字段是什么？
                    string initProbe = await bridge.RunScriptAsync(
                        "JSON.stringify({"
                        + " ph: typeof window.phonograph,"
                        + " initBg: window.__lastInitBg || '(not captured)',"
                        + " bgEl: !!document.getElementById('bgPath')"
                        + "})");
                    log("init 探测: " + (initProbe ?? "(无响应)"));

                }
                catch (Exception ex) { log("背景探测失败: " + ex.Message); }

                // 再等一会儿让字体/封面/布局完全稳定
                await Task.Delay(Math.Max(200, settleMs));

                var web = bridge.WebView;
                if (web?.CoreWebView2 == null) return null;

                using (var ms = new MemoryStream())
                {
                    await web.CoreWebView2.CapturePreviewAsync(
                        CoreWebView2CapturePreviewImageFormat.Png, ms);
                    byte[] png = ms.ToArray();
                    if (png.Length == 0)
                    {
                        log("截图返回空数据（窗口可能不可见或尺寸为 0）");
                        return null;
                    }
                    File.WriteAllBytes(outputPath, png);
                    log("截图已保存: " + outputPath + "（" + png.Length + " 字节）");
                    return outputPath;
                }
            }
            catch (Exception ex)
            {
                log("截图失败: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }
    }
}
