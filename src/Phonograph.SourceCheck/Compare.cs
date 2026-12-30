// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using NAudio.Wave;
using Phonograph.Audio;

namespace Phonograph.SourceCheck;

// Alignment only. This deliberately band-limited stream must never feed the
// bandwidth / noise-shaping detector, which needs the untouched source.
internal static class VersionComparison
{
    private const int Rate = 12000, Search = 8 * Rate;
    private const double SignalFloor = 1e-10; // RMS -100 dBFS
    private sealed record Match(double A, double B, double Correlation, double Level)
    {
        public double Delay => 1000 * (B - A);
    }

    public static object Compare(string first, string second)
    {
        using var a = AudioDecoderFactory.Open(first, out _);
        using var b = AudioDecoderFactory.Open(second, out _);
        bool swapped = a.TotalTime > b.TotalTime;
        var x = swapped ? b : a;
        var y = swapped ? a : b;
        double duration = x.TotalTime.TotalSeconds;
        var hits = new List<Match>();
        int quiet = 0, ambiguous = 0, tested = 0;
        // Five non-overlapping windows. The first unique peak bounds subsequent
        // searches so a long DSD file need not be decoded in full.
        int size = (int)(Math.Min(duration / 6, 1.5) * Rate);
        if (size >= Rate / 6)
        {
            foreach (double fraction in new[] { .5, .1, .9, .3, .7 })
            {
                tested++;
                double t = fraction * duration - .5 * size / Rate;
                var left = Clip(x, t, size, out var start);
                if (left.Length != size || Energy(left) < SignalFloor * size)
                {
                    quiet++;
                    continue;
                }
                double offset = hits.Count == 0 ? 0 : (swapped ? -1 : 1) * hits[0].Delay / 1000;
                int radius = hits.Count == 0 ? Search : Rate / 2;
                var right = Clip(y, Math.Max(0, start + offset - (double)radius / Rate),
                    size + 2 * radius, out var anchor);
                var match = Find(left, right, start, anchor, ref ambiguous);
                if (match != null)
                    hits.Add(swapped ? new Match(match.B, match.A, match.Correlation, -match.Level) : match);
            }
        }
        hits.Sort((l, r) => l.A.CompareTo(r.A));
        bool enough = hits.Count >= 3;
        double range = enough ? hits.Max(h => h.Delay) - hits.Min(h => h.Delay) : 0;
        bool inverted = enough && hits.All(h => h.Correlation < 0);
        bool consistent = inverted || hits.All(h => h.Correlation > 0);
        string result = !enough ? UiLanguage.T("证据不足，未找到至少三处可可靠对齐的片段")
            : !consistent || range > 2 ? UiLanguage.T("部分波形相似，但偏移或极性不稳定，可能存在剪辑或时间漂移")
            : UiLanguage.T("多个抽样片段可稳定对齐") + (inverted ? UiLanguage.T("，极性相反") : "");
        return new
        {
            文件甲 = Path.GetFileName(first), 文件乙 = Path.GetFileName(second),
            结论 = result,
            可应用 = enough && consistent && range <= 2,
            方法 = UiLanguage.T("声道平均后在约 4 kHz 以下对齐，首次搜索前后 8 秒，匹配后在该偏移前后 0.5 秒复核。DSD 使用带限 PCM。"),
            说明 = UiLanguage.T("偏移为乙减甲，正值表示乙更晚。电平差为乙相对甲的 RMS 差值。残差为逐段校准增益及极性后相对信号的能量比，下限 -120 dB。"),
            限制 = UiLanguage.T("仅反映抽样片段的低中频相似程度。无法证明母带来源、原生规格或音质优劣。左右声道相互抵消、重复节奏和过短片段会影响匹配。"),
            每段秒数 = tested == 0 ? 0 : Math.Round((double)size / Rate, 3),
            检查片段数 = tested, 有效片段数 = hits.Count, 静音或过短 = quiet, 存在多个近似峰 = ambiguous,
            偏移中位数毫秒 = enough ? Median(h => h.Delay) : (double?)null,
            偏移极差毫秒 = enough ? Math.Round(range, 3) : (double?)null,
            电平差中位数dB = enough ? Median(h => h.Level) : (double?)null,
            已对齐片段 = hits.Select(h => new
            {
                甲起点秒 = Math.Round(h.A, 4), 乙起点秒 = Math.Round(h.B, 4),
                偏移毫秒 = Math.Round(h.Delay, 3), 相关系数 = Math.Round(h.Correlation, 6),
                电平差dB = Math.Round(h.Level, 2),
                残差dB = Math.Round(10 * Math.Log10(Math.Max(1e-12, 1 - h.Correlation * h.Correlation)), 2)
            }).ToArray()
        };

        double Median(Func<Match, double> selector)
        {
            var values = hits.Select(selector).Order().ToArray();
            return Math.Round((values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2, 3);
        }
    }

    // Always omit filter edges. Work is bounded by the requested segment rather
    // than the file length. Read both formats with the same physical passband.
    private static double[] Clip(WaveStream stream, double start, int count, out double origin)
    {
        var f = stream.WaveFormat;
        int sr = f.SampleRate, stride = f.BlockAlign, width = f.BitsPerSample / 8;
        if (sr is < Rate or > 384000 || f.Channels is < 1 or > 8 || stride != f.Channels * width || width is < 1 or > 4)
            throw new NotSupportedException(UiLanguage.T("对比支持 12～384 kHz、最多 8 声道的 PCM 解码数据"));
        bool floating = PcmData.IsFloat(f);
        int radius = (int)Math.Ceiling(14d * sr / Rate);
        long frame = Math.Max(0, (long)Math.Round(start * sr) - radius);
        origin = (frame + radius) / (double)sr;
        if (frame >= stream.Length / stride) return [];
        stream.Position = frame * stride;
        origin = (stream.Position / stride + radius) / (double)sr;
        int wanted = (int)Math.Ceiling((double)count * sr / Rate) + 2 * radius;
        var mono = new double[wanted];
        var bytes = new byte[8192 * stride];
        int used = 0;
        while (used < wanted)
        {
            int n = stream.Read(bytes, 0, Math.Min(8192, wanted - used) * stride);
            if (n == 0) break;
            if (n % stride != 0) throw new InvalidDataException(UiLanguage.T("音频帧不完整"));
            for (int i = 0; i < n; i += stride)
            {
                double sum = 0;
                for (int j = 0; j < stride; j += width)
                    sum += PcmData.Sample(bytes.AsSpan(i + j), width, floating, out _);
                mono[used++] = sum / f.Channels;
            }
        }
        int available = (int)Math.Max(0, (long)(used - 2 * radius) * Rate / sr);
        var result = new double[Math.Min(available, count)];
        var phases = new double[512][];
        for (int i = 0; i < result.Length; i++)
        {
            long pos = (long)i * sr;
            int at = (int)(pos / Rate);
            int phase = (int)(pos % Rate * phases.Length / Rate);
            var taps = phases[phase] ??= Kernel(radius, (double)phase / phases.Length, 8000d / sr);
            double value = 0;
            for (int j = 0; j < taps.Length; j++) value += taps[j] * mono[at + j];
            result[i] = value;
        }
        return result;
    }

    // Centered Blackman-windowed sinc. Fractional delay is applied only to the
    // final fit so the search itself remains a single FFT cross-correlation.
    private static double[] Kernel(int radius, double phase, double cutoff)
    {
        var taps = new double[2 * radius + 1];
        double total = 0;
        for (int i = -radius; i <= radius; i++)
        {
            double x = i - phase, a = Math.PI * x / radius;
            double sinc = x == 0 ? cutoff : Math.Sin(Math.PI * cutoff * x) / (Math.PI * x);
            if (Math.Abs(x) < radius)
                total += taps[radius + i] = sinc * (.42 + .5 * Math.Cos(a) + .08 * Math.Cos(2 * a));
        }
        for (int i = 0; i < taps.Length; i++) taps[i] /= total;
        return taps;
    }

    private static double Energy(double[] x)
    {
        double mean = x.Average(), e = 0;
        for (int i = 0; i < x.Length; i++)
        {
            x[i] -= mean;
            e += x[i] * x[i];
        }
        return e;
    }

    // Double precision twiddles are needed for long searches (up to 2^18).
    private static void Transform(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (j <= i) continue;
            (re[i], re[j]) = (re[j], re[i]);
            (im[i], im[j]) = (im[j], im[i]);
        }
        for (int half = 1; half < n; half *= 2)
        {
            var (s, c) = Math.SinCos(-Math.PI / half);
            for (int block = 0; block < n; block += 2 * half)
            {
                double wr = 1, wi = 0;
                for (int a = block, b = block + half; a < block + half; a++, b++)
                {
                    double r = wr * re[b] - wi * im[b];
                    double t = wr * im[b] + wi * re[b];
                    re[b] = re[a] - r; im[b] = im[a] - t;
                    re[a] += r; im[a] += t;
                    (wr, wi) = (wr * c - wi * s, wi * c + wr * s);
                }
            }
        }
    }

    private static Match? Find(double[] x, double[] y, double start, double anchor, ref int ambiguous)
    {
        if (y.Length < x.Length) return null;
        double ex = Energy(x);
        if (Energy(y) < SignalFloor * x.Length) return null;
        int len = 1 << (int)Math.Ceiling(Math.Log2(y.Length));
        var a = new double[len];
        var b = new double[len];
        x.CopyTo(a, 0); y.CopyTo(b, 0);
        Transform(a, b);
        // Unpack two real transforms, then apply a forward FFT to the conjugated
        // cross-spectrum. Its real output (divided by len) is the dot product.
        for (int i = 0; i <= len / 2; i++)
        {
            int j = (len - i) % len;
            double xr = (a[i] + a[j]) / 2, xi = (b[i] - b[j]) / 2;
            double yr = (b[i] + b[j]) / 2, yi = (a[j] - a[i]) / 2;
            a[i] = a[j] = (xr * yr + xi * yi) / len;
            b[i] = (xi * yr - xr * yi) / len;
            b[j] = -b[i];
        }
        Transform(a, b);
        // Only full overlaps are valid. Normalize each candidate by its local
        // variance so a louder section does not win against the exact match.
        var scores = new double[y.Length - x.Length + 1];
        double sum = 0, squares = 0;
        int best = 0;
        for (int j = 0; j < y.Length; j++)
        {
            sum += y[j]; squares += y[j] * y[j];
            int i = j + 1 - x.Length;
            if (i < 0) continue;
            double ey = squares - sum * sum / x.Length;
            if (ey > SignalFloor * x.Length)
                scores[i] = Math.Abs(a[i]) / Math.Sqrt(ex * ey);
            if (scores[i] > scores[best]) best = i;
            sum -= y[i]; squares -= y[i] * y[i];
        }
        if (scores[best] < .55) return null;
        for (int i = 0; i < scores.Length; i++)
            if (Math.Abs(best - i) > Rate / 50 && scores[i] >= .97 * scores[best])
            {
                ambiguous++;
                return null;
            }
        // Sub-sample alignment, important for comparing unrelated sample grids.
        // Refine the peak with direct, double-precision local correlations.
        const int r = 16;
        var local = new double[2 * r + 1];
        for (int k = -r; k <= r; k++)
            for (int i = r; i < x.Length - r; i++) local[r + k] += x[i] * y[best + i + k];
        double Peak(double d)
        {
            var taps = Kernel(r, d, 1);
            double v = 0;
            for (int i = 0; i < taps.Length; i++) v += taps[i] * local[i];
            return Math.Abs(v);
        }
        double l = -.6, h = .6;
        for (int i = 0; i < 24; i++)
        {
            double p = (2 * l + h) / 3, q = (l + 2 * h) / 3;
            if (Peak(p) > Peak(q)) h = q; else l = p;
        }
        double shift = (l + h) / 2;
        if (Peak(0) >= Peak(shift)) shift = 0;
        var kernel = Kernel(r, shift, 1);
        double sx = 0, sy = 0, xx = 0, xy = 0, yy = 0;
        for (int i = r; i < x.Length - r; i++)
        {
            double v = 0;
            for (int k = -r; k <= r; k++) v += kernel[r + k] * y[best + i + k];
            sx += x[i]; sy += v;
            xx += x[i] * x[i]; yy += v * v; xy += x[i] * v;
        }
        int n = x.Length - 2 * r;
        xx -= sx * sx / n; yy -= sy * sy / n; xy -= sx * sy / n;
        if (Math.Min(xx, yy) < n * SignalFloor) return null;
        double corr = Math.Clamp(xy / Math.Sqrt(xx * yy), -1, 1);
        if (!double.IsFinite(corr) || Math.Abs(corr) < .75) return null;
        return new Match(start, anchor + (best + shift) / Rate, corr, 10 * Math.Log10(yy / xx));
    }
}
