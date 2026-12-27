// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.IO;
using NAudio.Wave;

namespace Phonograph.Audio;

// A device can require e.g. 24 significant bits left-aligned in a 32-bit container.
internal sealed class PcmFormat
{
    public WaveFormat Format { get; }
    public int Valid { get; }
    public int Width => Format.BitsPerSample;
    public bool Float { get; }
    public int Precision => Float ? 24 : Valid;
    public string Label => Float ? "32 位浮点" : Valid == Width ? Valid + " 位 PCM" : Valid + " 位 PCM（" + Width + " 位容器）";
    public string Describe => $"{Format.SampleRate / 1000.0:0.###} kHz · {Label} · {Format.Channels} 声道";
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid Ieee = new("00000003-0000-0010-8000-00aa00389b71");

    public PcmFormat(WaveFormat format)
    {
        Format = format;
        Valid = Width;
        if (format is WaveFormatExtensible ext)
        {
            Float = ext.SubFormat == Ieee;
            if (!Float && ext.SubFormat != Pcm) throw new NotSupportedException("不支持的扩展音频格式");
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter(bytes);
            ext.Serialize(w);
            var valid = BinaryPrimitives.ReadUInt16LittleEndian(bytes.GetBuffer().AsSpan(22));
            if (valid > 0) Valid = valid;
        }
        else if (format.Encoding == WaveFormatEncoding.IeeeFloat) Float = true;
        else if (format.Encoding != WaveFormatEncoding.Pcm) throw new NotSupportedException("需要解码后的 PCM 音频");
        if (Width is not (8 or 16 or 24 or 32) || Valid > Width || (Float && Width != 32)
            || format.BlockAlign != format.Channels * Width / 8)
            throw new NotSupportedException("无效的 PCM 容器 " + Width);
    }

    public static PcmFormat Extended(int rate, int channels, int bits, int valid, int mask, bool floating = false)
    {
        // Read explicit WAVEFORMATEXTENSIBLE fields. NAudio's 32-bit constructor defaults to float.
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)WaveFormatEncoding.Extensible);
        w.Write((ushort)channels);
        w.Write(rate);
        int align = channels * bits / 8;
        w.Write(rate * align);
        w.Write((ushort)align);
        w.Write((ushort)bits);
        w.Write((ushort)22);
        w.Write((ushort)valid);
        w.Write(mask);
        w.Write((floating ? Ieee : Pcm).ToByteArray());
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(ms.ToArray(), System.Runtime.InteropServices.GCHandleType.Pinned);
        try { return new PcmFormat(WaveFormat.MarshalFromPtr(handle.AddrOfPinnedObject())); }
        finally { handle.Free(); }
    }

    public bool SameSamples(PcmFormat other) => other.Width == Width && other.Valid == Valid && other.Float == Float
        && Format.SampleRate == other.Format.SampleRate && Format.Channels == other.Format.Channels;
}

// Applied after buffering. Unity gain with identical layouts copies the bytes untouched.
// Exact power-of-two scaling preserves signed PCM on widening, including negative full scale.
internal sealed class PcmOutput : IWaveProvider
{
    private readonly IWaveProvider _source;
    private readonly PcmFormat _from, _to;
    private readonly byte[] _scratch;
    private readonly bool _copy;
    public volatile float Gain = 1;
    public WaveFormat WaveFormat => _to.Format;

    public PcmOutput(IWaveProvider source, PcmFormat destination)
    {
        _source = source;
        _from = new PcmFormat(source.WaveFormat);
        _to = destination;
        if (_from.Format.Channels != WaveFormat.Channels || _from.Format.SampleRate != WaveFormat.SampleRate)
            throw new ArgumentException("格式转换不能改变采样率或声道数");
        _copy = _from.SameSamples(_to);
        _scratch = new byte[8192 * source.WaveFormat.BlockAlign];
    }
    public int Read(byte[] buffer, int offset, int count)
    {
        float gain = Gain;
        int frame = WaveFormat.BlockAlign, srcFrame = _source.WaveFormat.BlockAlign;
        count -= count % frame;
        if (_copy && gain == 1) return _source.Read(buffer, offset, count);
        int written = 0;
        while (written < count)
        {
            int frames = Math.Min(8192, (count - written) / frame);
            int n = _source.Read(_scratch, 0, frames * srcFrame);
            if (n == 0) break;
            if (n % srcFrame != 0) throw new InvalidDataException("音频帧不完整");
            int length = n / srcFrame * frame;
            var output = buffer.AsSpan(offset + written, length);
            if (gain == 0) output.Fill(_to.Width == 8 ? (byte)128 : (byte)0);
            else ConvertSamples(_scratch.AsSpan(0, n), output, gain);
            written += length;
            if (n < frames * srcFrame) break;
        }
        return written;
    }
    private void ConvertSamples(ReadOnlySpan<byte> data, Span<byte> result, float gain)
    {
        int src = _from.Width / 8, dst = _to.Width / 8;
        double scale = (1L << (_to.Valid - 1));
        for (int i = 0, j = 0; i < data.Length; i += src, j += dst)
        {
            double v = src switch {
                1 => (data[i] - 128) / 128.0,
                2 => BinaryPrimitives.ReadInt16LittleEndian(data[i..]) / 32768.0,
                3 => ((data[i] << 8) | (data[i + 1] << 16) | (data[i + 2] << 24)) / 2147483648.0,
                _ => _from.Float ? BinaryPrimitives.ReadSingleLittleEndian(data[i..]) :
                     BinaryPrimitives.ReadInt32LittleEndian(data[i..]) / 2147483648.0
            };
            v = double.IsFinite(v) ? v * gain : 0;
            if (_to.Float) { BinaryPrimitives.WriteSingleLittleEndian(result[j..], (float)v); continue; }
            int sample = (int)Math.Clamp(Math.Round(v * scale), -scale, scale - 1) << (_to.Width - _to.Valid);
            if (dst == 4) BinaryPrimitives.WriteInt32LittleEndian(result[j..], sample);
            else if (dst == 2) BinaryPrimitives.WriteInt16LittleEndian(result[j..], (short)sample);
            else if (dst == 3) { result[j] = (byte)sample; result[j+1] = (byte)(sample >> 8); result[j+2] = (byte)(sample >> 16); }
            else result[j] = (byte)(sample + 128);
        }
    }
}
