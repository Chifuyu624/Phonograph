// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Numerics;

namespace Phonograph.SourceCheck;

// Welch averaged one-sided power in 100 Hz bands. Combine *powers* across
// channels: a stereo signal out of phase must not disappear in a mono sum.
internal sealed class Spectra
{
    public const int BinHz = 100;
    private readonly int n, bins;
    private readonly double[] window, cos, sin;
    private readonly int[] swapped, band;
    private readonly double norm;
    private readonly double[] re, im;
    public int Block => n;

    public Spectra(int rate)
    {
        n = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1024,rate / 25));
        bins = Math.Min(960, rate / (2 * BinHz));
        window = new double[n];
        cos = new double[n/2]; sin = new double[n/2];
        re = new double[n]; im = new double[n];
        swapped = new int[n]; band = new int[n/2];
        double squares = 0;
        for (int i=0; i<n; i++)
        {
            double t = Math.Tau * i / n;
            window[i] = 0.35875 - 0.48829 * Math.Cos(t) + 0.14128 * Math.Cos(2*t) - 0.01168 * Math.Cos(3*t);
            squares += window[i] * window[i];
            swapped[i] = (swapped[i>>1] >> 1) | ((i&1)*(n>>1));
            if (i < n/2)
            {
                cos[i] = Math.Cos(t); sin[i] = -Math.Sin(t);
                band[i] = (int)((long)i * rate / (n * BinHz));
            }
        }
        norm = 2d / (n * squares);
    }

    public double[] Measure(double[][] samples)
    {
        var power = new double[bins];
        int count = 0;
        foreach (var x in samples)
        for (int i = 0; i + n <= x.Length; i += n/2)
        {
            count++;
            Array.Clear(im);
            for (int j=0; j<n; j++) re[swapped[j]] = x[i+j] * window[j];
            for (int h=1; h<n; h*=2)
            {
                int step = n / (2*h);
                for (int p=0; p<n; p+=2*h)
                for (int a=p, k=0; a<p+h; a++, k+=step)
                {
                    int b = a+h;
                    double u = re[b]*cos[k] - im[b]*sin[k];
                    double v = im[b]*cos[k] + re[b]*sin[k];
                    re[b] = re[a]-u; im[b] = im[a]-v;
                    re[a] += u; im[a] += v;
                }
            }
            for (int k=1; k<n/2 && band[k]<bins; k++)
                power[band[k]] += re[k]*re[k]+im[k]*im[k];
        }
        for (int i=0; i<bins; i++) power[i] *= norm / count;
        return power;
    }
    public static int[] Db(double[] power) =>
        Array.ConvertAll(power, p => (int)Math.Round(10*Math.Log10(Math.Max(1e-18,p))));
}

internal record Slice(double Time, int[] Db);

internal sealed class Track
{
    public string Title {get;set;} = "";
    public string Artist {get;set;} = "";
    public string Album {get;set;} = "";
    public string File {get;set;} = "";
    public string Format {get;set;} = "";
    public string Status {get;set;} = "uncertain";
    public string Summary {get;set;} = "";
    public List<string> Notes {get;set;} = [];
    public int Rate {get;set;}
    public int Bits {get;set;}
    public int Channels {get;set;}
    public double Duration {get;set;}
    public int Padding {get;set;}
    public int Cutoff {get;set;}
    public int BinHz => Spectra.BinHz;
    public int[] Spectrum {get;set;} = [];
    public List<Slice> Windows {get;set;} = [];

    public static Track Analyze(string path, int windows, CancellationToken token)
    {
        var t = new Track {Format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant()};
        using var input = AnalysisInput.Open(path);
        t.Rate = input.OriginalRate;
        t.Bits = input.Converted ? 0 : input.Bits;
        t.Channels = input.Channels;
        if(input.IsDsd)t.Format = $"DSD{input.OriginalRate/44100}";
        t.Floating = !input.Converted && input.Floating;
        var meter = new Spectra(input.Rate);
        t.Duration = Math.Round(input.Length / (double)input.Rate,3);
        int length = (int)Math.Min(5 * meter.Block, input.Length);
        if(length < meter.Block || input.Length < input.Rate/2)
        {
            t.Describe();
            return t;
        }
        int count = (int)Math.Min(windows,input.Length / length);
        double[]? sum = null;
        for (int i=0; i<count; i++)
        {
            token.ThrowIfCancellationRequested();
            long start = (long)Math.Round((input.Length - length) * (i+0.5) / count);
            var power = meter.Measure(input.Read(start,length));
            sum ??= new double[power.Length];
            for (int k=0;k<sum.Length;k++) sum[k] += power[k] / count;
            t.Windows.Add(new(Math.Round((start + length/2d)/input.Rate,3),Spectra.Db(power)));
        }
        t.Spectrum = Spectra.Db(sum!);
        t.SampleMs = length * 1000 / input.Rate;
        if (t.Windows.Any(w => Assessment.Active(w.Db))) t.Padding = input.VerifyPadding(token);
        t.Describe();
        return t;
    }

    public string Language { get;set; } = "";
    public bool Floating { get;set; }
    public int SampleMs { get;set; }

    public void Describe()
    {
        Language = UiLanguage.Code;
        Notes.Clear();
        Status = "uncertain";
        Cutoff = 0;
        if (Format.StartsWith("DSD",StringComparison.Ordinal))
            Notes.Add(UiLanguage.T("直接抽取 DSF 原始位流，独立宽带滤波后观察至 96 kHz。超声区可能以噪声为主，无法据此认证原生 DSD。"));
        else if (Format == "MP3")
            Notes.Add(UiLanguage.T("MP3 使用有损压缩，频带截止可能来自编码器。仅展示解码频谱，不判断升频或原始位深。"));
        else if (Bits == 0)
            Notes.Add(UiLanguage.T("使用系统解码后的频谱。原始位深和编码链未验证，跳过补位检查。"));
        else if (Floating)
            Notes.Add(UiLanguage.T("浮点 PCM 不适用整数补位检测。"));
        if (Windows.Count == 0)
        {
            Summary = UiLanguage.T("音频过短");
            Notes.Add(UiLanguage.T("少于半秒，没有足够的时间片段。"));
            return;
        }
        Notes.Add(string.Format(UiLanguage.T("全曲分散取 {0} 段，每段 {1} 毫秒。声道功率合并，频谱按 100 Hz 分带。"), Windows.Count, SampleMs));
        if (Format == "MP3") Summary = UiLanguage.T("仅观察解码频谱");
        else Assessment.Classify(this);
    }
}
