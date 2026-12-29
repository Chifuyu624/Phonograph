// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Numerics;
using NAudio.Wave;
using Phonograph.Audio;
using Phonograph.Audio.Dsd;

namespace Phonograph.SourceCheck;

// All streams are read-only. No playback engine, device, volume or UI state.
internal abstract class AnalysisInput : IDisposable
{
    public int Rate, Channels, Bits, OriginalRate;
    public long Length;
    public bool IsDsd, Floating, Converted;
    public abstract double[][] Read(long start, int frames);
    public abstract void Dispose();
    public virtual int VerifyPadding(CancellationToken token) => 0;
    public static AnalysisInput Open(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".dsf" or ".dff" => DsdInput.OpenDsd(path),
        ".flac" or ".wav" or ".m4a" or ".alac" or ".mp3" => PcmInput.OpenPcm(path),
        _ => throw new NotSupportedException("暂不支持此容器")
    };
}

internal sealed class PcmInput : AnalysisInput
{
    private readonly WaveStream stream;
    private readonly int width, align;
    private uint usedBits;

    public static PcmInput OpenPcm(string path)
    {
        var reader = AudioDecoderFactory.Open(path, out var spec);
        try { return new PcmInput(reader, spec); }
        catch { reader.Dispose(); throw; }
    }
    private PcmInput(WaveStream s, AudioSpec spec)
    {
        stream = s;
        var wf = stream.WaveFormat;
        Rate = OriginalRate = wf.SampleRate;
        Channels = wf.Channels;
        Floating = PcmData.IsFloat(wf);
        Converted = s is MediaFoundationReader || spec.Kind == SampleKind.Lossy;
        Bits = spec.BitDepth;
        width = wf.BitsPerSample / 8;
        align = wf.BlockAlign;
        if (width is < 1 or > 4 || align != width * Channels || Channels is < 1 or > 8 ||
            Bits < 1 || Bits > width * 8 || Rate < (spec.Kind == SampleKind.Lossy ? 8000 : 16000) ||
            Rate > 384000) throw new NotSupportedException();
        Length = s.Length / align;
    }
    public override void Dispose() => stream.Dispose();

    public override double[][] Read(long start, int frames)
    {
        var data = new byte[frames * align];
        stream.Position = start * align;
        stream.ReadExactly(data);
        var channels = new double[Channels][];
        for (int ch = 0; ch < Channels; ch++)
        {
            var samples = channels[ch] = new double[frames];
            for (int i = 0, p = ch * width; i < frames; i++, p += align)
            {
                samples[i] = PcmData.Sample(data.AsSpan(p), width, Floating, out int raw);
                usedBits |= (uint)raw >> (32 - Bits);
            }
        }
        return channels;
    }

    // Recheck every channel of every frame for candidates. A single non-zero low
    // bit rejects a global padding claim. Decoder conversions cannot be tested.
    public override int VerifyPadding(CancellationToken token)
    {
        if (Converted || Floating || Bits <= 16 || usedBits == 0 ||
            BitOperations.TrailingZeroCount(usedBits) < Bits - 16) return 0;
        stream.Position = 0;
        byte[] block = new byte[align * 8192];
        for (long left = Length; left > 0;)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(left, 8192);
            stream.ReadExactly(block, 0, count * align);
            for (int p = 0; p < count * align; p += width)
            {
                PcmData.Sample(block.AsSpan(p), width, false, out int raw);
                usedBits |= (uint)raw >> (32 - Bits);
            }
            if (BitOperations.TrailingZeroCount(usedBits) < Bits - 16) return 0;
            left -= count;
        }
        return BitOperations.TrailingZeroCount(usedBits);
    }
}

// Dedicated spectral probe. Never pass these samples to an audio output.
// The low-pass response is sinc^8 from eight convolved length-R boxes.
// The 352.8 kHz intermediate rate leaves a broad guard band above the
// displayed 96 kHz. At 24 kHz this filter attenuates by ~0.53 dB, not a cliff.
internal sealed class DsdInput : AnalysisInput
{
    private readonly FileStream source;
    private readonly DsfHeader header;
    private readonly DsdBlocks blocks;
    private readonly int stepBytes;
    private readonly double[][] lookup;

    public static DsdInput OpenDsd(string path)
    {
        var s = File.OpenRead(path);
        try { return new DsdInput(s); }
        catch { s.Dispose(); throw; }
    }
    private DsdInput(FileStream stream)
    {
        source = stream;
        blocks = new DsdBlocks(source);
        header = blocks.Header;
        IsDsd = true;
        OriginalRate = header.SampleRate;
        Channels = header.Channels;
        Bits = 1;
        Rate = 352800;
        if (OriginalRate % Rate != 0 || OriginalRate / Rate is not (8 or 16 or 32 or 64))
            throw new NotSupportedException();
        int ratio = OriginalRate / Rate;
        stepBytes = ratio / 8;
        Length = Math.Max(0, header.SampleCount / ratio - 7);
        double[] kernel = [1d];
        for (int pass = 0; pass < 8; pass++)
        {
            var next = new double[kernel.Length + ratio - 1];
            for (int i = 0; i < kernel.Length; i++)
                for (int j = 0; j < ratio; j++)
                    next[i + j] += kernel[i] / ratio;
            kernel = next;
        }
        lookup = new double[(kernel.Length + 7) / 8][];
        for (int p = 0; p < lookup.Length; p++)
        {
            var lut = lookup[p] = new double[256];
            for (int v = 0; v < 256; v++)
                for (int j = 0; j < 8 && p * 8 + j < kernel.Length; j++)
                    lut[v] += kernel[p * 8 + j] * (((v >> (header.BitsPerSample == 1 ? j : 7 - j)) & 1) * 2 - 1);
        }
    }

    public override double[][] Read(long start, int frames)
    {
        int block = header.BlockSizePerChannel;
        long index = start * stepBytes;
        int offset = (int)(index % block);
        int bytes = (frames - 1) * stepBytes + lookup.Length;
        int groups = (offset + bytes + block - 1) / block;
        byte[] packed = new byte[groups * block * Channels];
        blocks.Read(index / block, packed);
        var result = new double[Channels][];
        var channel = new byte[groups * block];
        for (int ch = 0; ch < Channels; ch++)
        {
            for (int g = 0; g < groups; g++)
                Buffer.BlockCopy(packed, (g * Channels + ch) * block, channel, g * block, block);
            var output = result[ch] = new double[frames];
            for (int n = 0, p = offset; n < frames; n++, p += stepBytes)
            {
                double sum = 0;
                for (int k = 0; k < lookup.Length; k++) sum += lookup[k][channel[p + k]];
                output[n] = sum;
            }
        }
        return result;
    }
    public override void Dispose() => source.Dispose();
}
