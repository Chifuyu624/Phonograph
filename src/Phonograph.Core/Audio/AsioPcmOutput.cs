// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.Asio;

namespace Phonograph.Audio;

// Verified covers only the software transfer from the float relay to the ASIO
// channel buffers. It cannot establish the precision of the hardware behind them.
internal sealed class AsioPcmOutput
{
    public bool Verified { get; }
    public int Bits { get; }
    public int Precision { get; }
    public string Description { get; }

    private AsioPcmOutput(string description, int bits = 0, bool floating = false)
    {
        Description = description;
        Bits = bits;
        Precision = floating ? 24 : bits;
        Verified = bits != 0;
    }

    // Called once after Init and before Play. NAudio 2.2.1 exposes the stream
    // format but not the individual channel formats or a public output hook.
    // It selects its converter from channel 0 before switching sample rate.
    public static AsioPcmOutput Configure(AsioOut output, int channels)
    {
        var unknown = new AsioPcmOutput("ASIO 输出格式未验证");
        var type = typeof(AsioOut);
        if (output == null || output.PlaybackState != PlaybackState.Stopped ||
            type.Assembly.GetName().Version != new Version(2, 2, 1, 0))
            return unknown;

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        if (type.GetField("driver", flags)?.GetValue(output) is not AsioDriverExt driver ||
            driver.Capabilities?.OutputChannelInfos is not { } info ||
            type.GetField("sourceStream", flags)?.GetValue(output) is not IWaveProvider source ||
            output.OutputWaveFormat is not { } format)
            return unknown;

        int offset = output.ChannelOffset;
        var input = source.WaveFormat;
        if (channels <= 0 || channels != output.NumberOfOutputChannels || channels != format.Channels ||
            channels != input.Channels || offset < 0 || offset > info.Length - channels)
            throw new NotSupportedException("ASIO 输出声道与音源不匹配");
        if (input.SampleRate != format.SampleRate || format.SampleRate != driver.Capabilities.SampleRate)
            throw new NotSupportedException("ASIO 驱动采样率与输出不匹配");
        var sampleType = info[offset].type;
        for (int i = offset; i < offset + channels; i++)
            if (info[i].isInput || info[i].channel != i || info[i].type != sampleType)
                throw new NotSupportedException("ASIO 各输出声道格式不一致");

        int bits = sampleType switch
        {
            AsioSampleType.Int16LSB => 16,
            AsioSampleType.Int24LSB => 24,
            AsioSampleType.Int32LSB or AsioSampleType.Float32LSB => 32,
            _ => throw new NotSupportedException("不支持的 ASIO 样本格式 " + sampleType)
        };
        bool floating = sampleType == AsioSampleType.Float32LSB;
        if (format.BitsPerSample != bits || format.Encoding !=
            (floating ? WaveFormatEncoding.IeeeFloat : WaveFormatEncoding.Pcm))
            throw new NotSupportedException("ASIO 缓冲区与驱动报告的样本格式不一致");

        var field = type.GetField("convertor", flags);
        if (field?.GetValue(output) is not Delegate || input.Encoding != WaveFormatEncoding.IeeeFloat ||
            input.BitsPerSample != 32 || output.FramesPerBuffer <= 0)
            return unknown;
        try
        {
            var packer = new Packer(channels, output.FramesPerBuffer, bits, floating);
            Action<IntPtr, IntPtr[], int, int> write = packer.Write;
            field.SetValue(output, write.Method.CreateDelegate(field.FieldType, packer));
        }
        catch (Exception ex) when (ex is ArgumentException or MemberAccessException)
        {
            // Leave the original converter installed if its contract changes.
            return unknown;
        }
        return new AsioPcmOutput($"{sampleType} · {channels} 声道", bits, floating);
    }

    // The driver supplies a separate buffer per channel. Allocate the temporary
    // arrays once at Init, keeping reflection and allocation out of the callback.
    private sealed class Packer
    {
        private readonly float[] _samples;
        private readonly byte[] _channel;
        private readonly int _channels;
        private readonly int _stride;
        private readonly double _scale;
        private readonly bool _floating;

        public Packer(int channels, int frames, int bits, bool floating)
        {
            _channels = channels;
            _stride = bits / 8;
            _floating = floating;
            _scale = 1L << (bits - 1);
            _samples = new float[checked(channels * frames)];
            _channel = new byte[checked(frames * _stride)];
        }

        public void Write(IntPtr input, IntPtr[] outputs, int channels, int frames)
        {
            if (channels != _channels || frames <= 0 || frames > _samples.Length / channels ||
                input == IntPtr.Zero || outputs == null || outputs.Length < channels)
                return;
            int length = channels * frames;
            Marshal.Copy(input, _samples, 0, length);
            for (int c = 0; c < channels; c++)
            {
                if (outputs[c] == IntPtr.Zero) continue;
                for (int i = c, j = 0; i < length; i += channels, j += _stride)
                {
                    float value = float.IsFinite(_samples[i]) ? _samples[i] : 0;
                    if (_floating)
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(_channel.AsSpan(j), value);
                        continue;
                    }
                    // Invert the PCM decoder's power-of-two scale exactly. An
                    // INT_MAX multiplier would move almost every nonzero sample.
                    int v = (int)Math.Clamp(Math.Round(value * _scale), -_scale, _scale - 1);
                    _channel[j] = (byte)v;
                    _channel[j + 1] = (byte)(v >> 8);
                    if (_stride >= 3) _channel[j + 2] = (byte)(v >> 16);
                    if (_stride == 4) _channel[j + 3] = (byte)(v >> 24);
                }
                Marshal.Copy(_channel, 0, outputs[c], frames * _stride);
            }
        }
    }
}
