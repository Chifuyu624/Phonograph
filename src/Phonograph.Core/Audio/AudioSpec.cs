// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;

namespace Phonograph.Audio
{
    /// <summary>
    /// 采样格式分类。用于界面显示与位完美判定。
    /// </summary>
    public enum SampleKind
    {
        Unknown = 0,

        /// <summary>无损 PCM（FLAC / ALAC / WAV / APE）</summary>
        Lossless,

        /// <summary>有损 PCM（MP3 / AAC / OGG）</summary>
        Lossy,

        /// <summary>DSD 1bit（DSF / DFF）</summary>
        Dsd,
    }

    /// <summary>
    /// 一个音频文件的技术规格。全部来自真实文件头解析，不做猜测。
    /// </summary>
    public sealed class AudioSpec
    {
        public int SampleRate { get; set; }
        public int BitDepth { get; set; }
        public int Channels { get; set; }

        /// <summary>DSD 专用：原始 1bit 采样率（如 5644800 = DSD128）。</summary>
        public int DsdRate { get; set; }

        /// <summary>DSD 倍数（64 / 128 / 256...），由 DsdRate/44100 得出。</summary>
        public int DsdMultiplier { get; set; }
        public bool DstCompressed { get; set; }

        public SampleKind Kind { get; set; } = SampleKind.Unknown;

        public int BitRateKbps { get; set; }
        public bool VariableBitRate { get; set; }
        public bool IsHiRes => Kind != SampleKind.Lossy && (SampleRate > 48000 || BitDepth > 16);

        public string Describe()
        {
            if (Kind == SampleKind.Lossy)
            {
                string rate = BitRateKbps > 0 ? $"{BitRateKbps} kbps" : "";
                if (VariableBitRate) rate = ("VBR " + rate).TrimEnd();
                return (rate.Length > 0 ? rate + " · " : "") + $"{SampleRate / 1000d:0.###} kHz · {Channels} ch";
            }
            if (Kind == SampleKind.Dsd)
            {
                return "DSD" + DsdMultiplier + " " + (DsdRate / 1000.0).ToString("F1") + "kHz " + Channels + "ch" +
                    (DstCompressed ? " · DST" : "");
            }
            return (SampleRate / 1000.0).ToString(SampleRate % 1000 == 0 ? "F0" : "F1") + "kHz/"
                + BitDepth + "bit/" + Channels + "ch";
        }

        public override string ToString() => Describe();
    }
}
