// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;

namespace Phonograph.Audio.Dsd;

// Give PCM, DoP and spectrum analysis the same seekable view of both containers.
// Each logical block holds one 4096-byte plane per channel in source bit order.
internal sealed class DsdBlocks
{
    internal const byte SilenceMsb = 0x69;
    private readonly Stream _file;
    private readonly byte[] _interleaved;
    internal DsfHeader Header { get; }

    internal DsdBlocks(Stream file)
    {
        _file = file;
        Span<byte> id = stackalloc byte[4];
        file.ReadExactly(id);
        file.Position -= id.Length;
        if (!id.SequenceEqual("FRM8"u8))
        {
            Header = DsfHeader.Read(file);
            return;
        }
        var dff = DffFile.Read(file);
        if (dff.IsDst) throw new NotSupportedException(DffFile.DstMessage);
        Header = dff.Header;
        _interleaved = new byte[Header.Channels * Header.BlockSizePerChannel];
    }

    internal void Read(long index, Span<byte> dest)
    {
        int plane = Header.BlockSizePerChannel, channels = Header.Channels, size = channels * plane;
        if (index < 0 || dest.Length % size != 0 ||
            index + dest.Length / size > 1 + (Header.SampleCount - 1) / (plane * 8))
            throw new EndOfStreamException();
        long offset = checked(index * size);
        long position = checked(Header.DataOffset + offset);
        if (_file.Position != position) _file.Position = position;
        if (_interleaved == null)
        {
            _file.ReadExactly(dest);
            return;
        }

        // DSDIFF stores MSB-first bytes L0 R0 L1 R1 ... with no final block padding.
        // Never read the following ID3/DIIN chunks as audio.
        while (!dest.IsEmpty)
        {
            int count = (int)Math.Min(Header.DataLength - offset, size);
            _file.ReadExactly(_interleaved.AsSpan(0, count));
            if (count != size) dest[..size].Fill(SilenceMsb);
            for (int ch = 0; ch < channels; ch++)
            {
                int to = ch * plane;
                for (int src = ch; src < count; src += channels)
                    dest[to++] = _interleaved[src];
            }
            dest = dest[size..];
            offset += count;
        }
    }
}
