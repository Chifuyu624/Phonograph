// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.IO;
using NAudio.Wave;
using MpegFile = NLayer.MpegFile;

namespace Phonograph.Audio;

// NLayer seeks on the decoded timeline, including Layer III reservoir pre-roll.
// Float is the internal PCM representation, not a bit depth of the MP3 file.
internal sealed class Mp3PcmReader : WaveStream
{
    private readonly FileStream _file;
    private readonly MpegFile _decoder;
    private readonly AudioSpec _header;
    public override WaveFormat WaveFormat { get; }
    public override long Length { get; }
    public override long Position
    {
        get => _decoder.Position;
        set => _decoder.Position = Math.Clamp(value, 0, Length) / WaveFormat.BlockAlign * WaveFormat.BlockAlign;
    }

    internal Mp3PcmReader(string path)
    {
        _file = File.OpenRead(path);
        try
        {
            _header = ReadHeader(_file);
            _file.Position = 0;
            _decoder = new MpegFile(_file);
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_decoder.SampleRate, _decoder.Channels);
            Length = _decoder.Length;
            if (Length <= 0 || !_decoder.CanSeek) throw new InvalidDataException("MP3");
        }
        catch
        {
            _decoder?.Dispose();
            _file.Dispose();
            throw;
        }
    }

    internal void CopyBitRate(AudioSpec spec)
    {
        if (_header == null) return;
        spec.BitRateKbps = _header.BitRateKbps;
        spec.VariableBitRate = _header.VariableBitRate;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        _decoder.ReadSamples(buffer, offset, count - count % WaveFormat.BlockAlign);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decoder.Dispose();
            _file.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static AudioSpec Probe(string path)
    {
        using var file = File.OpenRead(path);
        return ReadHeader(file);
    }

    // Scan a bounded prefix, never the complete recording. Reject isolated sync
    // patterns. Skip the first Xing/Info frame when measuring constant bit rate.
    private static AudioSpec ReadHeader(Stream file)
    {
        Span<byte> id3 = stackalloc byte[10];
        if (file.Length < id3.Length) return null;
        file.ReadExactly(id3);
        long start = 0;
        if (id3[..3].SequenceEqual("ID3"u8))
        {
            start = 10;
            foreach (byte b in id3[6..]) if (b >= 128) return null;
            start += id3[6] << 21 | id3[7] << 14 | id3[8] << 7 | id3[9];
            if (id3[3] == 4 && (id3[5] & 0x10) != 0) start += 10;
        }
        if (start >= file.Length) return null;
        file.Position = start;
        var bytes = new byte[Math.Min(32768, file.Length - start)];
        file.ReadExactly(bytes);
        using var data = new MemoryStream(bytes, writable: false);
        try
        {
            var first = Mp3Frame.LoadFromStream(data);
            if (first == null || first.MpegLayer != MpegLayer.Layer3) return null;
            var next = Mp3Frame.LoadFromStream(data);
            if (next == null || first.FileOffset + first.FrameLength != next.FileOffset ||
                first.SampleRate != next.SampleRate || first.MpegLayer != next.MpegLayer) return null;
            int channels = first.ChannelMode == ChannelMode.Mono ? 1 : 2;
            var spec = new AudioSpec { Kind = SampleKind.Lossy, SampleRate = first.SampleRate,
                BitDepth = 32, Channels = channels, BitRateKbps = next.BitRate / 1000 };
            int xing = 4 + (first.MpegVersion == MpegVersion.Version1 ?
                (channels == 1 ? 17 : 32) : (channels == 1 ? 9 : 17));
            var raw = first.RawData.AsSpan();
            if (raw.Length >= xing + 16 && raw.Slice(xing, 4).SequenceEqual("Xing"u8))
            {
                spec.VariableBitRate = true;
                spec.BitRateKbps = 0;
                if ((raw[xing + 7] & 3) == 3)
                {
                    uint frames = BinaryPrimitives.ReadUInt32BigEndian(raw[(xing + 8)..]);
                    uint size = BinaryPrimitives.ReadUInt32BigEndian(raw[(xing + 12)..]);
                    double kbps = size * .008 * first.SampleRate / ((double)frames * first.SampleCount);
                    if (size <= file.Length - start && kbps is >= 8 and <= 320)
                        spec.BitRateKbps = (int)Math.Round(kbps);
                }
            }
            else
            {
                bool info = raw.Length >= xing + 4 && raw.Slice(xing, 4).SequenceEqual("Info"u8);
                for (int i = 0; i < 8 && data.Position + 2048 <= data.Length; i++)
                {
                    var frame = Mp3Frame.LoadFromStream(data);
                    if (frame == null) break;
                    if (frame.BitRate != next.BitRate || (!info && first.BitRate != next.BitRate))
                    {
                        spec.VariableBitRate = true;
                        spec.BitRateKbps = 0;
                        break;
                    }
                }
            }
            return spec;
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or FormatException)
        {
            return null;
        }
    }
}
