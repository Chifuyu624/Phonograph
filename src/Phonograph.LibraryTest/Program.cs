// SPDX-License-Identifier: GPL-3.0-only
using Phonograph.Audio;
using Phonograph.Library;
using System.Diagnostics;

int passed=0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    passed++;
}
Phonograph.App.ListeningAnalysis.CheckStartup("ready-v1");
Check(Phonograph.Analysis.RuntimeProbe.FirstMissing(_ => true) == null, "VC runtime present");
foreach (var missing in new[] { "VCRUNTIME140.dll", "VCRUNTIME140_1.dll", "MSVCP140.dll", "MSVCP140_1.dll" })
    Check(Phonograph.Analysis.RuntimeProbe.FirstMissing(n => n != missing) == missing, "detect missing " + missing);
foreach (var reply in new[] { "missing-vc-x64", "invalid", null })
{
    Exception failure = null;
    try { Phonograph.App.ListeningAnalysis.CheckStartup(reply); }
    catch (Exception e) { failure = e; }
    Check(reply == "missing-vc-x64" ? failure is Phonograph.App.ListeningAnalysis.MissingVisualCppException :
        failure is InvalidOperationException, "distinguish dependency and protocol errors " + reply);
}
var a=new TrackInfo {Path="a"};
var b=new TrackInfo {Path="b"};
var c=new TrackInfo {Path="c"};
var x=new TrackInfo {Path="x"};
var y=new TrackInfo {Path="y"};
var queue=new PlayQueue();
{
    var source = new PlayQueue();
    var testLibrary = new[] {a,b,c,x,y};
    source.SetItems(new[] {a,b,c}, "夜间", "b");
    source.Shuffle = true;
    source.Append(a);
    source.PlayNext(x);
    source.Next();
    source.PlayNext(y);
    source.MoveUpcoming(0,2);
    var json = System.Text.Json.JsonSerializer.Serialize(source.Capture());
    var snapshot = System.Text.Json.JsonSerializer.Deserialize<PlayQueue.Snapshot>(json);
    var restored = new PlayQueue();
    Check(restored.Restore(snapshot, testLibrary) && restored.Name=="夜间" && restored.Shuffle &&
        restored.Current==x && restored.IsInterlude && restored.Index==1,"restore interlude with original anchor");
    Check(restored.Upcoming().Following.SequenceEqual(source.Upcoming().Following) &&
        restored.Upcoming().Following.Count(t=>t==a)==2,"restore drag, shuffle, duplicates");
    Check(restored.Prev()==b && restored.Next()==x,"restore previous and next");
    Check(!restored.Restore(snapshot with {Upcoming=new[]{999}},testLibrary) && restored.Current==x,
        "reject invalid snapshot without partial mutation");
    Check(restored.Restore(snapshot,new[]{a,b,c,x}) && !restored.Upcoming().Following.Contains(y),
        "ignore removed songs");
    source.ClearUpcoming();
    Check(restored.Restore(source.Capture(),testLibrary) && restored.Current==x &&
        restored.AdvanceAfterEnd()==null,"restore cleared queue");
    source.SetItems(null,"手动添加");
    source.Append(y);
    Check(restored.Restore(source.Capture(),testLibrary) && restored.Current==null && restored.Next()==y,
        "restore queue before first playback");
}
queue.SetItems(new[]{a,b,c},"Mix","a");
queue.PlayNext(x);
queue.PlayNext(y);
Check(queue.Current==a && queue.Upcoming().Priority.SequenceEqual(new[]{y,x}),"insert without interrupting");
Check(queue.Next()==y && queue.AdvanceAfterEnd()==x && queue.AdvanceAfterEnd()==b,"return to original list");
Check(queue.Items.SequenceEqual(new[]{a,b,c}),"original unchanged");
queue.PlayNext(x);
queue.RemoveNext("x");
Check(queue.Next()==c && queue.Next()==a,"cancel insertion and repeat");
queue.Repeat=RepeatMode.One;
Check(queue.AdvanceAfterEnd()==a && queue.Next()==b,"repeat one");
queue.SetItems(new[]{a,b,c},"Mix","c");
queue.Repeat=RepeatMode.None;
queue.PlayNext(x);
Check(queue.Next()==x && queue.AdvanceAfterEnd()==null,"insert at end");
queue.Shuffle=true;
var next=queue.Upcoming().Following;
queue.PlayNext(y);
Check(queue.AdvanceAfterEnd()==y && next.Length==2 && queue.Next()==next[0] && queue.Next()==next[1] &&
    queue.AdvanceAfterEnd()==null,"shuffle priority and exhaustion");
queue.Shuffle=false;
queue.SetItems(new[]{a,b,c},"Mix","a");
Check(queue.Jump(1)==c,"queue jump");
TrackInfo[] Upcoming()
{
    var (priority, following) = queue.Upcoming();
    return priority.Concat(following).ToArray();
}
var original = new[]{a,b,c};
queue.Repeat=RepeatMode.All;
queue.SetItems(original,"Mix","b");
queue.PlayNext(x);
queue.Append(y);
Check(Upcoming().SequenceEqual(new[]{x,c,a,y}),"append after wrapped tail");
queue.MoveUpcoming(0,2);
queue.MoveUpcoming(3,0);
Check(Upcoming().SequenceEqual(new[]{y,c,a,x}) && queue.Current==b,"move across priority boundary");
Check(queue.AdvanceAfterEnd()==y && queue.Prev()==b && queue.Next()==y &&
    queue.Next()==c && queue.Next()==a && queue.Next()==x && queue.Next()==b,"edited order and previous");
Check(Upcoming().SequenceEqual(new[]{y,c,a}) && original.SequenceEqual(new[]{a,b,c}),"one-time insert and unchanged source");
queue.Append(y);
queue.RemoveUpcoming(0);
Check(Upcoming().SequenceEqual(new[]{c,a,y}),"remove only one occurrence");
queue.MoveUpcoming(-1,0);
queue.RemoveUpcoming(30);
Check(queue.Jump(3)==null && queue.Jump(2)==y && queue.IsInterlude,"jump by displayed position");
foreach (var repeat in new[]{RepeatMode.All,RepeatMode.None,RepeatMode.One})
{
    queue.SetItems(original,"Mix","b");
    queue.Repeat=repeat;
    queue.PlayNext(x);
    queue.Append(a);
    queue.ClearUpcoming();
    Check(queue.Current==b && !Upcoming().Any() && queue.AdvanceAfterEnd()==null &&
        queue.Next()==null && queue.Prev()==null,"clear and stop "+repeat);
    queue.Append(c);
    Check(queue.AdvanceAfterEnd()==c && !Upcoming().Contains(b),"resume after clear "+repeat);
}
queue.Repeat=RepeatMode.None;
queue.SetItems(Array.Empty<TrackInfo>(),"Manual");
queue.PlayNext(x);
Check(queue.Count==1 && queue.Jump(0)==x,"start priority without library");
queue.ClearUpcoming();
queue.PlayNext(y);
queue.Append(b);
queue.Append(c);
Check(queue.Next()==y && queue.Next()==b && queue.AdvanceAfterEnd()==c &&
    queue.AdvanceAfterEnd()==null,"manual queue after clear");
queue.SetItems(original,"Mix","a");
queue.Shuffle=true;
queue.Append(x);
var order=Upcoming();
queue.MoveUpcoming(2,0);
queue.RemoveUpcoming(2);
Check(queue.Current==a && queue.AdvanceAfterEnd()==x && queue.Next()==order[0] &&
    queue.AdvanceAfterEnd()==null,"shuffle follows displayed edits");
queue.Shuffle=false;
queue.SetItems(Array.Empty<TrackInfo>(),"Manual");
queue.Append(b);
queue.Append(c);
Check(queue.Next()==b && queue.AdvanceAfterEnd()==c && queue.AdvanceAfterEnd()==null,"start appended queue");
if(args.Contains("--queue-only")) { Console.WriteLine($"Passed: {passed}"); return; }
ListeningStatsTests.Run(Check);
LibraryCacheTests.Run(Check);
await OnlineTests.Run(Check);
var analysis = Array.IndexOf(args,"--analysis");
if(analysis>=0) AnalysisTests.Run(args[analysis+1], Check);
LyricTests.Run(Check);
SignalTests.Run(Check);
DopTests.Run(Check);
NativeTests.Run(Check);
DffTests.Run(Check);
Mp3Tests.Run(Check);
DsdPcmTests.Run(Check);
using(var ring=new AsioRingBuffer(48000,2))
{
    var format=ring.WaveFormat;
    using var first=new NAudio.Wave.RawSourceWaveStream(new MemoryStream(Enumerable.Repeat((byte)1,200000).ToArray()),format);
    ring.SetSource(first);
    Check(ring.Prime(100,1000),"prime");
    using var second=new NAudio.Wave.RawSourceWaveStream(new MemoryStream(Enumerable.Repeat((byte)2,16000).ToArray()),format);
    var prefix=Enumerable.Repeat((byte)3,8000).ToArray();
    bool drained=false;
    ring.SetEndHandler(()=>Volatile.Write(ref drained,true));
    ring.SetSource(second,true,prefix,prefix.Length);
    Thread.Sleep(200);
    Check(!drained && ring.SourceDelivered==0,"no premature end");
    var pcm=new byte[24000];
    ring.Read(pcm,0,pcm.Length);
    Check(pcm.Take(8000).All(v=>v==3) && pcm.Skip(8000).All(v=>v==2) && ring.SourceDelivered==24000,
        "seek prefix and no stale audio");
    Check(SpinWait.SpinUntil(()=>Volatile.Read(ref drained),1000),"drained end");
}
// The default suite must exercise seeking on clean machines without opening a user's library.
foreach(var rate in new[]{44100,48000,96000,192000})
    CheckSeek(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"seek-{rate}.flac"),rate);
var extra=Array.IndexOf(args,"--flac-dir");
if(extra>=0)
    foreach(var file in Directory.EnumerateFiles(args[extra+1],"*.flac").Order().Take(5))
        CheckSeek(file,null);
Console.WriteLine($"Passed: {passed}");

void CheckSeek(string path,int? expectedRate)
{
    using var source = AudioDecoderFactory.Open(path, out var spec);
    if(expectedRate.HasValue) Check(spec.SampleRate==expectedRate && spec.BitDepth==(expectedRate==44100?16:24),
        $"fixture format {expectedRate} Hz");
    Console.WriteLine($"{source.GetType().Name} {spec.Describe()} {source.TotalTime}");
    var part = new byte[source.WaveFormat.BlockAlign * 2000];
    long offset=0;
    foreach (var fraction in new[]{0.1,0.45,0.86}) {
        var pos = (long)(source.Length * fraction) / part.Length * part.Length;
        for (;offset<=pos;offset+=part.Length) source.ReadExactly(part);
        using var check = AudioDecoderFactory.OpenAt(path,
            TimeSpan.FromSeconds((double)pos / source.WaveFormat.AverageBytesPerSecond), out _);
        var actual=new byte[part.Length];
        check.ReadExactly(actual);
        Check(actual.SequenceEqual(part), $"PCM seek {spec.SampleRate} Hz {fraction:P0}");
    }
}
