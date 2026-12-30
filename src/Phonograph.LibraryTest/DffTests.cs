// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;
using System.Text;
using NAudio.Wave.Asio;
using Phonograph.Audio;
using Phonograph.Audio.Dsd;
using Phonograph.Library;

internal static class DffTests
{
    private static byte[] Number(int n)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(data, n);
        return data;
    }

    private static byte[] Chunk(string name, byte[] data)
    {
        var bytes = new byte[12 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(name).CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(4), data.Length);
        data.CopyTo(bytes, 12);
        return bytes;
    }

    internal static byte[] Fixture(int rate, string compression = "DSD ", string sound = "DSD ",
        string layout = "SLFTSRGT", bool partial = false)
    {
        var samples = new byte[8194];
        for (int i = 0; i < 8192; i += 4)
        {
            samples[i] = 0x80; samples[i+1] = 0xfe;
            samples[i+2] = 0x2c; samples[i+3] = 0x03;
        }
        samples[8192] = 0x40; samples[8193] = 0x10;
        var prop = Chunk("PROP", [.. "SND "u8, .. Chunk("FS  ", Number(rate * 16)),
            .. Chunk("CHNL", [0, 2, .. Encoding.ASCII.GetBytes(layout)]),
            .. Chunk("CMPR", [.. Encoding.ASCII.GetBytes(compression), 0])]);
        var info = Chunk("DIIN", [.. Chunk("DITI", [.. Number(4), .. "Test"u8]),
            .. Chunk("DIAR", [.. Number(6), .. "Artist"u8])]);
        var tag = Chunk("ID3 ", [.. "ID3"u8, 3,0,0,0,0,0,16, .. "TALB"u8, .. Number(6), 0,0,3, .. "Album"u8]);
        return Chunk("FRM8", [.. "DSD "u8, .. Chunk("FVER", [1,5,0,0]), .. Chunk("JUNK", [7,9,1]),
            .. prop, .. Chunk(sound, partial ? samples[..^1] : samples), .. info, .. tag]);
    }

    internal static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("Phonograph-Dff-");
        try
        {
            foreach (int rate in new[] {176400,352800,705600})
            {
                var path = Path.Combine(dir.FullName, $"raw-{rate}.DFF");
                var data = Fixture(rate);
                File.WriteAllBytes(path, data);
                var probe = AudioSpecProbe.Probe(path);
                check(AudioDecoderFactory.IsSupported(path) && probe?.DsdRate == rate*16 &&
                    probe.Channels == 2 && !probe.DstCompressed, $"DFF spec {rate}");
                using (var payload = new DsfPayloadReader(path, rate, TimeSpan.FromSeconds(2047d / rate)))
                {
                    byte[] last = new byte[12];
                    check(payload.Read(last,0,12)==8 && Convert.ToHexString(last)=="802CFE034069106900000000",
                        $"DFF seek, MSB order, channel split and last half frame {rate}");
                }
                DopTests.TestAsio(path, AsioSampleType.Int24LSB, check, rate:rate);
                var dsf = DopTests.Fixture(8, rate);
                using var reference = AudioDecoderFactory.Open(dsf, out _);
                using var pcm = AudioDecoderFactory.Open(path, out var spec);
                byte[] expected = new byte[reference.Length], actual = new byte[pcm.Length];
                reference.ReadExactly(expected);
                pcm.ReadExactly(actual);
                check(spec.DsdRate == rate*16 && actual.SequenceEqual(expected) && pcm.Read(actual,0,8)==0,
                    $"DFF PCM equals planar DSF {rate}");
                var start = TimeSpan.FromSeconds(100d / pcm.WaveFormat.SampleRate);
                using var seek = AudioDecoderFactory.OpenAt(path, start, out _);
                byte[] slice = new byte[128];
                seek.ReadExactly(slice);
                check(slice.SequenceEqual(expected.Skip(800).Take(slice.Length)) &&
                    File.ReadAllBytes(path).SequenceEqual(data), $"DFF PCM seek, source unchanged {rate}");
            }

            var dst = Path.Combine(dir.FullName, "compressed.dff");
            File.WriteAllBytes(dst, Fixture(705600,"DST ","DST "));
            var library = new LibraryScanner();
            library.AddRoot(dir.FullName);
            library.Scan();
            check(library.Tracks.Count == 4 && library.Tracks.All(t =>
                t.Title == "Test" && t.Artist == "Artist" && t.Album == "Album") &&
                library.Tracks.Single(t=>t.Path==dst).Spec.DstCompressed, "DFF library scan, DIIN, ID3 and DST identification");
            TrackCache.Save(dir.FullName, library.Tracks);
            check(TrackCache.Load(dir.FullName).Single(t=>t.Path==dst).Spec.DstCompressed, "DFF cache preserves DST");
            bool blocked = false, blockedDop = false;
            try { using var bad = AudioDecoderFactory.Open(dst, out _); }
            catch (NotSupportedException ex) when (ex.Message.Contains("DST")) { blocked = true; }
            try { using var bad = new DsfPayloadReader(dst, 705600, TimeSpan.Zero); }
            catch (NotSupportedException ex) when (ex.Message.Contains("DST")) { blockedDop = true; }
            check(blocked && blockedDop, "DST cannot enter PCM or DoP as raw DSD");

            var huge = Fixture(705600);
            BinaryPrimitives.WriteInt64BigEndian(huge.AsSpan(20), long.MaxValue);
            foreach (var data in new[] { huge, Fixture(705600)[..^1], Fixture(705600, "DST "),
                Fixture(705600, layout:"SRGTSLFT"), Fixture(705600, partial:true) })
            {
                bool rejected = false;
                using var input = new MemoryStream(data);
                try { _ = new DsdBlocks(input); }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { rejected = true; }
                check(rejected, "DFF malformed structure rejected");
            }
        }
        finally { dir.Delete(true); }
    }
}
