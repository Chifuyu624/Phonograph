// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Numerics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using Phonograph.Audio;

namespace Phonograph.Analysis;

/// <summary>Streaming Discogs-EffNet input. Each patch owns its 128 × 96 floats.</summary>
internal static class MelReader
{
    private const int Rate = 16000, Size = 512, Hop = Size / 2;
    private const int Bands = 96, Rows = 128, Stride = 62;
    private static readonly float[] Window = Enumerable.Range(0, Size)
        .Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1)))).ToArray();
    private static readonly (int Start, float[] Weights)[] Filters = BuildFilters();

    public static IEnumerable<float[]> Read(string path)
    {
        using var source = AudioDecoderFactory.Open(path, out _);
        var samples = new Mono16K(source);
        var frame = new float[Size];
        var fft = new Spectrum();
        var patch = new float[Rows * Bands];
        int rows = 0;
        // The first window starts 256 samples before the song. A short or empty
        // final hop supplies the right padding, even on an exact hop boundary.
        bool complete;
        do
        {
            complete = samples.ReadHop(frame);
            fft.WriteBands(frame, patch, rows * Bands);
            if (++rows == Rows)
            {
                var ready = patch;
                patch = new float[Rows * Bands];
                rows -= Stride;
                Array.Copy(ready, Stride * Bands, patch, 0, rows * Bands);
                yield return ready;
            }
            Array.Copy(frame, Hop, frame, 0, Hop);
        } while (complete);
    }

    // Slaney triangular bands, normalized to unit area. Keep only nonzero bins.
    private static (int, float[])[] BuildFilters()
    {
        var edges = new double[Bands + 2];
        double top = 15 + 27 * Math.Log(8) / Math.Log(6.4);
        for (int i = 0; i < edges.Length; i++)
        {
            double m = top * i / (Bands + 1);
            edges[i] = m <= 15 ? m * 1000 / 15 : 1000 * Math.Exp((m - 15) * Math.Log(6.4) / 27);
        }
        var filters = new (int, float[])[Bands];
        const double binHz = (double)Rate / Size;
        for (int i = 0; i < Bands; i++)
        {
            double low = edges[i], mid = edges[i + 1], high = edges[i + 2];
            int start = (int)Math.Floor(low / binHz) + 1;
            int end = Math.Min(Hop + 1, (int)Math.Ceiling(high / binHz));
            var weights = new float[end - start];
            for (int j = start; j < end; j++)
            {
                double hz = j * binHz;
                double gain = Math.Min((hz - low) / (mid - low), (high - hz) / (high - mid));
                weights[j - start] = (float)(2 * gain / (high - low));
            }
            filters[i] = (start, weights);
        }
        return filters;
    }

    private sealed class Spectrum
    {
        // Unscaled forward FFT. Reuse both the twiddles and the scratch space.
        private static readonly int[] Reverse = new int[Size];
        private static readonly double[] Cos = new double[Hop], Sin = new double[Hop];
        private readonly double[] _real = new double[Size], _imag = new double[Size];
        private readonly float[] _power = new float[Hop + 1];

        static Spectrum()
        {
            for (int i = 1; i < Size; i++)
                Reverse[i] = (Reverse[i / 2] >> 1) | ((i & 1) * Hop);
            for (int i = 0; i < Hop; i++)
                (Sin[i], Cos[i]) = Math.SinCos(-2 * Math.PI * i / Size);
        }

        public void WriteBands(float[] samples, float[] patch, int offset)
        {
            var re = _real;
            var im = _imag;
            Array.Clear(im);
            for (int i = 0; i < Size; i++) re[Reverse[i]] = samples[i] * Window[i];
            for (int half = 1; half < Size; half *= 2)
            {
                int step = Hop / half;
                for (int block = 0; block < Size; block += 2 * half)
                for (int a = block, b = block + half, w = 0; a < block + half; a++, b++, w += step)
                {
                    double x = re[b] * Cos[w] - im[b] * Sin[w];
                    double y = re[b] * Sin[w] + im[b] * Cos[w];
                    re[b] = re[a] - x;
                    im[b] = im[a] - y;
                    re[a] += x;
                    im[a] += y;
                }
            }
            for (int i = 0; i <= Hop; i++)
                _power[i] = (float)(re[i] * re[i] + im[i] * im[i]);
            foreach (var (start, weights) in Filters)
            {
                float value = 0;
                for (int j = 0; j < weights.Length; j++) value += _power[start + j] * weights[j];
                patch[offset++] = MathF.Log10(1 + 10000 * value);
            }
        }
    }

    // A centered, polyphase low-pass filter. Integer phase avoids clock drift.
    // The running buffer holds the filter history plus one decoded block only.
    private sealed class Mono16K
    {
        private const int Block = 8192;
        private readonly PcmOutput _pcm;
        private readonly int _rate, _channels, _taps;
        private readonly byte[] _bytes;
        private readonly float[] _mono;
        private readonly float[][] _filters;
        private int _phase, _start, _used;
        private long _input, _output, _length = long.MaxValue;

        public Mono16K(WaveStream source)
        {
            _rate = source.WaveFormat.SampleRate;
            _channels = source.WaveFormat.Channels;
            if (_rate is < 1000 or > 1048575 || _channels is < 1 or > 32)
                throw new NotSupportedException("不支持的分析采样率或声道数");
            var format = WaveFormat.CreateIeeeFloatWaveFormat(_rate, _channels);
            _pcm = new PcmOutput(source, new PcmFormat(format));
            _bytes = new byte[Block * format.BlockAlign];
            _filters = _rate == Rate ? [] : DesignFilter(_rate);
            _taps = _rate == Rate ? 1 : _filters[0].Length;
            _mono = new float[Block + _taps];
            _used = _rate == Rate ? 0 : _taps / 2 - 1;
        }

        private void Fill()
        {
            _used -= _start;
            Array.Copy(_mono, _start, _mono, 0, _used);
            _start = 0;
            int n = _pcm.Read(_bytes, 0, _bytes.Length);
            if (n == 0)
            {
                _length = (_input * Rate + _rate / 2) / _rate;
                Array.Clear(_mono, _used, _mono.Length - _used);
                _used = _mono.Length;
                return;
            }
            if (n % _pcm.WaveFormat.BlockAlign != 0) throw new InvalidDataException("音频帧不完整");
            var floats = MemoryMarshal.Cast<byte, float>(_bytes.AsSpan(0, n));
            for (int i = 0; i < floats.Length; i += _channels)
            {
                float sum = floats[i];
                for (int c = 1; c < _channels; c++) sum += floats[i + c];
                if (!float.IsFinite(sum)) throw new InvalidDataException("音频样本无效");
                _mono[_used++] = sum / _channels;
            }
            _input += floats.Length / _channels;
        }

        public bool ReadHop(float[] frame)
        {
            for (int i = Hop; i < Size; i++)
            {
                while (_start + _taps > _used && _output < _length) Fill();
                if (_output >= _length)
                {
                    Array.Clear(frame, i, Size - i);
                    return false;
                }
                if (_rate == Rate) frame[i] = _mono[_start++];
                else
                {
                    var kernel = _filters[_phase * _filters.Length / Rate];
                    frame[i] = Dot(_mono, _start, kernel);
                    _phase += _rate;
                    _start += _phase / Rate;
                    _phase %= Rate;
                }
                _output++;
            }
            return true;
        }

        private static float Dot(float[] mono, int start, float[] kernel)
        {
            var a = MemoryMarshal.Cast<float, Vector<float>>(mono.AsSpan(start, kernel.Length));
            var b = MemoryMarshal.Cast<float, Vector<float>>(kernel.AsSpan());
            var x = Vector<float>.Zero;
            var y = Vector<float>.Zero;
            for (int i = 0; i < a.Length; i += 2)
            {
                x += a[i] * b[i];
                y += a[i + 1] * b[i + 1];
            }
            return Vector.Sum(x + y);
        }

        private static float[][] DesignFilter(int rate)
        {
            int gcd = Rate, other = rate;
            while (other != 0) (gcd, other) = (other, gcd % other);
            // Exact phases at the usual audio rates. Bound the table for
            // unusual relatively prime rates. Match the HQ probe's transition.
            int phases = Math.Min(Rate / gcd, 512);
            double ratio = Math.Min(1.0, (double)Rate / rate);
            double cutoff = 0.95687 * ratio;
            int width = Vector<float>.Count;
            int radius = (int)Math.Ceiling(98 / (ratio * width)) * width;
            var table = new float[phases][];
            for (int p = 0; p < phases; p++)
            {
                var h = table[p] = new float[2 * radius];
                double total = 0;
                for (int i = 0; i < h.Length; i++)
                {
                    double t = i - radius + 1 - (double)p / phases;
                    double u = t / radius;
                    double sinc = t == 0 ? cutoff : Math.Sin(Math.PI * cutoff * t) / (Math.PI * t);
                    double v = sinc * I0(13 * Math.Sqrt(1 - u * u));
                    h[i] = (float)v;
                    total += v;
                }
                for (int i = 0; i < h.Length; i++) h[i] /= (float)total;
            }
            return table;
        }

        private static double I0(double x)
        {
            double sum = 1, term = 1;
            for (int k = 1; k <= 48; k++)
            {
                term *= x * x / (4.0 * k * k);
                sum += term;
                if (term < sum * 1e-13) break;
            }
            return sum;
        }
    }
}
