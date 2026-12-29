// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Phonograph.Audio.Dsd;

// DSDIFF 1.x. Chunk lengths are big-endian and exclude both header and word padding.
// Skip sound and unknown chunks by offset, including files over 4 GiB.
internal sealed class DffFile
{
    internal const string DstMessage = "此 DFF 使用 DST 压缩，暂不支持播放";
    internal DsfHeader Header { get; } = new() { BitsPerSample = 8, BlockSizePerChannel = 4096 };
    internal long TagOffset, TagLength;
    internal string Title, Artist;
    internal bool IsDst => _sound == "DST ";
    private string _sound, _compression;
    private int _budget = 65536;

    internal static DffFile Read(Stream file)
    {
        var result = new DffFile();
        Span<byte> form = stackalloc byte[16];
        file.Position = 0;
        file.ReadExactly(form);
        long size = BinaryPrimitives.ReadInt64BigEndian(form[4..]);
        if (!form[..4].SequenceEqual("FRM8"u8) || !form[12..].SequenceEqual("DSD "u8) ||
            size < 4 || size > file.Length - 12)
            throw new InvalidDataException("DFF FRM8");
        result.Chunks(file, 12 + size, "FRM8");
        var h = result.Header;
        h.FileSize = file.Length;
        if (h.Channels == 0 || h.SampleRate == 0 || h.DataLength == 0 ||
            result._compression != result._sound)
            throw new InvalidDataException("DFF PROP / CMPR");
        if (!result.IsDst)
        {
            if (h.DataLength % h.Channels != 0)
                throw new InvalidDataException("DFF DSD channel length");
            h.SampleCount = checked(h.DataLength / h.Channels * 8);
        }
        return result;
    }

    private void Chunks(Stream file, long end, string parent)
    {
        Span<byte> b = stackalloc byte[12];
        var h = Header;
        while (file.Position < end)
        {
            if (--_budget < 0 || end - file.Position < 12)
                throw new InvalidDataException("DFF chunk header");
            file.ReadExactly(b);
            string id = Encoding.ASCII.GetString(b[..4]);
            long n = BinaryPrimitives.ReadInt64BigEndian(b[4..]);
            if (n < 0 || n > end - file.Position - (n & 1))
                throw new InvalidDataException("DFF chunk length");
            long next = file.Position + n;
            switch (parent, id)
            {
                case ("FRM8", "FVER"):
                    if (n != 4 || file.ReadByte() != 1) throw new InvalidDataException("DFF FVER");
                    break;
                case ("FRM8", "PROP"):
                    if (n < 4) throw new InvalidDataException("DFF PROP");
                    file.ReadExactly(b[..4]);
                    if (b[..4].SequenceEqual("SND "u8)) Chunks(file, next, "SND ");
                    break;
                case ("SND ", "FS  "):
                    if (n != 4 || h.SampleRate != 0) throw new InvalidDataException("DFF FS");
                    file.ReadExactly(b[..4]);
                    h.SampleRate = BinaryPrimitives.ReadInt32BigEndian(b);
                    if (h.SampleRate is not (2822400 or 5644800 or 11289600 or 22579200))
                        throw new NotSupportedException("DFF DSD sample rate");
                    break;
                case ("SND ", "CHNL"):
                    if (n < 2 || h.Channels != 0) throw new InvalidDataException("DFF CHNL");
                    file.ReadExactly(b[..2]);
                    h.Channels = BinaryPrimitives.ReadUInt16BigEndian(b);
                    if (h.Channels is < 1 or > 6 || n != 2 + 4 * h.Channels)
                        throw new InvalidDataException("DFF CHNL count");
                    if (h.Channels == 2)
                    {
                        file.ReadExactly(b[..8]);
                        if (!b[..8].SequenceEqual("SLFTSRGT"u8) && !b[..8].SequenceEqual("MLFTMRGT"u8))
                            throw new NotSupportedException("DFF stereo channel order");
                        h.ChannelType = 2;
                    }
                    break;
                case ("SND ", "CMPR"):
                    if (n < 4 || _compression != null) throw new InvalidDataException("DFF CMPR");
                    file.ReadExactly(b[..4]);
                    _compression = Encoding.ASCII.GetString(b[..4]);
                    break;
                case ("FRM8", "DSD " or "DST "):
                    if (_sound != null) throw new InvalidDataException("DFF duplicate sound");
                    _sound = id;
                    h.DataOffset = file.Position;
                    h.DataLength = n;
                    break;
                case ("FRM8" or "SND ", "ID3 "):
                    TagOffset = file.Position;
                    TagLength = n;
                    break;
                case ("FRM8", "DIIN"):
                    Chunks(file, next, "DIIN");
                    break;
                case ("DIIN", "DITI" or "DIAR") when n >= 4:
                    file.ReadExactly(b[..4]);
                    int len = BinaryPrimitives.ReadInt32BigEndian(b);
                    if (len > 0 && len <= 65536 && len <= n - 4)
                    {
                        var raw = new byte[len];
                        file.ReadExactly(raw);
                        var value = Encoding.UTF8.GetString(raw).TrimEnd('\0').Trim();
                        if (id == "DITI") Title = value;
                        else Artist = value;
                    }
                    break;
            }
            file.Position = next + (n & 1);
        }
    }
}
