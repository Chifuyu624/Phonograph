// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using NAudio.Wave;
using Phonograph.Audio;
using Phonograph.Library;

internal static class SignalTests
{
    private sealed class BrokenSource : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new(48000, 24, 2);
        public int Read(byte[] buffer, int offset, int count) => throw new InvalidDataException("read error");
    }

    public static void Run(Action<bool,string> check)
    {
        var format = new WaveFormat(96000,24,2);
        var target = PcmFormat.Extended(96000,2,32,24,3);
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory,System.Text.Encoding.UTF8,true))
            target.Format.Serialize(writer);
        check(Convert.ToHexString(memory.ToArray()[4..]) ==
            "FEFF02000077010000B80B000800200016001800030000000100000000001000800000AA00389B71",
            "96kHz valid24 in PCM32, stereo FL/FR");
        var data = new byte[6*1024];
        var actual = new byte[8192];
        for (int first=0;first<1<<24;first+=2048)
        {
            for(int i=0;i<2048;i++)
            {
                int n = first+i;
                data[3*i]=(byte)n;
                data[3*i+1]=(byte)(n>>8);
                data[3*i+2]=(byte)(n>>16);
            }
            using var wave=new RawSourceWaveStream(new MemoryStream(data), format);
            var pcm=new PcmOutput(wave,target);
            if(pcm.Read(actual,0,actual.Length)!=actual.Length)throw new Exception("unexpected EOF");
            for(int i=0;i<2048;i++)
                if(BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(i*4))!=((first+i)<<8))
                    throw new Exception("PCM24 alignment "+(first+i));
        }
        check(true,"24-in-32 preserves all 16,777,216 signed sample values");
        using(var wave=new RawSourceWaveStream(new MemoryStream(data), format))
        {
            var pcm=new PcmOutput(wave,target);
            pcm.Read(actual,0,32);
            pcm.Gain=0;
            pcm.Read(actual,0,32);
            check(actual.Take(32).All(v=>v==0)&&wave.Position==48,"mute without reloading or rewinding");
            pcm.Gain=1;
            pcm.Read(actual,0,32);
            check(actual[1]==data[48]&&wave.Position==72,"resume unity at next frame");
        }
        using(var ring = new AsioRingBuffer(format))
        {
            bool ended=false;
            ring.SetEndHandler(()=>ended=true);
            ring.SetSource(new BrokenSource());
            check(!ring.Prime() && ring.Exhausted && ring.ReadError is InvalidDataException && !ended,
                "decoder exception never reports natural end");
        }

        // Make the boundary fall inside a callback and compare all samples, including the join.
        string folder=Path.Combine(AppContext.BaseDirectory,"test-audio");
        Directory.CreateDirectory(folder);
        var random = new Random(812);
        var one=new byte[6*37781];
        var two=new byte[6*43319];
        random.NextBytes(one);random.NextBytes(two);
        string FileFor(string file,byte[] bytes){
            string path=Path.Combine(folder,file);
            using var output = new WaveFileWriter(path,format);
            output.Write(bytes,0,bytes.Length);
            return path;
        }
        var a=new TrackInfo{Path=FileFor("a.wav",one)};
        var b=new TrackInfo{Path=FileFor("b.wav",two)};
        foreach(var asio in new[]{false,true})
        foreach(var clear in new[]{false,true})
        {
            var q=new PlayQueue{Repeat=RepeatMode.None};
            q.SetItems(new[]{a,b},"test",a.Path);
            var reader=AudioDecoderFactory.Open(a.Path,out var spec);
            var track=new BufferedTrack(a.Path,reader,spec,TimeSpan.Zero);
            using var output=new BufferedOutput(track,asio){Peek=q.PeekAfterEnd, Commit=q.TryAdvancePrepared};
            output.Watch(track);
            if(!SpinWait.SpinUntil(()=>output.ReadyForTransition,3000)) throw new Exception("preload timeout");
            if(clear)q.ClearUpcoming();
            var expected=clear?one:one.Concat(two).ToArray();
            var result=new byte[expected.Length];
            for(int i=0;i<result.Length;i+=6*800){
                int request=Math.Min(result.Length-i,6*800);
                if(output.Read(result,i,request)!=request)throw new Exception("short read");
            }
            int tail=output.Read(actual,0,4800);
            check(result.SequenceEqual(expected) && tail==(asio?4800:0) && q.Current==(clear?a:b)
                && (!asio||actual.Take(4800).All(x=>x==0)) && output.Current.Ring.UnderrunCount==0,
                (asio?"ASIO":"WASAPI")+(clear?" cancel preloaded successor":" sample-exact join"));
        }
    }
}
