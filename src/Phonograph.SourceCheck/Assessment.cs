// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
namespace Phonograph.SourceCheck;

internal static class Assessment
{
    public static bool Active(int[] db) => db.Skip(2).Take(70).Count(d => d >= -86) >= 8;

    private static int Median(int[] db, int start, int count)
    {
        Span<int> tmp = stackalloc int[count];
        db.AsSpan(start,count).CopyTo(tmp);
        tmp.Sort();
        return tmp[count / 2];
    }

    // A local step has to recur at the same frequency in independent windows.
    // Smooth slopes, one loud partial, or an ultrasonic noise floor are not proof.
    public static void Classify(Track t)
    {
        var active = t.Windows.Where(w=>Active(w.Db)).ToArray();
        bool dsd = t.Format.StartsWith("DSD",StringComparison.Ordinal);
        bool converted = t.Bits == 0;
        if (t.Padding > 0)
            t.Notes.Add(string.Format(UiLanguage.T("已逐帧核对全部声道，{0} 位有效字段中最低 {1} 位始终为零。数值可用 {2} 位整数无损表示，无法据此反推录音设备。"), t.Bits, t.Padding, t.Bits - t.Padding));
        if (active.Length < 4)
        {
            t.Summary = t.Padding > 0 ? UiLanguage.T("全曲低位恒零") : UiLanguage.T("可用宽频片段不足");
            if (t.Padding > 0) t.Status = "review";
            t.Notes.Add(string.Format(UiLanguage.T("仅 {0} 个片段满足能量和频带条件，静音、单音或短片段不判断来源。"), active.Length));
            return;
        }
        int limit = t.Spectrum.Length;
        // Exclude the source's own Nyquist transition. A cutoff at 46 kHz in a
        // 96 kHz file is expected for many antialiasing filters.
        int maxBin = Math.Min(t.Rate <= 48000 ? (int)(limit * .84) : Math.Min(490, (int)(limit * .92)), limit - 18);
        int best = 0, bestVotes = 0, medianDrop = 0;
        double winning = 0;
        bool uncertain = false;
        if (dsd && active.Length >= 12) DsdVariation(t, active);
        int groups = t.Windows.Count >= 30 ? 3 : 1;
        int[] counts = new int[groups], votes = new int[groups];
        var parts = t.Windows.Select((w,i)=>(w,part:i%groups)).Where(pair => Active(pair.w.Db)).ToArray();
        foreach (var pair in parts) counts[pair.part]++;
        for (int b=135; b<=maxBin; b++)
        {
            List<int> drops = [];
            Array.Clear(votes);
            foreach (var (slice,part) in parts)
            {
                var db = slice.Db;
                int before = Median(db,b-9,7);
                int after = Median(db,b+2,7);
                int edge = Median(db,b-4,3)-Median(db,b+1,3);
                int prior = Median(db,b-17,7);
                int tail = Median(db,b+9,7);
                if (before < -111 || before-after < 19 || edge < 10 ||
                    before-tail < 13 || prior-before > 12 || before > prior+13) continue;
                drops.Add(before-after);
                votes[part]++;
            }
            var repetitions = 0;
            for (int g=0;g<groups;g++)
                if (votes[g] >= 4 && votes[g]*2 >= counts[g]) repetitions++;
            bool borderline = groups > 1 && (drops.Count * 2 < active.Length || repetitions < 2);
            if (drops.Count < 4 || (groups == 1 && drops.Count * 2 < active.Length)
                || (borderline && repetitions == 0 && drops.Count * 2 < active.Length)) continue;
            drops.Sort();
            int drop = drops[drops.Count/2];
            double score = drops.Count + Math.Min(drop,70)*0.09 + Math.Min(55,
                Median(t.Spectrum,b-4,3)-Median(t.Spectrum,b+1,3))*0.06;
            if(!borderline) score += 100;
            if(score > winning)
            {
                winning = score; best = b; bestVotes = drops.Count; medianDrop = drop; uncertain = borderline;
            }
        }
        if (best > 0)
        {
            t.Cutoff = best * Spectra.BinHz;
            t.Notes.Add(string.Format(UiLanguage.T("约 {0} kHz 出现陡降，在 {1} 个有效片段中有 {2} 个重现。两侧频带的典型落差为 {3} dB。"), (best/10.0).ToString("0.0"), active.Length, bestVotes, medianDrop));
            string text = best switch
            {
                >=203 and <=222 => UiLanguage.T("该位置接近 44.1 kHz 音源的带宽上限。"),
                >=226 and <=242 => UiLanguage.T("该位置接近 48 kHz 音源的带宽上限。"),
                <= 180 => UiLanguage.T("可能存在限带或有损编码历史，无法从边界辨认具体编码。"),
                _ => UiLanguage.T("可见限带特征。")
            };
            t.Notes.Add(text + UiLanguage.T("较低带宽的母带、录音链或后期低通也会留下类似边界，不能据此断言升频。"));
            if (uncertain && t.Padding == 0)
            {
                t.Notes.Add(UiLanguage.T("把抽样点按先后顺序轮流分入三组，全部有效片段与至少两组都要有半数重现。该边界未通过交叉复核。"));
                t.Summary = string.Format(UiLanguage.T("{0} kHz 局部陡降 · 复核不稳定"), (best/10d).ToString("0.0"));
                return;
            }
        }
        if (t.Padding > 0 || best > 0)
        {
            t.Status = "review";
            t.Summary = (t.Padding > 0 ? string.Format(UiLanguage.T("低 {0} 位恒零"), t.Padding) : "")
                + (t.Padding > 0 && best > 0 ? " · " : "") + (best > 0 ? string.Format(UiLanguage.T("{0} kHz 陡降"), (best/10d).ToString("0.0")) : "");
            return;
        }
        // Do not certify DSD or PCM just because noise occupies the upper band.
        if (dsd || converted)
        {
            t.Summary = dsd ? UiLanguage.T("无法确定 DSD 来源") : UiLanguage.T("仅观察解码频谱");
            t.Notes.Add(UiLanguage.T("没有检出重复的陡降边界，不能排除重采样。"));
            return;
        }
        int probe = t.Rate > 54000 ? 245 : 145;
        if (limit < probe+15 || active.Count(s=>Median(s.Db,probe,15)>-107)<Math.Max(3,(active.Length+3)/4))
        {
            t.Summary = UiLanguage.T("高频信息有限");
            t.Notes.Add(UiLanguage.T("可用高频能量偏低，未定位到稳定的突变。自然衰减也可能产生这种谱形。"));
            return;
        }
        t.Status = "clear";
        t.Summary = UiLanguage.T("未见明显异常");
        t.Notes.Add(UiLanguage.T("抽样未见持续陡降。加抖动、音量处理或重采样可能掩盖原始精度。"));
    }

    private static void DsdVariation(Track t, Slice[] active)
    {
        // Band medians resist individual tones. Describe temporal variation
        // without assuming high-frequency energy is music, or assigning origin.
        var upper = active.Select(w=>Median(w.Db,245,25)).Order().ToArray();
        var noise = active.Select(w=>Median(w.Db,800,100)).Order().ToArray();
        static int Span(int[] x) => x[(int)(.85*(x.Length-1))] - x[(int)(.15*(x.Length-1))];
        t.Notes.Add(string.Format(UiLanguage.T("各段 24.5–27 kHz 电平变化约 {0} dB，80–90 kHz 约 {1} dB（分带中位数的第 15 至 85 百分位差）。随时间变化的高频也可能来自转录或处理。"), Span(upper), Span(noise)));
    }
}
