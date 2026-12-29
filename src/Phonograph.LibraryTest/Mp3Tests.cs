// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Phonograph.Audio;
using Phonograph.Library;

internal static class Mp3Tests
{
    private static byte[] Sync(int n) =>
        [(byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127)];

    private static byte[] Frame(string id, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(id), .. Sync(data.Length), 0, 0, .. data];

    private static byte[] Text(string id, string text) => Frame(id, [3, .. Encoding.UTF8.GetBytes(text)]);
    private static byte[] Tag(byte version, byte[] data) => [.. "ID3"u8, version, 0, 0, .. Sync(data.Length), .. data];

    internal static void Run(Action<bool, string> check)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var path = Path.Combine(fixtures, "seek-sweep.mp3");
        using var stream = AudioDecoderFactory.Open(path, out var spec);
        check(stream is Mp3PcmReader && spec.Kind == SampleKind.Lossy && spec.VariableBitRate &&
              spec.BitRateKbps > 0 && !spec.IsHiRes && spec.SampleRate == 48000 && spec.Channels == 2 &&
              spec.Describe().Contains("VBR") && !spec.Describe().Contains("32bit"), "MP3 VBR format and bit rate");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        check(bytes.Length == 4 * 48000 * 8 && stream.ReadByte() == -1 && bytes.Any(b => b != 0),
            "MP3 decoded length excludes encoder delay and padding");
        foreach (var time in new[] { 1, 2.25, 3.6 })
        {
            using var input = AudioDecoderFactory.OpenAt(path, TimeSpan.FromSeconds(time), out _);
            var block = new byte[4096];
            input.ReadExactly(block);
            int at = (int)Math.Round(time * 48000) * 8;
            check(block.AsSpan().SequenceEqual(bytes.AsSpan(at, block.Length)), $"MP3 VBR seek vs sequential at {time}s");
        }
        using var atEnd = AudioDecoderFactory.OpenAt(path, TimeSpan.FromSeconds(60), out _);
        check(atEnd.Read(new byte[8], 0, 8) == 0, "MP3 seek past end clamps to EOF");

        string mono = Path.Combine(fixtures, "seek-mono.mp3");
        var source = AudioDecoderFactory.Open(mono, out var original);
        using (var buffered = new BufferedTrack(mono, source, original, TimeSpan.Zero))
        {
            check(original.Channels == 1 && original.BitRateKbps == 48 && !original.VariableBitRate &&
                  original.SampleRate == 22050, "MP3 low-rate mono CBR retains source format");
            var stereo = new byte[8192];
            check(buffered.Ring.WaveFormat.Channels == 2 &&
                  buffered.Ring.Read(stereo, 0, stereo.Length) == stereo.Length &&
                  stereo.Any(b => b != 0) && Enumerable.Range(0, stereo.Length / 8).All(i =>
                      BitConverter.ToSingle(stereo, i * 8) == BitConverter.ToSingle(stereo, i * 8 + 4)),
                  "mono MP3 plays on both channels");
        }

        var dir = Directory.CreateTempSubdirectory("Phonograph-MP3-");
        try
        {
            string mp3 = Path.Combine(dir.FullName, "scan.MP3");
            byte[] front = [137,80,78,71,13,10,26,10, .. new byte[200]];
            byte[] tag = Tag(4, [
                .. Frame("APIC", [0, .. "image/jpeg"u8, 0, 4, 0, 255, 216, 255, 0]),
                .. Frame("APIC", [0, .. "image/png"u8, 0, 3, 0, .. front]),
                .. Text("TIT2", "测试信号"), .. Text("TPE1", "测试者"), .. Text("TPE2", "合辑"),
                .. Text("TALB", "试音"), .. Text("TDRC", "2004-01-01"), .. Text("TCON", "(17)"),
                .. Text("TRCK", "7/12"), .. Text("TPOS", "2/3"),
                .. Frame("USLT", [3, .. "eng"u8, 0, .. "test marker"u8])
            ]);
            File.WriteAllBytes(mp3, [.. tag, .. File.ReadAllBytes(path)]);
            var read = TagReader.Read(mp3);
            check(read.Title == "测试信号" && read.Artist == "测试者" && read.AlbumArtist == "合辑" &&
                  read.Album == "试音" && read.Year == 2004 && read.DiscNumber == 2 && read.TrackNumber == 7 &&
                  read.Genre == "Rock", "MP3 ID3v2.4 syncsafe frames, UTF-8 tags and track numbers");
            check(read.PictureMime == "image/png" && front.SequenceEqual(read.PictureData) &&
                  TagReader.ReadLyrics(mp3) == "test marker", "MP3 front cover selection and embedded text");

            File.Copy(Path.Combine(fixtures, "seek-44100.flac"), Path.Combine(dir.FullName, "other.flac"));
            var library = new LibraryScanner { CoverCacheDir = Path.Combine(dir.FullName, "covers") };
            library.AddRoot(dir.FullName);
            library.Scan();
            var track = library.Tracks.Single(t => t.Path == mp3);
            check(track.Title == "测试信号" && track.Spec.VariableBitRate &&
                  File.Exists(track.CoverPath), "MP3 scanner indexes tags, art and bit rate");
            TrackCache.Save(dir.FullName, library.Tracks);
            string index = TrackCache.PathFor(dir.FullName);
            var old = JsonNode.Parse(File.ReadAllText(index))!;
            old["DetailsVersion"] = 2;
            old["Tracks"]!.AsArray().Single(t => (string)t!["Path"] == mp3)!["Title"] = "scan";
            File.WriteAllText(index, old.ToJsonString());
            var cached = TrackCache.Load(dir.FullName);
            check(cached.Count == 2 && cached.Single(t => t.NeedsRefresh).Path == mp3,
                "only MP3 requires migration from v2");
            library.RefreshCached(cached, default);
            TrackCache.Save(dir.FullName, library.Tracks);
            cached = TrackCache.Load(dir.FullName);
            check(cached.Single(t => t.Path == mp3).Title == "测试信号" && cached.All(t => !t.NeedsRefresh),
                "MP3 legacy cache refreshed once");

            File.WriteAllBytes(mp3, Tag(3, Frame("TIT2", [1, 255, 254, .. Encoding.Unicode.GetBytes("古い歌")])));
            check(TagReader.Read(mp3).Title == "古い歌", "ID3v2.3 UTF-16 BOM");
            File.WriteAllBytes(mp3, Tag(2, [.. "TT2"u8, 0, 0, 4, 0, .. "old"u8]));
            check(TagReader.Read(mp3).Title == "old", "ID3v2.2 short frame");
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
                var footer = new byte[128];
                "TAG"u8.CopyTo(footer);
                CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes("老歌").CopyTo(footer, 3);
                footer[126] = 9;
                footer[127] = 13;
                File.WriteAllBytes(mp3, footer);
                read = TagReader.Read(mp3);
                check(read.Title == "老歌" && read.TrackNumber == 9 && read.Genre == "Pop", "ID3v1.1 legacy Chinese");
            }
            finally { CultureInfo.CurrentCulture = culture; }
            File.WriteAllBytes(mp3, [.. "ID3"u8, 4, 0, 0, 127, 127, 127, 127, .. "TIT2"u8]);
            check(string.IsNullOrEmpty(TagReader.Read(mp3).Title), "MP3 ignores oversized truncated tag");
            string dsf = Path.Combine(dir.FullName, "tag.dsf");
            File.WriteAllBytes(dsf, [.. "DSD "u8, .. new byte[16], .. BitConverter.GetBytes(28L), .. tag]);
            check(TagReader.Read(dsf).Title == "测试信号" && TagReader.ReadLyrics(dsf) == "test marker",
                "DSF ID3 metadata offset and lyrics");
        }
        finally { dir.Delete(true); }
    }
}
