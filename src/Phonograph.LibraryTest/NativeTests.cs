// SPDX-License-Identifier: GPL-3.0-only
using Phonograph.Audio;
using Phonograph.NativeProbe;

internal static class NativeTests
{
    // Extend a synthetic DSF well beyond the ring and the lab's 12 second clip.
    private static string LongDsf()
    {
        const int rate = 22579200;
        byte[] src = File.ReadAllBytes(DopTests.Fixture(8, rate / 16));
        string path = Path.Combine(AppContext.BaseDirectory,"test-audio","long-512.dsf");
        const int samples = rate * 14, blocks = (samples + 32767) / 32768;
        BitConverter.TryWriteBytes(src.AsSpan(12), 92L + blocks * 8192);
        BitConverter.TryWriteBytes(src.AsSpan(64), (long)samples);
        BitConverter.TryWriteBytes(src.AsSpan(84), 12L + blocks * 8192);
        using var file = File.Create(path);
        file.Write(src,0,92);
        for(int i=0;i<blocks;i++) file.Write(src,92,8192);
        return path;
    }

    internal static void Run(Action<bool,string> check)
    {
        using var player = new AudioEngine();
        static void Require(bool ok, string label) { if (!ok) throw new Exception(label); }
        NativeTestHost driver = null;
        int opens = 0, ends = 0;
        string error = null;
        player.NativeHost = _ => { opens++; return driver = new NativeTestHost(Require); };
        player.PlaybackEnded += (_,_) => Interlocked.Increment(ref ends);
        player.Error += (_,message) => Volatile.Write(ref error, message);
        void Wait(Func<bool> ready, string test)
        {
            if (!SpinWait.SpinUntil(()=> ready() || Volatile.Read(ref error) != null,5000) || !ready())
                throw new Exception(test+" "+error);
            check(true,"Native "+test);
        }
        var spec = new AudioSpec { Kind=SampleKind.Dsd, Channels=2, DsdRate=22579200 };
        check(AudioEngine.NativeBlockReason(spec,512,1,true)==null &&
            AudioEngine.NativeBlockReason(spec,256,1,true)!=null &&
            AudioEngine.NativeBlockReason(spec,512,.98f,true)!=null &&
            AudioEngine.NativeBlockReason(spec,512,1,false)!=null, "Native requires unity and matching rate");
        player.ConfigureOutput("exclusive","virtual",true,128,512);
        check(player.NativeLimit==0 && player.DopLimit==128, "Native unavailable with WASAPI");
        player.ConfigureOutput("asio","virtual",true,256,512);
        string key = player.NativeDevice;
        check(key=="asio:virtual" && player.NativeLimit==512 && player.DopLimit==256, "Native and DoP separate limits");
        player.ConfigureOutput("asio","other",true);
        player.RestoreNativePreference(key,512);
        check(player.NativeLimit==0,"Native confirmation bound to ASIO driver");
        player.ConfigureOutput("asio","virtual",true);
        player.RestoreNativePreference(key,512);
        string path = LongDsf();
        player.Load(path);
        Wait(()=>player.State==PlayerState.Playing && player.CurrentPath==path,"stream DSD512");
        check(player.BitPerfect is { IsNativeDsd:true, IsBitPerfect:true, IsDop:false } &&
            player.AsioRelayRate==22579200 && player.Duration.TotalSeconds==14 &&
            driver.Starts==1 && opens==1,"Native status and full duration");
        driver.Callback(0,0);
        check(player.Position==TimeSpan.Zero && !driver.Data(0).ContainsAnyExcept((byte)0x69), "Native silence lead");
        for(int i=0;i<200;i++) driver.Callback(i%2,0);
        check(driver.Data(1)[0]==0x80 && driver.Data(1)[1]==0x2c &&
            driver.Data(3)[0]==0xfe && driver.Data(3)[1]==3 && player.Position>TimeSpan.Zero,"Native separate channels");
        player.Pause();
        var before=player.Position;
        driver.Callback(0,0);
        check(before==player.Position && !driver.Data(0).ContainsAnyExcept((byte)0x69),"Native pause holds position");
        player.SeekFraction(.5);
        Wait(()=>!player.Seeking && player.State==PlayerState.Paused && player.Position.TotalSeconds==7,"seek while paused");
        player.Play();
        driver.Callback(1,0);
        check(player.Position.TotalSeconds>7 && opens==1 && driver.Starts==1,"Native resume without reopening");
        var dff = Path.ChangeExtension(path,"dff");
        File.WriteAllBytes(dff, DffTests.Fixture(1411200));
        player.Load(dff);
        Wait(()=>player.CurrentPath==dff,"DSF to DFF at DSD512");
        driver.Callback(0,0);
        check(opens==1 && driver.Data(0)[0]==0x80 && driver.Data(2)[1]==3,"Native DFF no session restart");
        driver.Callback(1,0);
        check(driver.Data(1)[0]==0x40 && driver.Data(3)[0]==0x10 && driver.Data(1)[1]==0x69,"Native last odd byte");
        var old=driver;
        string lower = DopTests.Fixture(1,705600,5);
        player.Load(lower);
        Wait(()=>player.CurrentPath==lower,"switch to DSD256");
        check(old.Released && old.Mode==0 && old.Hz==44100 && old.Stops==1 && old.Frees==1 &&
            opens==2 && driver.Hz==11289600,"Native restore PCM before reopening");
        for(int i=0;i<200;i++) driver.Callback(i%2,0);
        Wait(()=>Volatile.Read(ref ends)==1,"end after silence tail");
        player.Stop();
        check(driver.Released && driver.Mode==0 && driver.Hz==44100 && ends==1,"Native stop releases driver");
        // Use the larger buffer size reported by the KA17 at DSD512. Feed the
        // whole track, faster than real time, without outrunning the disk pump.
        player.NativeHost = _ => driver = new NativeTestHost(Require){ Samples=262144 };
        player.Load(path);
        Wait(()=>player.State==PlayerState.Playing && player.CurrentPath==path,"large buffer ready");
        const int bytes=32768, channelRate=22579200/8, lead=channelRate/4, payload=14*channelRate;
        var left=new byte[bytes];
        var right=new byte[bytes];
        for(int i=0;i<bytes;i+=2) { left[i]=0x80; left[i+1]=0x2c; right[i]=0xfe; right[i+1]=3; }
        for(int offset=0;offset<payload+2*lead;offset+=bytes)
        {
            int index = (offset/bytes)%2;
            int first = Math.Clamp(lead-offset,0,bytes);
            int last = Math.Clamp(lead+payload-offset,0,bytes);
            Require(SpinWait.SpinUntil(()=>player.AsioBufferedBytes >= 2*(last-first),2000),"producer stalled");
            driver.Callback(index,0);
            void Verify(int channel, byte[] expected)
            {
                var output = driver.Data(channel+index);
                Require(!output[..first].ContainsAnyExcept((byte)0x69) &&
                    output[first..last].SequenceEqual(expected.AsSpan(0,last-first)) &&
                    !output[last..].ContainsAnyExcept((byte)0x69),"DSD512 bit mismatch at "+offset);
            }
            Verify(0,left);
            Verify(2,right);
        }
        Wait(()=>Volatile.Read(ref ends)==2,"14 seconds bit-exact across all buffers");
        check(player.Position==player.Duration && player.AsioUnderrunCount==0,"Native final position and no underrun");
        player.Stop();
        player.NativeHost = _ => driver = new NativeTestHost(Require){ Type=32 };
        player.Load(lower);
        Wait(()=>player.State==PlayerState.Playing,"LSB driver ready");
        for(int i=0;i<=86;i++) driver.Callback(i%2,0);
        const int start=11289600/32%4096;
        check(driver.Data(0)[start]==1 && driver.Data(0)[start+1]==0x34 && driver.Data(2)[start]==0x7f &&
            driver.Data(2)[start+1]==0xc0 && driver.Data(0)[0]==0x96,"Native LSB data and silence");
        driver.Notify(3,0,IntPtr.Zero,IntPtr.Zero);
        Wait(()=>Volatile.Read(ref error)?.Contains("驱动要求重置")==true,"driver reset stops playback");
        check(player.State==PlayerState.Stopped && driver.Released && driver.Mode==0,"Native stopped on reset");
        error=null;
        player.NativeHost = _ => driver = new NativeTestHost(Require){ Reject=true };
        player.Load(lower);
        Wait(()=>Volatile.Read(ref error)?.Contains("驱动未确认 Native DSD 接口")==true,
            "unsupported driver exits Native cleanly");
        check(driver.Released && driver.Starts==0 && driver.Mode==0,"Native never starts rejected device");
        error=null;
        player.NativeHost = _ => driver = new NativeTestHost(Require){ BadClock=true, RejectRestore=true };
        player.Load(lower);
        Wait(()=>player.State==PlayerState.Stopped && Volatile.Read(ref error)?.Contains("未确认驱动已恢复 PCM")==true,
            "unsafe restore prevents fallback");
        check(driver.Released && driver.Starts==0 && driver.Mode==1,"Native failed restoration stops output");

        // BRAVO-HD: SET 0 switches the mode, but channel type and clock stay at
        // DSD values until the original PCM rate is restored with SetHz.
        var bravo = new NativeTestHost(Require){ DelayPcmTypeUntilRate=true };
        var bravoSession = new NativeSession(bravo);
        bravoSession.Prepare(11289600, _ => new SilentNativeFeed());
        bool bravoReuse = bravoSession.Close();
        bravo.OutputType(0, out int bravoType);
        check(bravoReuse && bravo.Mode==0 && bravo.Hz==44100 && bravoType==18 &&
            bravo.Released && bravo.Frees==1,"Native BRAVO-HD Close restores PCM rate before type check");

        using var bravoEngine = new AudioEngine();
        NativeTestHost bravoDriver = null;
        string bravoError = null;
        bravoEngine.NativeHost = _ => bravoDriver = new NativeTestHost(Require){ DelayPcmTypeUntilRate=true };
        bravoEngine.Error += (_, message) => Volatile.Write(ref bravoError, message);
        bravoEngine.ConfigureOutput("asio","virtual",true,256,512);
        bravoEngine.Load(lower);
        check(SpinWait.SpinUntil(()=> Volatile.Read(ref bravoError) != null ||
            (bravoEngine.State==PlayerState.Playing && bravoEngine.CurrentPath==lower),5000) &&
            bravoEngine.State==PlayerState.Playing && Volatile.Read(ref bravoError)==null &&
            bravoDriver!=null && bravoDriver.Starts==1,"Native BRAVO-HD starts DSD256 for PCM recovery test");
        bravoEngine.Load(Path.Combine(AppContext.BaseDirectory,"Fixtures","seek-44100.flac"));
        check(SpinWait.SpinUntil(()=>Volatile.Read(ref bravoError)!=null,5000),
            "Native BRAVO-HD DSD to PCM reaches output opening");
        string pcmError = Volatile.Read(ref bravoError) ?? "";
        bravoDriver.OutputType(0, out int restoredType);
        check(!pcmError.Contains("未确认驱动已恢复 PCM") && bravoDriver.Released &&
            bravoDriver.Mode==0 && bravoDriver.Hz==44100 && restoredType==18,
            "Native BRAVO-HD DSD to PCM restores driver without unsafe latch");
        bravoError = null;
        bravoEngine.NativeHost = _ => bravoDriver = new NativeTestHost(Require){ DelayPcmTypeUntilRate=true };
        bravoEngine.Load(lower);
        check(SpinWait.SpinUntil(()=>Volatile.Read(ref bravoError)!=null ||
            (bravoEngine.State==PlayerState.Playing && bravoEngine.CurrentPath==lower),5000) &&
            bravoEngine.State==PlayerState.Playing && Volatile.Read(ref bravoError)==null,
            "Native BRAVO-HD remains reusable after DSD to PCM attempt");
    }

    private sealed class SilentNativeFeed : INativeFeed
    {
        public void Fill(Span<byte> left, Span<byte> right) { left.Fill(0x69); right.Fill(0x69); }
        public void Mute() { }
    }
}
