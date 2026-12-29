// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Runtime.InteropServices;
using System.Buffers.Binary;
using System.Text;
using Phonograph.Audio.Dsd;

namespace Phonograph.NativeProbe;

// Hardware-free test. The fake exposes two guarded, non-interleaved ASIO
// double buffers and calls the real unmanaged entry points on the session.
internal static unsafe class LabTests
{
    internal sealed class Mock : IHost
    {
        public int Mode, Type = 33, Hz = 44100, Starts, Stops, Frees;
        public bool Reject, Lie, BadType, BadClock, BadBuffer, Released, FailStart;
        public const int Samples = 32768, Bytes = Samples / 8;
        private delegate* unmanaged[Cdecl]<int,int,void> _callback;
        private delegate* unmanaged[Cdecl]<int,int,IntPtr,IntPtr,int> _notify;
        internal void Callback(int index,int direct) => _callback(index,direct);
        internal int Notify(int selector,int value,IntPtr data,IntPtr opt) => _notify(selector,value,data,opt);
        private readonly IntPtr[] _memory = new IntPtr[4];
        public Span<byte> Data(int i) => new((void*)(_memory[i] + 1), Bytes);
        public int Format(int selector, ref int mode)
        {
            if (selector == Probe.Get) mode = Mode;
            if (selector == Probe.Set)
            {
                if (mode == 1 && Reject) return -1000;
                Mode = Lie ? 0 : mode;
                Hz = Mode == 1 ? 2822400 : 48000;
            }
            return Probe.Success;
        }
        public int Rate(double hz) => hz <= 22579200 ? 0 : -995;
        public int Clock(out double hz) { hz = Hz; return 0; }
        public int SetHz(double hz) { if (!BadClock || Mode == 0) Hz = (int)hz; return 0; }
        public int Channels(out int inputs, out int outputs) { inputs=0; outputs=2; return 0; }
        public int OutputType(int index, out int type)
        { type = Mode==0 || (index == 1 && BadType) ? 18 : Type; return 0; }
        public int Sizes(out int min, out int max, out int size, out int step)
        { min=512;max=131072;size=BadBuffer?5123:Samples;step=-1;return 0; }
        public int Create(IntPtr memory, int samples, IntPtr callbacks)
        {
            var buffers=(NativeSession.Buffer*)memory;
            Check(samples == Samples && buffers[1].Channel==1 && Mode==1, "layout");
            for (int i=0; i<4; i++)
            {
                _memory[i]=Marshal.AllocHGlobal(Bytes+2);
                new Span<byte>((void*)_memory[i],Bytes+2).Fill(0xdb);
                if ((i&1)==0) buffers[i/2].First=_memory[i]+1;
                else buffers[i/2].Second=_memory[i]+1;
            }
            // Use real x86 function-pointer calls. Converting a managed thunk
            // back into a delegate would hide a calling convention mismatch.
            _callback=(delegate* unmanaged[Cdecl]<int,int,void>)(void*)Marshal.ReadIntPtr(callbacks);
            _notify=(delegate* unmanaged[Cdecl]<int,int,IntPtr,IntPtr,int>)(void*)Marshal.ReadIntPtr(callbacks,2*IntPtr.Size);
            Check(Notify(2,0,IntPtr.Zero,IntPtr.Zero)==2,"ASIO engine version callback");
            Check(Notify(1,7,IntPtr.Zero,IntPtr.Zero)==0,"no time info requested");
            var changed=(delegate* unmanaged[Cdecl]<double,void>)(void*)Marshal.ReadIntPtr(callbacks,IntPtr.Size);
            changed(Hz);
            var timed=(delegate* unmanaged[Cdecl]<IntPtr,int,int,IntPtr>)(void*)Marshal.ReadIntPtr(callbacks,3*IntPtr.Size);
            Check(timed(IntPtr.Zero,0,0)==IntPtr.Zero,"ASIO time callback");
            return 0;
        }
        public int StartAudio() { Starts++; return FailStart ? -997 : 0; }
        public int StopAudio() { Stops++; return 0; }
        public int ReleaseBuffers()
        {
            foreach (IntPtr p in _memory)
            {
                Check(Marshal.ReadByte(p)==0xdb && Marshal.ReadByte(p,Bytes+1)==0xdb,"buffer guard");
                Marshal.FreeHGlobal(p);
            }
            Frees++;
            return 0;
        }
        public void Dispose() { Released=true; }
    }

    private static MemoryStream Dff(int mult)
    {
        static byte[] Chunk(string name, byte[] data)
        {
            var chunk = new byte[12 + data.Length + (data.Length & 1)];
            Encoding.ASCII.GetBytes(name).CopyTo(chunk, 0);
            BinaryPrimitives.WriteInt64BigEndian(chunk.AsSpan(4),data.Length);
            data.CopyTo(chunk,12);
            return chunk;
        }
        byte[] rate = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(rate,mult*44100);
        byte[] data = new byte[8194];
        for (int i=0; i<=4096; i++)
        {
            data[i*2]=(byte)(i*7+0xc5);
            data[i*2+1]=(byte)(i*5+0xa4);
        }
        return new MemoryStream(Chunk("FRM8", [.. "DSD "u8, .. Chunk("FVER",[1,5,0,0]),
            .. Chunk("PROP", [.. "SND "u8, .. Chunk("FS  ", rate),
                .. Chunk("CHNL", [0,2,.. "SLFTSRGT"u8]), .. Chunk("CMPR", [.. "DSD "u8,0])]),
            .. Chunk("DSD ",data), .. Chunk("JUNK",[42])]));
    }

    private static int _checks;
    private static void Check(bool condition, string test)
    {
        _checks++;
        if (!condition) throw new Exception(test);
    }

    internal static MemoryStream Fixture(int mult, int order=8, int tail=5, int seconds=0)
    {
        int rate=44100*mult;
        long samples=(long)rate*seconds+32768+tail;
        long length=(1+(samples-1)/32768)*8192;
        var stream=new MemoryStream();
        using var w=new BinaryWriter(stream,Encoding.ASCII,true);
        w.Write("DSD "u8); w.Write(28L); w.Write(92+length); w.Write(0L);
        w.Write("fmt "u8); w.Write(52L);
        foreach(var v in new[] {1,0,2,2,rate,order}) w.Write(v);
        w.Write(samples); w.Write(4096); w.Write(0);
        w.Write("data"u8); w.Write(length+12);
        var block=new byte[8192];
        for (int i=0; i<4096; i++)
        {
            block[i]=DsfHeader.ToMsb((byte)(i*7+0xc5),order);
            block[i+4096]=DsfHeader.ToMsb((byte)(i*5+0xa4),order);
        }
        for (long pos=0;pos<length;pos+=8192) w.Write(block);
        stream.Position=0;
        return stream;
    }

    private static void Transfer(int mult,int type,int order)
    {
        using var source=Fixture(mult,order);
        var clip=new Clip(source,0);
        var driver=new Mock {Type=type};
        var session=new NativeSession(driver);
        session.Prepare(clip);
        byte silence=(byte)(type==33?0x69:0x96);
        for (int j=0;j<4;j++) Check(!driver.Data(j).ContainsAnyExcept(silence), "DSD buffer prime");
        session.Start();
        session.Stream.Paused=true;
        driver.Callback(0,0);
        Check(session.Stream.Offset==0 && !driver.Data(0).ContainsAnyExcept(silence),"pause");
        session.Stream.Paused=false;
        int lead=clip.Rate/32;
        for (int f=0; f<400 && !session.Stream.Finished; f++)
        {
            driver.Callback(f&1,0);
            for(int ch=0;ch<2;ch++)
            {
                var data=driver.Data(2*ch+(f&1));
                for(int i=0; i<data.Length;i++)
                {
                    int pos=f*data.Length+i-lead;
                    byte wanted=pos<0||pos>4096?(byte)0x69:
                        pos==4096?(byte)(ch==0?0xc1:0xa1):
                        (byte)(ch==0?pos*7+0xc5:pos*5+0xa4);
                    if(type==32) wanted=DsfHeader.ToMsb(wanted,1);
                    if (data[i]!=wanted) throw new Exception("DSD bit mismatch "+pos);
                }
            }
        }
        Check(session.Stream.Finished && !session.Fault,"end");
        Check(session.Close() && session.Close() && driver.Released && driver.Hz==44100 && driver.Mode==0 &&
            driver.Frees==1 && driver.Starts==1 && driver.Stops==1,"stop and restore");
    }

    internal static int Run(string log)
    {
        try
        {
            var msg=new List<string>();
            var entries=typeof(NativeSession).GetNestedTypes(System.Reflection.BindingFlags.NonPublic)
                .Where(t=>typeof(MulticastDelegate).IsAssignableFrom(t)).ToArray();
            Check(entries.Length==4 && entries.All(t => ((UnmanagedFunctionPointerAttribute)
                Attribute.GetCustomAttribute(t,typeof(UnmanagedFunctionPointerAttribute)))?.CallingConvention
                == CallingConvention.Cdecl), "ASIO callback C ABI");
            msg.Add("PASS x86 native calling convention for all four ASIO callbacks");
            foreach(int mult in new[]{64,128,256,512})
            {
                foreach(int order in new[]{1,8})
                foreach(int type in new[]{32,33}) Transfer(mult,type,order);
                using var dsf = Fixture(mult,1,8);
                using var dff = Dff(mult);
                var pcmFree = new Clip(dsf,0);
                var raw = new Clip(dff,0);
                foreach(int type in new[]{32,33})
                {
                    pcmFree.MatchOrder(type);
                    raw.MatchOrder(type);
                    Check(pcmFree.Left.SequenceEqual(raw.Left) && pcmFree.Right.SequenceEqual(raw.Right),
                        "DFF vs DSF original payload");
                }
                for(int tail=1;tail<=8;tail++)
                {
                    using var partial = Fixture(mult,1,tail);
                    var input = new Clip(partial,0);
                    int mask = (1 << (8-tail))-1;
                    Check(input.Left[^1] == ((0xc5 & ~mask) | (0x69 & mask)) &&
                        input.Right[^1] == ((0xa4 & ~mask) | (0x69 & mask)), "final DSD bits");
                }
                msg.Add("PASS DSD"+mult+" / both source orders, both ASIO orders, stereo, tail, prime, pause and drain");
            }
            using(var src=Fixture(64,1,3,1))
            {
                var slice=new Clip(src,1);
                src.Position=0;
                var full=new Clip(src,0);
                Check(slice.Left.AsSpan().SequenceEqual(full.Left.AsSpan(352800)) &&
                    slice.Right.AsSpan().SequenceEqual(full.Right.AsSpan(352800)), "seek");
            }
            using var source=Fixture(256);
            var clip=new Clip(source,0);
            foreach(var d in new[] { new Mock {Reject=true}, new Mock {Lie=true}, new Mock {BadClock=true},
                new Mock {BadType=true}, new Mock {BadBuffer=true}, new Mock {Type=40}, new Mock {FailStart=true} })
            {
                var rejected=new NativeSession(d);
                try { rejected.Prepare(clip); rejected.Start(); throw new Exception("unexpected start"); }
                catch (InvalidOperationException) { }
                Check(rejected.Close() && d.Released && d.Hz==44100 && d.Starts==(d.FailStart?1:0),"gate");
            }
            var dry=new Mock();
            var prepared=new NativeSession(dry);
            prepared.Prepare(clip);
            Check(prepared.Close() && dry.Frees==1 && dry.Starts==0 && dry.Stops==0,"no-start check");
            var reset=new Mock();
            var active=new NativeSession(reset);
            active.Prepare(clip);
            active.Start();
            reset.Notify(3,0,IntPtr.Zero,IntPtr.Zero);
            reset.Callback(1,0);
            Check(active.Fault && active.Stream.Muted && active.Close(), "driver reset");
            msg.Add("PASS seek, channel/rate negotiation, no-start, failure cleanup, callback guards and reset");
            msg.Add("PASS planar DSF and interleaved DFF equivalence, both ASIO orders, all tail bit counts");
            using (var form=new Lab {Opacity=0,ShowInTaskbar=false})
            {
                form.Show();
                Application.DoEvents();
                using var bmp = new Bitmap(form.Width,form.Height);
                form.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                bmp.Save(Path.ChangeExtension(log,"png"));
                foreach(Control c in form.Controls) Check(form.ClientRectangle.Contains(c.Bounds),"control "+c.Text);
                form.Close();
            }
            msg.Add("PASS "+_checks+" checks, simulated driver only");
            File.WriteAllLines(log,msg);
            return 0;
        }
        catch(Exception e) { File.WriteAllText(log,e.ToString()); return 1; }
    }
}
