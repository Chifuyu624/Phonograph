// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;
using Phonograph.Audio.Dsd;

namespace Phonograph.Audio
{
    /// <summary>PCM sources retain their native precision. Compressed WAV and
    /// other Windows codecs use Media Foundation's decoded PCM stream.</summary>
    public static class AudioDecoderFactory
    {
        /// <summary>本播放器声明支持的扩展名。</summary>
        public static readonly string[] SupportedExtensions =
        {
            ".flac", ".wav", ".m4a", ".aac", ".mp3", ".wma", ".aif", ".aiff", ".alac",
            ".dsf", ".dff",
        };

        /// <summary>DSD 转 PCM 的目标采样率。176.4kHz 与 44.1kHz 家族整数对齐。</summary>
        public const int DsdPcmRate = 176400;

        public static bool IsSupported(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            foreach (string s in SupportedExtensions)
            {
                if (string.Equals(s, ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>打开一个文件，返回 WaveStream 与实际规格。</summary>
        public static WaveStream Open(string path, out AudioSpec spec)
        {
            spec = null;
            if (!File.Exists(path)) throw new FileNotFoundException("文件不存在", path);

            string ext = Path.GetExtension(path).ToLowerInvariant();

            if (ext == ".mp3")
            {
                try
                {
                    var mp3 = new Mp3PcmReader(path);
                    spec = SpecFromFormat(mp3.WaveFormat, SampleKind.Lossy);
                    mp3.CopyBitRate(spec);
                    return mp3;
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException)
                {
                    // Retain the system decoder for streams the MPEG reader cannot open.
                    return OpenWithMediaFoundation(path, out spec);
                }
            }

            if (ext is ".dsf" or ".dff")
            {
                var reader = new DsfPcmReader(path, DsdPcmRate);
                var header = reader.Header;
                spec = new AudioSpec
                {
                    SampleRate = reader.WaveFormat.SampleRate,
                    BitDepth = 32,
                    Channels = reader.WaveFormat.Channels,
                    DsdRate = header.SampleRate,
                    DsdMultiplier = header.SampleRate / 44100,
                    Kind = SampleKind.Dsd,
                };
                return reader;
            }

            if (ext == ".flac")
            {
                try
                {
                    var flac = new FlacPcmReader(path);
                    spec = SpecFromFormat(flac.WaveFormat, SampleKind.Lossless);
                    spec.BitDepth = flac.SourceBits;
                    return flac;
                }
                catch (NotSupportedException)
                {
                    // STREAMINFO may omit the total sample count.
                    return OpenWithMediaFoundation(path, out spec);
                }
            }

            if (ext == ".wav")
            {
                NativeWavReader wav = null;
                try
                {
                    wav = new NativeWavReader(path);
                    var pcm = new PcmFormat(wav.WaveFormat);
                    spec = SpecFromFormat(wav.WaveFormat, SampleKind.Lossless);
                    spec.BitDepth = pcm.Valid;
                    return wav;
                }
                catch (Exception ex) when (ex is NotSupportedException or FormatException or InvalidDataException)
                {
                    wav?.Dispose();
                }
            }

            return OpenWithMediaFoundation(path, out spec);
        }

        private sealed class NativeWavReader : WaveFileReader
        {
            private readonly WaveFormat _format;
            public NativeWavReader(string path) : base(path)
            {
                // WaveFileReader returns raw extra bytes for WAVE_FORMAT_EXTENSIBLE.
                // Preserve the subtype, channel mask, container and valid bit depth.
                if (base.WaveFormat is not WaveFormatExtraData raw ||
                    raw.Encoding != WaveFormatEncoding.Extensible || raw.ExtraSize < 22) return;
                var ptr = WaveFormat.MarshalToPtr(raw);
                try { _format = WaveFormat.MarshalFromPtr(ptr); }
                finally { Marshal.FreeHGlobal(ptr); }
            }

            public override WaveFormat WaveFormat => _format ?? base.WaveFormat;
        }

        /// <summary>Open an independent decoder so the playing source is never
        /// accessed by a second thread during a seek.</summary>
        public static WaveStream OpenAt(string path, TimeSpan position, out AudioSpec spec,
            Func<bool> cancelled = null)
        {
            if (cancelled?.Invoke() == true) throw new OperationCanceledException();
            var reader = Open(path, out spec);
            try
            {
                position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, reader.TotalTime.Ticks));
                if (position != TimeSpan.Zero)
                {
                    if (reader is FlacPcmReader or NativeWavReader or Mp3PcmReader)
                    {
                        var format = reader.WaveFormat;
                        long frame = (long)Math.Round(position.TotalSeconds * format.SampleRate);
                        reader.Position = Math.Min(reader.Length, frame * format.BlockAlign);
                    }
                    else reader.CurrentTime = position;
                }
                if (cancelled?.Invoke() == true) throw new OperationCanceledException();
                return reader;
            }
            catch { reader.Dispose(); throw; }
        }

        private static WaveStream OpenWithMediaFoundation(string path, out AudioSpec spec)
        {
            var reader = new MediaFoundationReader(path);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            bool lossy = ext == ".mp3" || ext == ".aac" || ext == ".m4a" || ext == ".wma";
            spec = SpecFromFormat(reader.WaveFormat,
                lossy ? SampleKind.Lossy : SampleKind.Lossless);
            return reader;
        }

        private static AudioSpec SpecFromFormat(WaveFormat wf, SampleKind kind)
        {
            return new AudioSpec
            {
                SampleRate = wf.SampleRate,
                BitDepth = wf.BitsPerSample > 0 ? wf.BitsPerSample : 16,
                Channels = wf.Channels,
                Kind = kind,
            };
        }

        /// <summary>
        /// 判断某个格式在本机能否播放（不抛异常，供界面标注"可播放/不支持"）。
        /// </summary>
        public static bool CanDecode(string path)
        {
            try
            {
                using (var r = Open(path, out AudioSpec _)) { return r != null; }
            }
            catch { return false; }
        }
    }
}
