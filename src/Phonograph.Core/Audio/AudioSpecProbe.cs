// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Text;
using Phonograph.Audio.Dsd;

namespace Phonograph.Audio
{
    /// <summary>
    /// 快速规格探测：只读文件头，不创建解码器。
    ///
    /// 为什么需要它：扫描曲库时只想在列表里显示"96kHz/24bit"，
    /// 如果为此打开 568 个解码器，耗时和内存都不可接受。
    /// 这里直接读各格式的头部字段，单文件通常在亚毫秒级。
    ///
    /// 各格式头部位置（均已用本机真实文件验证）：
    ///   FLAC —— "fLaC" 之后是 STREAMINFO 块，采样率/位深/声道打包在固定偏移
    ///   DSF / DFF —— 从容器头读取原始采样率、声道和压缩标志
    ///   WAV  —— "RIFF"..."fmt " 块
    ///   MP3 —— 跳过 ID3，检查音频帧和可变码率标记
    ///   M4A 等 —— 回退到打开解码器读格式
    /// </summary>
    public static class AudioSpecProbe
    {
        public static AudioSpec Probe(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                switch (ext)
                {
                    case ".flac": return ProbeFlac(path);
                    case ".dsf": return ProbeDsd(path, false);
                    case ".dff": return ProbeDsd(path, true);
                    case ".wav": return ProbeWav(path);
                    case ".mp3": return Mp3PcmReader.Probe(path) ?? ProbeByDecoder(path);
                    default: return ProbeByDecoder(path);
                }
            }
            catch
            {
                // 探测失败不要让界面崩，退回完整解码器再试一次
                try { return ProbeByDecoder(path); }
                catch { return null; }
            }
        }

        private static AudioSpec ProbeFlac(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "fLaC") return ProbeByDecoder(path);

                byte header = br.ReadByte();
                int type = header & 0x7F;
                if (type != 0) return ProbeByDecoder(path);       // 第一个块必须是 STREAMINFO

                br.ReadBytes(3);                                   // 块长度
                byte[] si = br.ReadBytes(34);                      // STREAMINFO 固定 34 字节
                if (si.Length < 34) return ProbeByDecoder(path);

                // 采样率 20bit | 声道数-1 3bit | 位深-1 5bit | 总采样数 36bit
                // 从第 10 字节开始（前 8 字节是 min/max blocksize + min/max framesize）
                long v = 0;
                for (int i = 10; i < 18; i++) v = (v << 8) | si[i];

                int sampleRate = (int)((v >> 44) & 0xFFFFF);
                int channels = (int)(((v >> 41) & 0x7) + 1);
                int bits = (int)(((v >> 36) & 0x1F) + 1);

                if (sampleRate <= 0 || channels <= 0 || bits <= 0) return ProbeByDecoder(path);

                return new AudioSpec
                {
                    SampleRate = sampleRate,
                    BitDepth = bits,
                    Channels = channels,
                    Kind = SampleKind.Lossless,
                };
            }
        }

        private static AudioSpec ProbeDsd(string path, bool dff)
        {
            using var file = File.OpenRead(path);
            var info = dff ? DffFile.Read(file) : null;
            var h = info?.Header ?? DsfHeader.Read(file);
            return new AudioSpec
            {
                DstCompressed = info?.IsDst == true,
                SampleRate = DsdPcmRate(h.SampleRate),
                BitDepth = 32,
                Channels = h.Channels,
                DsdRate = h.SampleRate,
                DsdMultiplier = h.SampleRate / 44100,
                Kind = SampleKind.Dsd,
            };
        }

        /// <summary>DSD 转 PCM 的输出采样率（与 DsfPcmReader 保持一致）。</summary>
        private static int DsdPcmRate(int dsdRate)
        {
            // 与 AudioDecoderFactory.DsdPcmRate 对齐；DSD64 也能整除
            return AudioDecoderFactory.DsdPcmRate;
        }

        private static AudioSpec ProbeWav(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") return ProbeByDecoder(path);
                br.ReadInt32();                                    // 文件长度
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") return ProbeByDecoder(path);

                // 找 "fmt " 块
                while (fs.Position + 8 <= fs.Length)
                {
                    string id = Encoding.ASCII.GetString(br.ReadBytes(4));
                    int size = br.ReadInt32();
                    if (id == "fmt ")
                    {
                        int format = br.ReadInt16();
                        int channels = br.ReadInt16();
                        int rate = br.ReadInt32();
                        br.ReadInt32();                            // 字节率
                        br.ReadInt16();                            // 块对齐
                        int bits = br.ReadInt16();
                        return new AudioSpec
                        {
                            SampleRate = rate,
                            BitDepth = bits > 0 ? bits : 16,
                            Channels = channels,
                            Kind = format == 3 ? SampleKind.Lossless : SampleKind.Lossless,
                        };
                    }
                    if (size < 0 || fs.Position + size > fs.Length) break;
                    fs.Seek(size, SeekOrigin.Current);
                }
            }
            return ProbeByDecoder(path);
        }

        private static AudioSpec ProbeByDecoder(string path)
        {
            using (var reader = AudioDecoderFactory.Open(path, out AudioSpec spec))
            {
                return spec;
            }
        }
    }
}
