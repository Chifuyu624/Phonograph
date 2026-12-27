// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;

namespace Phonograph.Audio.Dsd
{
    /// <summary>
    /// DSF 1.01. The data chunk size includes its 12-byte header.
    /// </summary>
    public sealed class DsfHeader
    {
        public long FileSize { get; set; }
        public int FormatVersion { get; set; }
        public int FormatId { get; set; }
        public int ChannelType { get; set; }
        public int Channels { get; set; }

        /// <summary>DSD 原始 1bit 采样率，实测 5644800（DSD128）或 2822400（DSD64）。</summary>
        public int SampleRate { get; set; }

        /// <summary>DSF 位序标志，1 表示低位在前，8 表示高位在前。</summary>
        public int BitsPerSample { get; set; }

        /// <summary>总采样数（每声道）。</summary>
        public long SampleCount { get; set; }

        /// <summary>每个数据块中单声道的字节数，实测 4096。</summary>
        public int BlockSizePerChannel { get; set; }

        public long DataOffset { get; set; }
        public long DataLength { get; set; }

        public double DurationSeconds => SampleRate > 0 ? (double)SampleCount / SampleRate : 0;

        public bool IsDsd => BitsPerSample is 1 or 8;

        internal static byte ToMsb(byte value, int order) => order == 1 ? Reversed[value] : value;
        private static readonly byte[] Reversed = BuildTable();

        private static byte[] BuildTable()
        {
            var table = new byte[256];
            for (int i = 1; i < 256; i++)
                table[i] = (byte)((table[i >> 1] >> 1) | ((i & 1) << 7));
            return table;
        }

        public static DsfHeader Read(string path)
        {
            using (var fs = File.OpenRead(path))
                return Read(fs);
        }

        public static DsfHeader Read(Stream stream)
        {
            var h = new DsfHeader();
            using (var br = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                byte[] magic = br.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != (byte)'D' || magic[1] != (byte)'S' || magic[2] != (byte)'D' || magic[3] != (byte)' ')
                    throw new InvalidDataException("不是 DSF 文件（magic 不是 'DSD '）");

                long chunkSize = br.ReadInt64();
                if (chunkSize != 28)
                    throw new InvalidDataException("DSF chunk size 异常: " + chunkSize);

                h.FileSize = br.ReadInt64();
                long metadata = br.ReadInt64();

                string fmtMagic = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
                if (fmtMagic != "fmt ")
                    throw new InvalidDataException("DSF 缺少 fmt 块，实际为: " + fmtMagic);

                long fmtSize = br.ReadInt64();
                if (fmtSize != 52)
                    throw new InvalidDataException("DSF fmt 块长度异常: " + fmtSize);

                h.FormatVersion = br.ReadInt32();
                h.FormatId = br.ReadInt32();
                h.ChannelType = br.ReadInt32();
                h.Channels = br.ReadInt32();
                h.SampleRate = br.ReadInt32();
                h.BitsPerSample = br.ReadInt32();
                h.SampleCount = br.ReadInt64();
                h.BlockSizePerChannel = br.ReadInt32();
                _ = br.ReadInt32(); // reserved

                string dataMagic = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
                if (dataMagic != "data")
                    throw new InvalidDataException("DSF 缺少 data 块，实际为: " + dataMagic);

                h.DataLength = br.ReadInt64();
                h.DataOffset = stream.Position;

                if (h.Channels <= 0 || h.Channels > 6)
                    throw new InvalidDataException("DSF 声道数异常: " + h.Channels);
                if (h.SampleRate < 100000 || h.SampleRate > 50000000)
                    throw new InvalidDataException("DSF 采样率异常: " + h.SampleRate);
                if (h.FormatVersion != 1 || h.FormatId != 0 || !h.IsDsd || h.BlockSizePerChannel != 4096)
                    throw new InvalidDataException("不支持的 DSF 格式、位序或块大小");
                long blockBits = h.BlockSizePerChannel * 8L;
                long blockBytes = h.BlockSizePerChannel * h.Channels;
                long limit = metadata == 0 ? stream.Length : metadata;
                if (limit > stream.Length || limit < h.DataOffset || h.DataLength < 12 ||
                    h.DataLength - 12 > limit - h.DataOffset || h.SampleCount <= 0 ||
                    (h.SampleCount - 1) / blockBits >= (h.DataLength - 12) / blockBytes)
                    throw new InvalidDataException("DSF 数据不完整或采样数异常");
            }
            return h;
        }

        public string Describe()
        {
            int mult = SampleRate / 44100;
            return "DSD" + mult + " (" + mult + "x, " + SampleRate + "Hz) / "
                + Channels + "ch / " + (DurationSeconds).ToString("F1") + "s";
        }
    }
}
