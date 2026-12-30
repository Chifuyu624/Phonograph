// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
namespace Phonograph.Audio
{
    /// <summary>播放器状态。</summary>
    public enum PlayerState
    {
        Stopped,
        Playing,
        Paused,
    }

    /// <summary>输出后端类型。</summary>
    public enum OutputBackend
    {
        /// <summary>优先 WASAPI 独占，失败回退共享。</summary>
        Wasapi = 0,

        /// <summary>使用选定的 ASIO 驱动，按实际声道格式判断精度。</summary>
        Asio = 1,
    }

    /// <summary>播放器到驱动之间的软件路径，不推断硬件内部处理。</summary>
    public sealed class BitPerfectStatus
    {
        /// <summary>输出采样率与源文件是否一致。</summary>
        public bool RateMatches { get; set; }

        /// <summary>输出位深是否不低于源文件。</summary>
        public bool DepthSufficient { get; set; }

        /// <summary>声道数是否一致。</summary>
        public bool ChannelsMatch { get; set; }

        /// <summary>信号链里是否插入了软件音量/增益处理。</summary>
        public bool NoSoftwareProcessing { get; set; }

        /// <summary>是否使用了独占模式（共享模式必然经过系统混音）。ASIO 天然独占。</summary>
        public bool ExclusiveMode { get; set; }

        /// <summary>播放使用的设备名。</summary>
        public string DeviceName { get; set; }

        /// <summary>源文件规格。</summary>
        public AudioSpec Source { get; set; }

        /// <summary>实际输出格式描述。</summary>
        public string OutputFormat { get; set; }

        /// <summary>若不能做到位完美，这里是具体原因（面向用户，能指导他怎么修）。</summary>
        public string Reason { get; set; }

        /// <summary>源文件是 DSD（原始 1bit 码流）。</summary>
        public bool SourceIsDsd { get; set; }

        /// <summary>
        /// 是否为了让设备接受而**降低了位深**（例如 24bit 源 → 16bit 输出）。
        /// 这不算位完美，但至少保住了独占模式、避开了系统重采样。
        /// </summary>
        public bool DepthReduced { get; set; }

        /// <summary>源位深（用于显示"24bit 源 → 16bit 输出"）。</summary>
        public int SourceBitDepth { get; set; }

        /// <summary>实际输出位深。</summary>
        public int OutputBitDepth { get; set; }

        /// <summary>实际使用的输出后端。</summary>
        public OutputBackend Backend { get; set; }

        /// <summary>ASIO 驱动名（使用 ASIO 时）。</summary>
        public string AsioDriver { get; set; }

        /// <summary>仅在 DoP 输出校验通过时置位，不能据此判断 DAC 是否锁定。</summary>
        public bool IsDop { get; set; }
        public bool IsNativeDsd { get; set; }
        public string NativeReason { get; set; }
        public string DopReason { get; set; }

        public bool IsBitPerfect =>
            (!SourceIsDsd || IsDop || IsNativeDsd)
            && RateMatches && DepthSufficient && ChannelsMatch && NoSoftwareProcessing && ExclusiveMode;

        /// <summary>给人看的解释。做不到位完美时必须说清楚为什么、怎么改。</summary>
        public string Explain()
        {
            var via = Backend == OutputBackend.Asio ? "ASIO" : ExclusiveMode ? "WASAPI 独占" : "WASAPI 共享";
            var status = IsBitPerfect ? "软件路径位完美，未验证硬件内部处理" : Reason ?? "格式未验证";
            return via + " · " + OutputFormat + " · " + status;
        }
    }
}
