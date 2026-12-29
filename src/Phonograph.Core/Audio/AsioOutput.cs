// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace Phonograph.Audio
{
    /// <summary>
    /// ASIO 输出后端。
    ///
    /// 此版本的播放进程为 x86，使用 32 位驱动注册。x64 分析进程不打开播放设备。
    /// 初始化成功本身不能证实硬件的实际输出位深。
    /// </summary>
    public static class AsioOutput
    {
        /// <summary>当前进程能不能用 ASIO（必须 32 位）。</summary>
        public static bool IsProcessArchitectureCompatible => !Environment.Is64BitProcess;

        /// <summary>枚举可用的 ASIO 驱动名。失败时返回空列表，不抛异常。</summary>
        public static List<string> EnumerateDrivers()
        {
            var list = new List<string>();
            try
            {
                foreach (string n in AsioOut.GetDriverNames())
                {
                    if (!string.IsNullOrEmpty(n)) list.Add(n);
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// 探测某个驱动的能力。
        ///
        /// **重要**：这里刻意**不调用 Init()**。
        /// 原因是踩过的坑：探测时 Init 一次、Dispose，随后真正播放时再新建实例 Init 一次，
        /// 结果第二次必然失败 —— ASIO 驱动不接受"同一个驱动被连续初始化两次"。
        /// 表现是"探测显示可用，但播放时静默回退到 WASAPI"。
        ///
        /// 可用性改为用**不需要 Init 的信息**判断：
        ///   DriverOutputChannelCount &gt; 0 且有受支持的采样率。
        /// 真正的验证交给实际播放（播放失败时引擎会如实回退并报告原因）。
        /// </summary>
        public static AsioDriverInfo Probe(string driverName)
        {
            var info = new AsioDriverInfo { Name = driverName };
            AsioOut asio = null;
            try
            {
                asio = new AsioOut(driverName);
                try { info.OutputChannels = asio.DriverOutputChannelCount; } catch { }
                try { info.InputChannels = asio.DriverInputChannelCount; } catch { }

                foreach (int r in new[] { 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000 })
                {
                    try { if (asio.IsSampleRateSupported(r)) info.SupportedRates.Add(r); } catch { }
                }

                info.Probed = true;
                // 不 Init，只用静态信息判断"看起来可用"
                info.CanOpen = info.OutputChannels > 0 && info.SupportedRates.Count > 0;
                if (!info.CanOpen && string.IsNullOrEmpty(info.Error))
                {
                    info.Error = info.OutputChannels <= 0
                        ? "驱动报告 0 个输出通道（硬件未连接或驱动未就绪）"
                        : "驱动没有报告任何可用采样率";
                }
            }
            catch (Exception ex)
            {
                info.CanOpen = false;
                info.Error = ex.GetType().Name + ": " + ex.Message;
                if (ex.Message.IndexOf("STAThread", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    info.Error += "（需要在 STA 线程上调用；WPF 主线程本身是 STA，控制台程序需 [STAThread]）";
                }
            }
            finally
            {
                try { asio?.Dispose(); } catch { }
            }
            return info;
        }

        /// <summary>枚举并逐个探测，返回全部驱动的可用性。</summary>
        public static List<AsioDriverInfo> ProbeAll()
        {
            var result = new List<AsioDriverInfo>();
            foreach (string name in EnumerateDrivers()) result.Add(Probe(name));
            return result;
        }

        /// <summary>
        /// 挑一个最可用的 ASIO 驱动：
        /// 优先能打开、且支持最多采样率的那个。
        /// </summary>
        public static AsioDriverInfo PickBest()
        {
            AsioDriverInfo best = null;
            foreach (var info in ProbeAll())
            {
                if (!info.CanOpen) continue;
                if (best == null
                    || info.SupportedRates.Count > best.SupportedRates.Count)
                {
                    best = info;
                }
            }
            return best;
        }
    }

    /// <summary>一个 ASIO 驱动的能力描述。</summary>
    public sealed class AsioDriverInfo
    {
        public string Name { get; set; }
        public int OutputChannels { get; set; }
        public int InputChannels { get; set; }
        public List<int> SupportedRates { get; set; } = new List<int>();

        /// <summary>
        /// 是否已经真正探测过。
        /// false = 只知道名字（枚举自注册表），能力未知。
        /// 之所以区分：启动时探测全部驱动会把它们搞进坏状态，
        /// 所以启动只枚举，等用户选某个驱动时再单独探测它。
        /// </summary>
        public bool Probed { get; set; }

        /// <summary>是否真的能 Init（这一项才算"可用"）。</summary>
        public bool CanOpen { get; set; }

        public string Error { get; set; }
        public string ReportedFormat { get; set; }
        public int FramesPerBuffer { get; set; }

        public string Describe()
        {
            if (!CanOpen) return Name + " — 不可用（" + (Error ?? "未知原因") + "）";
            return Name + " — 可用，支持 "
                + string.Join("/", SupportedRates.ConvertAll(r => (r / 1000.0).ToString("0.#") + "k"))
                + "Hz，" + OutputChannels + " 输出通道";
        }
    }
}
