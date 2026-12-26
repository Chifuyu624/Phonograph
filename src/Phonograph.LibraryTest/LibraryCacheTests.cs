// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Phonograph.Library;

internal static class LibraryCacheTests
{
    // Only metadata is read. These are signatures with different bytes to distinguish pictures.
    private static readonly byte[] Jpeg = [255, 216, 255, 224, 1, 2, 3, 255, 217];
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 1];

    private static byte[] Picture(uint type, byte[] data, string mime = "image/jpeg")
    {
        using var s = new MemoryStream();
        void Number(uint n)
        {
            Span<byte> big = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(big, n);
            s.Write(big);
        }
        void Field(byte[] b) { Number((uint)b.Length); s.Write(b); }
        Number(type);
        Field(Encoding.ASCII.GetBytes(mime));
        Field("图片"u8.ToArray());
        Number(8); Number(8); Number(24); Number(0);
        Field(data);
        return s.ToArray();
    }

    private static void Fixture(string path, params byte[][] pictures)
    {
        using var s = File.Create(path);
        s.Write("fLaC"u8);
        void Block(byte type, byte[] block)
        {
            s.Write([type, (byte)(block.Length >> 16), (byte)(block.Length >> 8), (byte)block.Length]);
            s.Write(block);
        }
        var info = new byte[34];
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(10),
            (96000UL << 44) | (1UL << 41) | (23UL << 36) | 96000UL);
        Block(0, info);
        foreach (var picture in pictures) Block(6, picture);
        using var comments = new MemoryStream();
        using var w = new BinaryWriter(comments);
        w.Write(0); w.Write(2);
        foreach (var field in new[] { "TITLE=测试", "ARTIST=Artist" })
        {
            byte[] text = Encoding.UTF8.GetBytes(field);
            w.Write(text.Length); w.Write(text);
        }
        Block(0x84, comments.ToArray());
    }

    public static void Run(Action<bool,string> check)
    {
        var temp = Directory.CreateTempSubdirectory("Phonograph-index-");
        try
        {
            string dir = temp.FullName, music = temp.CreateSubdirectory("music").FullName;
            string album = Directory.CreateDirectory(Path.Combine(music,"album")).FullName;
            string file = Path.Combine(album,"01.flac"), other = Path.Combine(album,"02.flac");
            var front = Picture(3, Jpeg);
            var back = Picture(4, Png, "image/png");
            Fixture(file, back, front);
            var tag = TagReader.Read(file);
            check(tag.PictureMime=="image/jpeg" && Jpeg.SequenceEqual(tag.PictureData) &&
                  tag.Title=="测试" && tag.Artist=="Artist", "FLAC front priority, big endian picture + LE comments");
            Fixture(file, back);
            check(TagReader.Read(file).PictureData?.SequenceEqual(Png)==true, "FLAC PNG fallback");
            var malformed = front.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(malformed.AsSpan(4),uint.MaxValue);
            Fixture(file, malformed, front[..^1], Picture(3, Jpeg,"-->"), Picture(1, Jpeg));
            tag=TagReader.Read(file);
            check(tag.PictureData==null && tag.Title=="测试", "reject URI, icons, invalid lengths, keep text");
            Fixture(file);
            check(TagReader.Read(file).PictureData==null, "FLAC without cover");
            Fixture(file, malformed, front);
            Fixture(other, front);
            var lib = new LibraryScanner { CoverCacheDir=Path.Combine(dir, "covers") };
            lib.AddRoot(music);
            lib.AddRoot(music+Path.DirectorySeparatorChar);
            lib.AddRoot(album);
            lib.Scan();
            check(lib.Roots.Count==2 && lib.Tracks.Count==2 && lib.Tracks[0].Path==file, "overlapping roots deduplicated");
            string cover = lib.Tracks[0].CoverPath;
            check(cover!=null && lib.Tracks[1].CoverPath==cover && File.ReadAllBytes(cover).SequenceEqual(Jpeg),
                "identical images share a cache file");
            TrackCache.Save(dir,lib.Tracks);
            var original=TrackCache.Load(dir);
            check(original.Count==2 && original.All(t=> !t.NeedsRefresh &&
                t.CachedSpec is {SampleRate:96000,BitDepth:24}), "loaded cache holds audio specifications");
            var modified = File.GetLastWriteTimeUtc(other).AddSeconds(20);
            var replacement = Jpeg.ToArray(); replacement[4]++;
            Fixture(other,Picture(3,replacement));
            File.SetLastWriteTimeUtc(other, modified);
            var stale = TrackCache.Load(dir);
            check(!stale[0].NeedsRefresh && stale[1].NeedsRefresh && stale[1].CoverPath==null &&
                stale[1].CachedSpec==null, "same size, different modification time invalidates one song");
            lib.RefreshCached(stale,CancellationToken.None);
            check(ReferenceEquals(stale[0],lib.Tracks[0]) && lib.Tracks[1].CoverPath!=cover &&
                File.ReadAllBytes(lib.Tracks[1].CoverPath).SequenceEqual(replacement), "updated artwork on same track");
            TrackCache.Save(dir,lib.Tracks);
            File.Delete(cover);
            check(TrackCache.Load(dir).Select(t=>t.NeedsRefresh).SequenceEqual([true,false]),"missing image invalidates only its track");
            var entry = new {Path=file,Title="legacy", FileSize=new FileInfo(file).Length,
                ModifiedUtc=File.GetLastWriteTimeUtc(file).ToString("o")};
            string cache=TrackCache.PathFor(dir);
            File.WriteAllText(cache, JsonSerializer.Serialize(new { Version=1, Tracks=new[]{entry,entry} }));
            var old=TrackCache.Load(dir);
            check(old.Count==1 && old[0].Title=="legacy" && old[0].NeedsRefresh && old[0].CachedSpec==null,
                "old index available before migration, duplicates removed");
            lib.RefreshCached(old,CancellationToken.None);
            check(lib.Tracks.Count==1 && lib.Tracks[0].Title=="测试" && File.Exists(lib.Tracks[0].CoverPath) &&
                lib.Tracks[0].CachedSpec?.SampleRate==96000, "refresh reads only previously indexed paths");
            TrackCache.Save(dir,lib.Tracks);
            check(!TrackCache.Load(dir).Single().NeedsRefresh, "migration finishes once");
            using var cts=new CancellationTokenSource();
            lib.Progress+=(_,p)=>{ if(!p.Done && p.FilesParsed==2){cts.Cancel();lib.AdoptTracks([]);} };
            lib.Scan(cts.Token);
            lib.RefreshCached(old,cts.Token);
            TrackCache.Save(dir, [],cancel:cts.Token);
            check(cts.IsCancellationRequested && lib.Tracks.Count==0 && TrackCache.Load(dir).Count==1 &&
                !Directory.EnumerateFiles(dir,"*.tmp").Any(),"last-file cancellation leaves cleared list and committed disk snapshot intact");
        }
        finally { temp.Delete(true); }
    }
}
