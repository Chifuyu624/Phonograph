// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.Asio;
// No driver instance or audio device. Recreate AsioOut's initialized managed
// fields so the actual NAudio 2.2.1 driver_BufferUpdate method can be exercised.
sealed class FakeAsio : IDisposable
{
    public readonly AsioOut Output;
    public readonly AsioDriverCapability Caps;
    public readonly IntPtr[] Buffers;
    public readonly int Bits;
    private readonly Action<IntPtr[],IntPtr[]> _update;
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static T Empty<T>() where T : class
    {
        T result = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(result);
        return result;
    }
    public FakeAsio(IWaveProvider source, AsioSampleType kind, int frames, int offset)
    {
        Output = Empty<AsioOut>();
        var driver = Empty<AsioDriverExt>();
        var format = source.WaveFormat;
        int channels = format.Channels;
        Bits = kind switch { AsioSampleType.Int16LSB => 16, AsioSampleType.Int24LSB => 24, _ => 32 };
        Caps = new AsioDriverCapability {
            OutputChannelInfos = Enumerable.Range(0,channels + offset).Select(i=>new AsioChannelInfo{type=kind,channel=i}).ToArray(),
            NbOutputChannels=channels + offset,
            SampleRate=format.SampleRate
        };
        typeof(AsioDriverExt).GetField("capability", Private).SetValue(driver, Caps);
        var original = typeof(AsioOut).Assembly.GetType("NAudio.Wave.Asio.AsioSampleConvertor")
            .GetMethod("SelectSampleConvertor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(null,new object[]{format,kind});
        void Set(string field, object value) => typeof(AsioOut).GetField(field, Private).SetValue(Output, value);
        Set("driver", driver);
        Set("sourceStream",source);
        Set("isInitialized",true);
        Set("nbSamples",frames);
        Set("convertor",original);
        Set("waveBuffer",new byte[frames * format.BlockAlign]);
        Set("<NumberOfOutputChannels>k__BackingField",channels);
        Set("<ChannelOffset>k__BackingField",offset);
        Set("<OutputWaveFormat>k__BackingField", kind == AsioSampleType.Float32LSB ? format : new WaveFormat(format.SampleRate, Bits, channels));
        _update = typeof(AsioOut).GetMethod("driver_BufferUpdate", Private).CreateDelegate<Action<IntPtr[],IntPtr[]>>(Output);
        Buffers = new IntPtr[channels];
        for(int i = 0; i < channels; i++)
        {
            Buffers[i] = Marshal.AllocHGlobal(frames * (Bits / 8) + 8);
            Marshal.WriteInt64(Buffers[i], frames * (Bits / 8), -1);
        }
    }
    public void Update() => _update(Array.Empty<IntPtr>(), Buffers);
    public void Dispose() { foreach(var buffer in Buffers) Marshal.FreeHGlobal(buffer); }
}
