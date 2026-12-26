// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Phonograph.App;
using Phonograph.Library;

internal static class LyricTests
{
    private static byte[] Atom(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.Latin1.GetBytes(type).CopyTo(box, 4);
        payload.CopyTo(box, 8);
        return box;
    }

    private static byte[] Tag(string value, bool v4)
    {
        byte[] payload = [3, 101, 110, 103, 0, ..Encoding.UTF8.GetBytes(value)];
        byte[] header = [73,68,51,(byte)(v4 ? 4 : 3),0,0,0,0,0,0,85,83,76,84,0,0,0,0,0,0];
        header[8]=(byte)((payload.Length+10)>>7);
        header[9]=(byte)((payload.Length+10)&127);
        if (v4) { header[16]=(byte)(payload.Length>>7);header[17]=(byte)(payload.Length&127); }
        else BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(14),payload.Length);
        return [..header, ..payload];
    }

    private static void CheckExport(string root,Action<bool,string> check)
    {
        string song=Path.Combine(root,"测试曲.flac");
        string other=Path.Combine(root,"别的曲子.flac");
        string directory=Directory.CreateDirectory(Path.Combine(root,"export")).FullName;
        File.WriteAllText(song,"fLaC");
        var synced=new MatchItem("31","Title","Singer","Album",Text:"[au:词作者]\r\n[offset:100]\n[00:01.20][00:02.50]晴空",Timed:true,Exact:true);
        var plain=new MatchItem("32","Other","Singer","Album",Text:"第一行\n第二行 🎧");
        var matches=new LyricMatches();
        var options=new JsonObject {["autoLyrics"]=true};
        matches.Remember(song,"lyrics",[synced]);
        check(matches.Current(options,song,song,"31")==null,"export switch defaults off");
        options["lyricExport"]=true;
        check(matches.Current(options,song,song,"31")==synced,"automatic match is exportable");
        check(matches.Current(options,other,song,"31")==null && matches.Current(options,other,other,"31")==null,
            "reject stale song and unrelated automatic match");
        matches.Remember(song,"lookup",[synced,plain]);
        check(matches.Current(options,song,song,"32")==null,"preview is not a chosen version");
        options["autoLyrics"]=false;
        options["pins"]=new JsonObject {[song]=new JsonObject {["id"]="32"}};
        matches.Selected(options);
        check(matches.Current(options,song,song,"32")==plain && matches.Current(options,song,song,"31")==null,"explicit version only");
        options["lyricExport"]=false;
        check(matches.Current(options,song,song,"32")==null && !Directory.EnumerateFiles(directory).Any(),"settings and matches do not write files");
        string path=LyricExport.Write(directory,song,synced,400);
        check(Path.GetFileName(path)=="测试曲.lrc" && File.ReadAllText(path)==synced.Text.Replace("[offset:100]","[offset:-300]"),
            "LRC uses calibrated time and keeps credits + timestamps");
        LyricExport.RememberFile(root,song,path,synced,400);
        check(LyricExport.Read(root,song,"31").Text==synced.Text,"linked lyric reload does not double-apply delay");
        check(LyricExport.Read(root,song,"32").Text==null && LyricExport.Read(root,other,null).Text==null,"link isolated by track and version");
        var linkFile=Directory.EnumerateFiles(Path.Combine(root,"lyrics"),"*.export.json").Single();
        check(!JsonNode.Parse(File.ReadAllText(linkFile)).AsObject().ContainsKey("Text") &&
            JsonNode.Parse(File.ReadAllText(linkFile)).AsObject().Count==4,"store reference, no text copy");
        string copy=LyricExport.Write(directory,song,synced,0);
        check(Path.GetFileName(copy)=="测试曲 (2).lrc" && File.ReadAllText(copy)==synced.Text &&
            File.ReadAllText(path).Contains("offset:-300"),"keep existing file when names collide");
        check(LyricExport.WithTiming("[00:04.30]X",-200)=="[offset:200]\r\n[00:04.30]X","advance LRC without a prior offset");
        File.WriteAllText(path,"edited");
        check(LyricExport.Read(root,song,"31").Text==null,"changed file is not silently treated as pinned text");
        string txt=LyricExport.Write(directory,song,plain,0);
        LyricExport.RememberFile(root,song,txt,plain,0);
        check(Path.GetFileName(txt)=="测试曲.txt" && File.ReadAllBytes(txt).SequenceEqual(Encoding.UTF8.GetBytes(plain.Text))
            && LyricExport.Read(root,song,null).Text==plain.Text,"UTF-8 plain export and offline read");
        File.Move(txt,txt+".moved");
        check(LyricExport.Read(root,song,"32").Text==null && File.ReadAllText(song)=="fLaC" &&
            !Directory.EnumerateFiles(directory,"*.tmp").Any(),"missing export falls back, no audio writes or temporary files");
    }

    internal static void Run(Action<bool,string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Phonograph-Lyrics-");
        string Root(string name) => Path.Combine(folder.FullName,name);
        try
        {
            const string line="[00:01.20]晴空";
            var m4a=Root("01.m4a");
            byte[] field=Atom("©lyr",Atom("data",[0,0,0,1,0,0,0,0,..Encoding.UTF8.GetBytes(line)]));
            byte[] title=Atom("©nam",Atom("data",[0,0,0,1,0,0,0,0,65]));
            File.WriteAllBytes(m4a,Atom("moov",Atom("udta",Atom("meta",[0,0,0,0,..Atom("ilst",[..field,..title])]))));
            check(TagReader.ReadLyrics(m4a)==line,"M4A embedded lyrics");
            check(TagReader.Read(m4a).Title=="A","M4A copyright field");
            File.WriteAllText(Root("01.lrc"),"外部歌词",Encoding.Unicode);
            check(TagReader.ReadLyrics(m4a)=="外部歌词","UTF16 sidecar has priority");
            File.WriteAllBytes(Root("01.lrc"),new byte[TagReader.LyricLimit+1]);
            check(TagReader.ReadLyrics(m4a)==line,"oversized LRC falls back");
            File.WriteAllBytes(Root("01.lrc"),[0xC1,0xFF]);
            check(TagReader.ReadLyrics(m4a)==line,"broken encoding falls back");
            var multi=line+new string('x',220);
            var mp3=Root("02.mp3");
            File.WriteAllBytes(mp3,Tag(multi,true));
            check(TagReader.ReadLyrics(mp3)==multi,"MP3 ID3v2.4 USLT syncsafe frame");
            var dsf=Root("03.dsf");
            byte[] header=[68,83,68,32,..new byte[16],28,..new byte[7]];
            File.WriteAllBytes(dsf,[..header,..Tag(multi,false)]);
            check(TagReader.ReadLyrics(dsf)==multi,"DSF ID3v2.3 USLT");
            File.WriteAllBytes(dsf,[..header,..Tag(multi,false)[..30]]);
            check(TagReader.ReadLyrics(dsf)==null,"truncated tag");
            var song=Root("04.wav");
            var shared=Directory.CreateDirectory(Root("shared")).FullName;
            File.WriteAllText(Path.Combine(shared,"04.lrc"),line);
            var pick=new LyricChoice(null,400);
            LyricStore.Save(folder.FullName,song,pick);
            check(LyricStore.Get(folder.FullName,song)==pick,"per-song offset only");
            check(LyricStore.Resolve(song,pick,shared,out _)==line,"folder fallback");
            File.WriteAllText(Root("04.lrc"),"A");
            check(LyricStore.Resolve(song,pick,shared,out _)=="A","prefer sidecar over shared");
            var custom=new LyricChoice("B",-200);
            LyricStore.Save(folder.FullName,song,custom);
            check(LyricStore.Resolve(song,LyricStore.Get(folder.FullName,song),shared,out _)=="B","saved copy wins");
            check(LyricStore.Get(folder.FullName,mp3)==new LyricChoice(),"isolation");
            foreach(var invalid in new[]{new LyricChoice(null,31000),new LyricChoice(" "),new LyricChoice("B",0,true),
                new LyricChoice(new string('雪',180000))})
            {
                bool rejected=false;
                try { LyricStore.Save(folder.FullName,song,invalid); }
                catch (InvalidDataException) { rejected=true; }
                check(rejected && LyricStore.Get(folder.FullName,song)==custom,"invalid preference keeps old copy");
            }
            check(LyricStore.Resolve(song,new LyricChoice(null,0,true),shared,out _)==null,"instrumental");
            LyricStore.Save(folder.FullName,song,new LyricChoice());
            check(LyricStore.Get(folder.FullName,song)==new LyricChoice() && File.ReadAllText(Root("04.lrc"))=="A","restore original");
            CheckExport(folder.FullName,check);
        }
        finally { folder.Delete(true); }
    }
}
