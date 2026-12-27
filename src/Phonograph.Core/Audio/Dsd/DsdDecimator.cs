// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Numerics;

namespace Phonograph.Audio.Dsd;

/// <summary>Two linear-phase low-pass stages. Each stage uses every input
/// sample, evaluating the convolution only at the retained output times.</summary>
public sealed class DsdDecimator
{
    private readonly FirStage _first, _second;
    private readonly double[] _mid = new double[32768];
    public int InputRate { get; }
    public int OutputRate { get; }
    public int Ratio => InputRate / OutputRate;
    public double IntermediateRate => 2.0 * OutputRate;
    public const int FirTaps = 513;
    public const double CutoffHz = 24000;
    public double FirCutoffNormalized => CutoffHz / (IntermediateRate / 2);
    public double[] FirCoefficients => (double[])_second.Coefficients.Clone();

    // Output k takes input through (k+1)*Ratio-1. The combined kernel centre
    // is (6*step-1) + 256*step samples behind that point, step = Ratio/2.
    public int DelayFrames => (6 + (FirTaps - 1) / 2 - 2) / 2;

    public DsdDecimator(int inputRate, int outputRate)
    {
        if (outputRate <= CutoffHz * 2 || inputRate <= 0 || inputRate % outputRate != 0 ||
            inputRate / outputRate is < 4 or > 256 || (inputRate / outputRate) % 2 != 0)
            throw new ArgumentException("不支持的 DSD 转 PCM 采样率");
        InputRate = inputRate;
        OutputRate = outputRate;
        int step = Ratio / 2;
        _first = new FirStage(step, BuildLowPass(12 * step - 1, 1.0 / step));
        _second = new FirStage(2, BuildLowPass(FirTaps, FirCutoffNormalized));
    }

    public int Process(double[] input, int count, float[] output)
    {
        var data = input.AsSpan(0, count);
        int written = 0;
        while (!data.IsEmpty)
        {
            int take = Math.Min(data.Length, _mid.Length);
            int n = _first.Filter(data[..take], _mid);
            int frames = _second.Filter(_mid.AsSpan(0, n), _mid);
            for (int i = 0; i < frames; i++) output[written++] = (float)_mid[i];
            data = data[take..];
        }
        return written;
    }

    public void Reset()
    {
        _first.Reset();
        _second.Reset();
    }

    private sealed class FirStage
    {
        internal readonly double[] Coefficients;
        private readonly double[] _buffer;
        private readonly int _stride;
        private int _phase;

        public FirStage(int stride, double[] coefficients)
        {
            _stride = stride;
            Coefficients = coefficients;
            _buffer = new double[32768 + coefficients.Length - 1];
        }

        public void Reset()
        {
            _phase = 0;
            Array.Clear(_buffer, 0, Coefficients.Length - 1);
        }

        public int Filter(ReadOnlySpan<double> data, double[] output)
        {
            var h = Coefficients;
            int history = h.Length - 1;
            data.CopyTo(_buffer.AsSpan(history));
            int written = 0;
            int end = _stride - 1 - _phase;
            for (; end < data.Length; end += _stride)
            {
                // Even symmetry allows oldest-to-newest dot products.
                var acc = Vector<double>.Zero;
                int i = 0;
                for (; i <= h.Length - Vector<double>.Count; i += Vector<double>.Count)
                    acc += new Vector<double>(h, i) * new Vector<double>(_buffer, end + i);
                double sum = Vector.Sum(acc);
                for (; i < h.Length; i++) sum += h[i] * _buffer[end + i];
                output[written++] = sum;
            }
            _phase = (_phase + data.Length) % _stride;
            Array.Copy(_buffer, data.Length, _buffer, 0, history);
            return written;
        }
    }

    // Kaiser-windowed sinc. The caller supplies a fraction of Nyquist,
    // so the ideal impulse response uses pi * cutoff * t, not 2*pi.
    private static double[] BuildLowPass(int taps, double cutoff)
    {
        const double beta = 14;
        int radius = taps / 2;
        var h = new double[taps];
        double sum = 0;
        for (int i = 0; i < taps; i++)
        {
            int t = i - radius;
            double x = (double)t / radius;
            double sinc = t == 0 ? cutoff : Math.Sin(Math.PI * cutoff * t) / (Math.PI * t);
            h[i] = sinc * I0(beta * Math.Sqrt(1 - x * x));
            sum += h[i];
        }
        for (int i = 0; i < taps; i++) h[i] /= sum;
        return h;
    }

    private static double I0(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k <= 64; k++)
        {
            term *= x * x / (4.0 * k * k);
            sum += term;
            if (term <= sum * 1e-16) break;
        }
        return sum;
    }
}
