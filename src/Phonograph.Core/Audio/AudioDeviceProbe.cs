// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Phonograph.Audio;

public sealed class OutputDeviceInfo
{
    public string Id { get; set; }
    public string Name { get; set; }
    public bool IsDefault { get; set; }
    public string MixFormat { get; set; }
    public int MixSampleRate { get; set; }
    public List<int> ExclusiveRates { get; } = new();
    public List<int> ExclusiveDepths { get; } = new();
    internal Dictionary<int, List<PcmFormat>> Formats { get; } = new();
    public bool SupportsExclusive => Formats.Count > 0;
    public bool SupportsExclusiveFormat(int rate, int depth) =>
        Formats.TryGetValue(rate, out var formats) && formats.Any(f => f.Precision >= depth);
    public string Describe()
    {
        var groups = Formats.GroupBy(pair => string.Join(" / ", pair.Value.Select(f => f.Float ? "32 位浮点" :
            f.Valid == f.Width ? $"{f.Valid} 位" : $"{f.Valid} 位（{f.Width} 位容器）").Distinct()));
        var lines = groups.Select(g => string.Join("、", g.Select(p => (p.Key / 1000d).ToString("0.###"))) + " kHz\n" + g.Key);
        return SupportsExclusive ? "双声道独占支持\n" + string.Join("\n", lines) : "本次未检测到可用的双声道独占格式";
    }
}

public static class AudioDeviceProbe
{
    private static readonly int[] Rates = { 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000 };

    internal static IEnumerable<PcmFormat> Candidates(int rate, int channels)
    {
        int mask = channels == 2 ? 3 : channels == 1 ? 4 : (1 << channels) - 1;
        foreach (int depth in new[]{16,24,32})
        {
            yield return new PcmFormat(new WaveFormat(rate, depth, channels));
            yield return PcmFormat.Extended(rate, channels, depth, depth, mask);
            if (depth == 24) yield return PcmFormat.Extended(rate, channels, 32, 24, mask);
        }
        yield return new PcmFormat(WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
        yield return PcmFormat.Extended(rate, channels, 32, 32, mask, true);
    }

    private static bool Accepts(AudioClient client, PcmFormat f)
    {
        try { return client.IsFormatSupported(AudioClientShareMode.Exclusive, f.Format); }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    internal static List<PcmFormat> Matches(MMDevice device, PcmFormat source)
    {
        using var client = device.AudioClient;
        // Probe the exact structure that will be passed to Init. Do not let an unrelated
        // positive probe (e.g. float32) stand in for a different PCM layout.
        return Candidates(source.Format.SampleRate, source.Format.Channels)
            .Where(f => Accepts(client, f))
            .OrderBy(f => source.SameSamples(f) ? 0 :
                !f.Float && f.Valid >= source.Valid ? 1 :
                f.Float && source.Precision <= 24 ? 2 : 3)
            .ThenBy(f => f.Valid >= source.Valid ? f.Valid : 64 - f.Precision)
            .ToList();
    }

    public static List<OutputDeviceInfo> Enumerate()
    {
        var result = new List<OutputDeviceInfo>();
        using var en = new MMDeviceEnumerator();
        string defaultId = null;
        try { using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); defaultId = d.ID; }
        catch { }
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        using (d)
        {
            var info = new OutputDeviceInfo { Id = d.ID, Name = d.FriendlyName, IsDefault = d.ID == defaultId };
            result.Add(info);
            try
            {
                using var client = d.AudioClient;
                info.MixFormat = new PcmFormat(client.MixFormat).Describe;
                info.MixSampleRate = client.MixFormat.SampleRate;
                foreach (int rate in Rates)
                {
                    var accepted = Candidates(rate, 2).Where(f => Accepts(client, f)).ToList();
                    if (accepted.Count == 0) continue;
                    info.Formats.Add(rate, accepted);
                    info.ExclusiveRates.Add(rate);
                    foreach (var fmt in accepted)
                        if (!info.ExclusiveDepths.Contains(fmt.Valid)) info.ExclusiveDepths.Add(fmt.Valid);
                }
                info.ExclusiveDepths.Sort();
            }
            catch { info.MixFormat ??= "不可用"; }
        }
        return result;
    }

    public static MMDevice GetDevice(string id)
    {
        using var en = new MMDeviceEnumerator();
        return string.IsNullOrEmpty(id) ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : en.GetDevice(id);
    }

    public static bool CanPlayExclusive(MMDevice device, int sampleRate, int bitDepth, int channels, bool isFloat = false)
    {
        if (device == null) return false;
        var source = new PcmFormat(isFloat ? WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels)
            : new WaveFormat(sampleRate, bitDepth, channels));
        return Matches(device, source).Any(f => f.Precision >= source.Precision);
    }
}
