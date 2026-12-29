// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace Phonograph.Library;

public static partial class TagReader
{
    private const int MaxTag = 64 * 1024 * 1024;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    private static TagResult ReadId3(string path, bool dsf, bool lyricsOnly = false, bool dff = false)
    {
        var result = new TagResult();
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[10];
        long end = file.Length;
        if (dff)
        {
            var info = Audio.Dsd.DffFile.Read(file);
            if (!lyricsOnly)
            {
                result.Title = info.Title;
                result.Artist = info.Artist;
            }
            file.Position = info.TagOffset;
            end = info.TagOffset + info.TagLength;
        }
        else if (dsf)
        {
            if (file.Length < 28) return result;
            file.ReadExactly(header[..4]);
            if (!header[..4].SequenceEqual("DSD "u8)) return result;
            file.Position = 20;
            file.ReadExactly(header[..8]);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(header);
            if (offset < 28 || offset > file.Length - 10) return result;
            file.Position = offset;
        }
        if (end - file.Position >= 10)
        {
            file.ReadExactly(header);
            int size = SyncSafe(header[6..]);
            if (header[..3].SequenceEqual("ID3"u8) && header[3] is >= 2 and <= 4 &&
                size is > 0 and <= MaxTag && size <= end - file.Position)
            {
                int version = header[3], flags = header[5];
                if (version < 4 && (flags & 0x80) != 0)
                {
                    // v2.2/3 apply unsynchronisation to the entire tag, including frame headers.
                    var raw = new byte[size];
                    file.ReadExactly(raw);
                    using var decoded = new MemoryStream(raw, 0, RemoveEscapes(raw), writable:false);
                    ReadFrames(decoded, decoded.Length, version, flags, lyricsOnly, result);
                }
                else ReadFrames(file, file.Position + size, version, flags, lyricsOnly, result);
            }
        }
        if (!dsf && !dff && !lyricsOnly && file.Length >= 128) ReadV1(file, result);
        return result;
    }

    private static int SyncSafe(ReadOnlySpan<byte> bytes) =>
        (bytes[0] | bytes[1] | bytes[2] | bytes[3]) > 127 ? -1 :
        bytes[0] << 21 | bytes[1] << 14 | bytes[2] << 7 | bytes[3];

    private static int RemoveEscapes(Span<byte> bytes)
    {
        int n = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[n++] = bytes[i];
            if (bytes[i] == 255 && i + 1 < bytes.Length && bytes[i + 1] == 0) i++;
        }
        return n;
    }

    private static void ReadFrames(Stream stream, long end, int version, int flags, bool lyricsOnly, TagResult tag)
    {
        Span<byte> h = stackalloc byte[10];
        if ((flags & 0x40) != 0)
        {
            if (version == 2 || end - stream.Position < 4) return;
            stream.ReadExactly(h[..4]);
            // 2.4 counts the size field, 2.3 does not.
            int skip = version == 4 ? SyncSafe(h) - 4 : BinaryPrimitives.ReadInt32BigEndian(h);
            if (skip < 2 || skip > end - stream.Position) return;
            stream.Position += skip;
        }
        int headerSize = version == 2 ? 6 : 10;
        bool front = false;
        for (int frames = 0; frames < 4096 && end - stream.Position >= headerSize; frames++)
        {
            stream.ReadExactly(h[..headerSize]);
            if (h[0] == 0) break;
            string id = Encoding.ASCII.GetString(h[..(version == 2 ? 3 : 4)]);
            int count = version switch
            {
                2 => h[3] << 16 | h[4] << 8 | h[5],
                3 => BinaryPrimitives.ReadInt32BigEndian(h[4..]),
                _ => SyncSafe(h[4..])
            };
            if (count < 0 || count > end - stream.Position) break;
            int options = version == 2 ? 0 : h[9];
            bool lyrics = id is "USLT" or "ULT";
            bool picture = id is "APIC" or "PIC";
            // Ignore compressed, encrypted, grouped or unrelated frames. In particular
            // a lyrics request need not allocate an entire embedded cover.
            if (count == 0 || lyricsOnly != lyrics || (options & (version == 4 ? 0xfc : 0xff)) != 0 ||
                (picture ? front || count > 24 * 1024 * 1024 :
                 count > LyricLimit || !lyrics && (id[0] != 'T' || id is "TXXX" or "TXX")))
            {
                stream.Position += count;
                continue;
            }
            var frame = new byte[count];
            stream.ReadExactly(frame);
            if (version == 4 && ((options & 2) != 0 || (flags & 0x80) != 0))
                count = RemoveEscapes(frame);
            int offset = (options & 1) == 0 ? 0 : 4; // v2.4 data length indicator
            if (count <= offset + 1) continue;
            int encoding = frame[offset];
            if (encoding > 3) continue;
            ReadOnlySpan<byte> data = frame.AsSpan(offset + 1, count - offset - 1);
            if (picture)
            {
                front = ReadPicture(data, id == "PIC", encoding, tag);
                continue;
            }
            if (lyrics)
            {
                if (data.Length < 4) continue;
                data = AfterDescription(data[3..], encoding);
            }
            string value = DecodeText(data, encoding);
            if (string.IsNullOrWhiteSpace(value)) continue;
            switch (id)
            {
                case "TIT2": case "TT2": tag.Title ??= value; break;
                case "TPE1": case "TP1": tag.Artist ??= value; break;
                case "TPE2": case "TP2": tag.AlbumArtist ??= value; break;
                case "TALB": case "TAL": tag.Album ??= value; break;
                case "TCON": case "TCO": tag.Genre ??= GenreName(value); break;
                case "TRCK": case "TRK": tag.TrackNumber = ParseLeadingInt(value); break;
                case "TPOS": case "TPA": tag.DiscNumber = ParseLeadingInt(value); break;
                case "TDRC": case "TYER": case "TYE":
                    if (tag.Year == 0) tag.Year = ParseLeadingInt(value);
                    break;
                case "USLT": case "ULT": tag.Lyrics = value; return;
            }
        }
    }

    private static ReadOnlySpan<byte> AfterDescription(ReadOnlySpan<byte> data, int enc)
    {
        int step = enc is 1 or 2 ? 2 : 1;
        for (int i = 0; i + step <= data.Length; i += step)
            if (data[i] == 0 && (step == 1 || data[i+1] == 0)) return data[(i+step)..];
        return default;
    }

    private static bool ReadPicture(ReadOnlySpan<byte> data, bool v22, int enc, TagResult tag)
    {
        int typeAt = v22 ? 3 : data.IndexOf((byte)0) + 1;
        if (typeAt < 1 || typeAt >= data.Length || data.StartsWith("-->"u8)) return false;
        byte type = data[typeAt];
        if (type is 1 or 2 || (tag.PictureData != null && type != 3)) return false;
        return SavePicture(AfterDescription(data[(typeAt+1)..], enc), type, tag);
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes, int enc)
    {
        if (bytes.IsEmpty) return null;
        string value = enc switch
        {
            0 => LegacyText(bytes),
            1 when bytes.StartsWith(new byte[]{0xfe,0xff}) => Encoding.BigEndianUnicode.GetString(bytes),
            1 => Encoding.Unicode.GetString(bytes),
            2 => Encoding.BigEndianUnicode.GetString(bytes),
            _ => Encoding.UTF8.GetString(bytes)
        };
        return value.Trim('\0',' ','\uFEFF').Replace("\0", " / ");
    }

    // Some older rippers used the local code page even for ISO-8859-1 frames.
    // Never discard undecodable bytes by substituting replacement characters.
    private static string LegacyText(ReadOnlySpan<byte> data)
    {
        try { return StrictUtf8.GetString(data); }
        catch (DecoderFallbackException) { }
        int codePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        if (codePage is 936 or 950 or 932 or 949)
        {
            var local = CodePagesEncodingProvider.Instance.GetEncoding(codePage,
                EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            try { if (local != null) return local.GetString(data); }
            catch (DecoderFallbackException) { }
        }
        return Encoding.Latin1.GetString(data);
    }

    private static void ReadV1(Stream stream, TagResult tag)
    {
        Span<byte> b = stackalloc byte[128];
        stream.Position = stream.Length - b.Length;
        stream.ReadExactly(b);
        if (!b[..3].SequenceEqual("TAG"u8)) return;
        static string Field(ReadOnlySpan<byte> data)
        {
            int n = data.IndexOf((byte)0);
            return DecodeText(n < 0 ? data : data[..n], 0);
        }
        tag.Title ??= Field(b.Slice(3,30));
        tag.Artist ??= Field(b.Slice(33,30));
        tag.Album ??= Field(b.Slice(63,30));
        if (tag.Year == 0) tag.Year = ParseLeadingInt(Field(b.Slice(93,4)));
        if (tag.TrackNumber == 0 && b[125] == 0) tag.TrackNumber = b[126];
        if (tag.Genre == null && b[127] < Genres.Length) tag.Genre = Genres[b[127]];
    }

    private static string GenreName(string text)
    {
        string number = text.Trim('(',')');
        return byte.TryParse(number, out var n) && n < Genres.Length ? Genres[n] : text;
    }

    private static readonly string[] Genres = (
        "Blues|Classic Rock|Country|Dance|Disco|Funk|Grunge|Hip-Hop|Jazz|Metal|New Age|Oldies|Other|Pop|R&B|Rap|" +
        "Reggae|Rock|Techno|Industrial|Alternative|Ska|Death Metal|Pranks|Soundtrack|Euro-Techno|Ambient|Trip-Hop|" +
        "Vocal|Jazz+Funk|Fusion|Trance|Classical|Instrumental|Acid|House|Game|Sound Clip|Gospel|Noise|Alternative Rock|" +
        "Bass|Soul|Punk|Space|Meditative|Instrumental Pop|Instrumental Rock|Ethnic|Gothic|Darkwave|Techno-Industrial|" +
        "Electronic|Pop-Folk|Eurodance|Dream|Southern Rock|Comedy|Cult|Gangsta|Top 40|Christian Rap|Pop/Funk|Jungle|" +
        "Native American|Cabaret|New Wave|Psychedelic|Rave|Showtunes|Trailer|Lo-Fi|Tribal|Acid Punk|Acid Jazz|Polka|" +
        "Retro|Musical|Rock & Roll|Hard Rock").Split('|');
}
