// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
namespace Phonograph.SourceCheck;

// The positive direction is the same as VersionComparison: B starts later.
// Only paired observations are returned. Never change the single-file cache
// or run source classification on the overlap of two different files.
internal sealed record PairedSpectrum(int[] Spectrum, List<Slice> Windows);
internal sealed record AlignedSpectra(int A, int B, double OffsetMs, double OverlapSeconds,
    PairedSpectrum First, PairedSpectrum Second)
{
    private const double SpanSeconds = .25;
    internal const double MinimumOverlap = .5;

    internal static double Overlap(double a, double b, double offsetMs) =>
        Math.Min(a + Math.Min(0, offsetMs / 1000), b - Math.Max(0, offsetMs / 1000));

    internal static AlignedSpectra Measure(int a, string first, int b, string second,
        double offsetMs, CancellationToken token)
    {
        if (!double.IsFinite(offsetMs)) throw new ArgumentOutOfRangeException(nameof(offsetMs));
        using var x = AnalysisInput.Open(first);
        using var y = AnalysisInput.Open(second);
        var overlap = Overlap((double)x.Length / x.Rate, (double)y.Length / y.Rate, offsetMs);
        if (overlap < MinimumOverlap) throw new ArgumentOutOfRangeException(nameof(offsetMs));

        // Keep the original sample rates and use identical centers in seconds.
        // In particular, DSD uses the wide-band analyzer, not the 4 kHz matcher.
        int count = (int)Math.Min(x.IsDsd || y.IsDsd ? 72 : 36, Math.Floor(overlap / SpanSeconds));
        PairedSpectrum Sample(AnalysisInput input, double skip)
        {
            token.ThrowIfCancellationRequested();
            var meter = new Spectra(input.Rate);
            int hop = meter.Block / 2;
            int length = (int)(SpanSeconds * input.Rate / hop) * hop;
            var windows = new List<Slice>(count);
            double[]? power = null;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                double center = skip + overlap * ((i + .5) / count);
                long start = (long)Math.Round(center * input.Rate) - length / 2;
                double[] bands = meter.Measure(input.Read(start, length));
                windows.Add(new(Math.Round(center, 6), Spectra.Db(bands)));
                power ??= new double[bands.Length];
                for (int k = 0; k < bands.Length; k++) power[k] += bands[k] / count;
            }
            return new(Spectra.Db(power!), windows);
        }
        return new(a, b, offsetMs, Math.Round(overlap, 3),
            Sample(x, Math.Max(0, -offsetMs / 1000)), Sample(y, Math.Max(0, offsetMs / 1000)));
    }

    // A small peak envelope for dragging the intro. Normalize each lane only
    // for this preview. No gain is applied to the spectral measurements.
    internal static int[] Intro(string path, CancellationToken token)
    {
        using var input = AnalysisInput.Open(path);
        const int pointsPerSecond = 200;
        int frames = (int)Math.Min(input.Length, 15 * input.Rate);
        var peaks = new double[(int)Math.Ceiling((double)frames * pointsPerSecond / input.Rate)];
        for (int start = 0; start < frames; start += input.Rate)
        {
            token.ThrowIfCancellationRequested();
            var block = input.Read(start, Math.Min(input.Rate, frames - start));
            foreach (var channel in block)
            {
                // A short moving average limits ultrasonic DSD noise in the
                // visual envelope. Spectral measurements always use input.Read.
                int width = input.IsDsd ? 16 : 1;
                double sum = 0;
                for (int i = 0; i < channel.Length; i++)
                {
                    sum+=channel[i];
                    if (i>=width) sum-=channel[i-width];
                    if (i+1<width) continue;
                    int bin = (start + i) * pointsPerSecond / input.Rate;
                    peaks[bin] = Math.Max(peaks[bin], Math.Abs(sum));
                }
            }
        }
        double peak = Math.Max(1e-8, peaks.Max());
        return Array.ConvertAll(peaks, v => (int)Math.Round(255 * Math.Sqrt(v / peak)));
    }
}
