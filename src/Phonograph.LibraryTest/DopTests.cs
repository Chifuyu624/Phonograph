// SPDX-License-Identifier: GPL-3.0-only
using NAudio.Wave;
using NAudio.Wave.Asio;
using System.Runtime.InteropServices;
using Phonograph.Audio;
using Phonograph.Audio.Dsd;

internal static class DopTests
{
    // Asymmetric bit patterns, different channels, one valid byte in the last block.
    internal static string Fixture(int order, int rate, int tail = 8, int layout = 2)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "test-audio", $"dsd-{order}-{rate}-{tail}-{layout}.dsf");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("DSD "u8);
        writer.Write(28L);
        writer.Write(92L + 16384);
        writer.Write(0L);
        writer.Write("fmt "u8);
        writer.Write(52L);
        foreach (var n in new[] { 1, 0, layout, 2, rate * 16, order }) writer.Write(n);
        writer.Write(32768L + tail);
        writer.Write(4096);
        writer.Write(0);
        writer.Write("data"u8);
        writer.Write(16384L + 12);
        var bytes = new byte[16384];
        for (int i = 0; i < 4096; i += 2)
        {
            bytes[i] = (byte)(order == 1 ? 0x01 : 0x80);
            bytes[i+1] = (byte)(order == 1 ? 0x34 : 0x2c);
            bytes[i+4096] = (byte)(order == 1 ? 0x7f : 0xfe);
            bytes[i+4097] = (byte)(order == 1 ? 0xc0 : 0x03);
        }
        bytes[8192] = (byte)(order == 1 ? 0x02 : 0x40);
        bytes[12288] = (byte)(order == 1 ? 0x08 : 0x10);
        if (tail != 8)
        {
            // Non-zero padding on both channels, intentionally unlike DoP silence.
            bytes[8192] = bytes[8193] = (byte)(order == 1 ? 0x53 : 0xca);
            bytes[12288] = bytes[12289] = (byte)(order == 1 ? 0xe4 : 0x27);
        }
        writer.Write(bytes);
        return path;
    }

    internal static void Run(Action<bool,string> check)
    {
        using var engine = new AudioEngine();
        engine.ConfigureOutput("shared","device",true,128);
        check(engine.DopLimit == 0, "DoP excluded from shared output");
        engine.ConfigureOutput("exclusive","",true,128);
        check(engine.DopLimit == 0, "DoP excluded from default endpoint");
        engine.ConfigureOutput("asio","A",true,128);
        var key = engine.DopDevice;
        engine.AsioDriver = "B";
        engine.RestoreDopPreference(key,128);
        check(engine.DopLimit == 0, "DoP confirmation cannot follow driver changes");
        var spec = new AudioSpec { Kind = SampleKind.Dsd, Channels = 2, DsdRate = 5644800 };
        check(AudioEngine.DopBlockReason(spec,128,1,true)==null &&
            AudioEngine.DopBlockReason(spec,64,1,true)!=null &&
            AudioEngine.DopBlockReason(spec,128,0,true)!=null &&
            AudioEngine.DopBlockReason(spec,128,0.99f,true)!=null &&
            AudioEngine.DopBlockReason(spec,128,1,false)!=null, "DSD limit, mute, gain and opt-in gates");
        spec.DsdRate = 11289600;
        check(AudioEngine.DopBlockReason(spec,128,1,true)=="超过所选 DoP 上限" &&
            AudioEngine.DopBlockReason(spec,256,1,true)==null, "DSD256 requires explicit 256 consent");
        AudioEngine.RequireDopRate(rate => rate == 705600, spec.DsdRate/16);
        bool refused = false, failed = false;
        try { AudioEngine.RequireDopRate(_ => false,705600); }
        catch (NotSupportedException) { refused = true; }
        try { AudioEngine.RequireDopRate(_ => throw new IOException(),705600); }
        catch (InvalidOperationException ex) when (ex.InnerException is IOException) { failed = true; }
        check(refused && failed, "705600 Hz ASIO negative response is distinct from a driver error");
        foreach (int rate in new[] {176400,352800,705600})
        {
            byte[] baseline = null;
            foreach (int order in new[] {1,8})
            {
                string path = Fixture(order,rate);
                using (var pcm = new DsfPcmReader(path))
                {
                    var decoded = new byte[pcm.Length + 4096];
                    check(pcm.Read(decoded,0,decoded.Length) == pcm.Length && pcm.Read(decoded,0,8)==0 &&
                        (baseline==null || baseline.SequenceEqual(decoded)), $"PCM trim and bit order {order} at {rate}");
                    baseline = decoded;
                }
                using (var seek = new DsfPayloadReader(path,rate,TimeSpan.FromSeconds(2047d/rate)))
                {
                    var end = new byte[12];
                    check(seek.Read(end,0,12)==8 && Convert.ToHexString(end)=="802CFE034069106900000000",
                        $"DoP cross-block seek and half frame {order} at {rate}");
                }
                foreach (int width in new[] {24,32})
                    TestOutput(path, rate, order, width, check);
                if (rate >= 352800 && order == 1)
                    foreach (var type in new[]{AsioSampleType.Int24LSB, AsioSampleType.Int32LSB})
                        TestAsio(path, type, check, rate:rate);
                using (var fs = File.OpenWrite(path)) fs.SetLength(16384+91);
                TestTails(rate,order,check);
                bool rejected=false;
                try { DsfHeader.Read(path); } catch (InvalidDataException) { rejected=true; }
                check(rejected,"truncated DSF rejected");
            }
        }
    }

    private static void TestTails(int rate, int order, Action<bool,string> check)
    {
        for (int tail = 1; tail <= 16; tail++)
        {
            if (tail == 8) continue; // already exercised above
            string path = Fixture(order, rate, tail);
            using var input = new DsfPayloadReader(path, rate, TimeSpan.Zero);
            input.Position = input.Length - 8;
            byte[] data = new byte[12];
            if (input.Length != 2049 * 4 || input.Read(data, 2, 10) != 8 || input.Read(data, 0, 4) != 0 ||
                !data.AsSpan(2,4).SequenceEqual(new byte[] { 0x80,0x2c,0xfe,0x03 })) throw new Exception("DoP tail seek");
            for (int ch = 0; ch < 2; ch++)
            for (int bit = 0; bit < 16; bit++)
            {
                int expected = bit < tail ? (ch == 0 ? 0xca : 0x27) : 0x69;
                int actual = data[6 + 2 * ch + bit / 8];
                if (((expected ^ actual) & (0x80 >> (bit % 8))) != 0)
                    throw new Exception($"DoP {rate} order {order} tail {tail} bit {bit} ch {ch}");
            }
            if (rate == 352800 && tail is 4 or 13)
            {
                int left = tail == 4 ? 0xc969 : 0xcac9;
                int right = tail == 4 ? 0x2969 : 0x2721;
                TestOutput(path,rate,order,32,check,left,right);
                TestAsio(path,AsioSampleType.Int24LSB,check,left,right);
            }
        }
        check(true, $"DoP all final bit counts and channel order {order} at {rate}");
        string wrongLayout = Fixture(order, rate, 5, 1);
        bool rejected = false;
        try { using var _ = new DsfPayloadReader(wrongLayout,rate,TimeSpan.Zero); }
        catch (NotSupportedException) { rejected = true; }
        check(rejected, "DoP still rejects non-stereo channel types");
    }

    internal static void TestAsio(string path, AsioSampleType type, Action<bool,string> check,
        int left=0x4069, int right=0x1069, int rate=352800)
    {
        const int frames = 6352;
        var reader = new DsfPayloadReader(path,rate,TimeSpan.Zero);
        var track = new BufferedTrack(path,reader,new AudioSpec(),TimeSpan.Zero);
        using var stream = new BufferedOutput(track,true);
        var dop = new DopOutput(stream,new PcmFormat(new WaveFormat(rate,24,2)),true);
        var relay = new PcmOutput(dop,new PcmFormat(WaveFormat.CreateIeeeFloatWaveFormat(rate,2)));
        using var hardware = new FakeAsio(relay,type,frames,0);
        var status = AsioPcmOutput.Configure(hardware.Output,2);
        int stride = status.Bits/8;
        var bytes = new byte[frames*stride];
        for(int call=0; call*frames<rate/10+2049+frames; call++)
        {
            hardware.Update();
            for(int ch=0; ch<2; ch++)
            {
                Marshal.Copy(hardware.Buffers[ch],bytes,0,bytes.Length);
                for(int i=0; i<frames; i++)
                {
                    int f = call*frames+i-rate/10;
                    int j = (i+1)*stride-3;
                    int word = f is <0 or >2048 ? 0x6969 : f==2048 ? (ch==0 ? left : right)
                        : (ch==0 ? 0x802c : 0xfe03);
                    if (bytes[j+2]!=((i&1)==0 ? 5 : 250) || bytes[j]+256*bytes[j+1]!=word ||
                        (stride==4 && bytes[j-1]!=0))
                        throw new Exception($"ASIO DoP frame {f}, channel {ch}");
                }
            }
        }
        check(status.Verified && status.Bits==hardware.Bits,$"ASIO DoP callback {type} {rate} Hz");
    }

    private static void TestOutput(string path, int rate, int order, int width, Action<bool,string> check,
        int left=0x4069, int right=0x1069)
    {
        var reader = new DsfPayloadReader(path,rate,TimeSpan.Zero);
        bool asio = width == 24;
        var track = new BufferedTrack(path,reader,new AudioSpec(),TimeSpan.Zero);
        using var stream = new BufferedOutput(track,asio);
        int ends=0;
        stream.End = ex => Interlocked.Increment(ref ends);
        var format = PcmFormat.Extended(rate,2,width,24,3);
        var dop = new DopOutput(stream, format, asio);
        int stride = width / 8;
        byte[] buf = new byte[1001*2*stride + 9];
        int frame=0;
        while (frame < rate/5+10000)
        {
            int n = dop.Read(buf,3,buf.Length-9);
            if (n==0) break;
            for (int i=3; i<3+n; i+=stride*2,frame++)
            {
                int f = frame-rate/10;
                int marker = (frame&1)==0 ? 5 : 250;
                for (int c=0;c<2;c++)
                {
                    int j = i+c*stride+stride-3;
                    int word = f is <0 or >2048 ? 0x6969 : f==2048 ? (c==0 ? left : right)
                        : (c==0 ? 0x802c : 0xfe03);
                    if (buf[j+2]!=marker || buf[j]+256*buf[j+1]!=word || (stride==4 && buf[j-1]!=0))
                        throw new Exception($"DoP frame {f}, channel {c}");
                }
            }
        }
        check(asio ? SpinWait.SpinUntil(()=>Volatile.Read(ref ends)==1,1000) :
            frame>=rate/5+2049 && dop.Read(buf,0,6*stride)==0, $"DoP {rate} order {order} PCM{width} markers, alignment and drain");
        if (asio)
        {
            dop.Muted=true;
            check(dop.Read(buf,0,60)==60 && buf.Take(60).All(x=>x==0),"DoP hard mute");
        }
    }
}
