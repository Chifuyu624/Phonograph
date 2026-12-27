// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Buffers.Binary;
using NAudio.Wave;

namespace Phonograph.SourceCheck;

internal static class PcmData
{
    private static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    internal static bool IsFloat(WaveFormat wf) =>
        wf.Encoding == WaveFormatEncoding.IeeeFloat || (wf is WaveFormatExtensible ext && ext.SubFormat == FloatSubtype);

    // Integer samples are left-aligned in raw. Padding inside a *container*
    // (e.g. 24 valid in 32) must be discarded before testing the source bits.
    internal static double Sample(ReadOnlySpan<byte> b, int bytes, bool isFloat, out int raw)
    {
        if (isFloat)
        {
            raw = 0;
            if (bytes != 4) throw new NotSupportedException();
            var value = BinaryPrimitives.ReadSingleLittleEndian(b);
            if (!float.IsFinite(value)) throw new InvalidDataException();
            return value;
        }
        raw = bytes switch
        {
            1 => (b[0] - 128) << 24,
            2 => BinaryPrimitives.ReadInt16LittleEndian(b) << 16,
            3 => b[0] << 8 | b[1] << 16 | b[2] << 24,
            4 => BinaryPrimitives.ReadInt32LittleEndian(b),
            _ => throw new NotSupportedException()
        };
        return raw / 2147483648d;
    }
}
