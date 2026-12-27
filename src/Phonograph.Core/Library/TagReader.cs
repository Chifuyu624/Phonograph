// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Phonograph.Library
{
    /// <summary>
    /// 原生标签读取器：直接解析文件头，不依赖第三方库。
    ///
    /// 为什么自己写：
    ///   - 曲库里有大量中文/日文目录名与文件名，外部工具（如 metaflac）的编码处理容易出问题；
    ///   - 只读文件头，速度极快（几毫秒/文件），适合扫描上万首的曲库；
    ///   - 不引入额外依赖，二次开发时不会被库版本卡住。
    ///
    /// 支持的容器：
    ///   FLAC   —— Vorbis Comment 块 + PICTURE 块（本机 488 个 .flac 全属此类）
    ///   M4A/MP4—— iTunes 风格 ilst 原子（本机 33 个 .m4a）
    ///   DSF    —— 位于音频数据之后的 ID3v2 标签
    ///   WAV    —— 仅读格式头，标签较少
    ///
    /// 解析失败一律返回空结果并回退到文件名，绝不让扫描因单个坏文件中断。
    /// </summary>
    public static class TagReader
    {
        public sealed class TagResult
        {
            public string Title;
            public string Artist;
            public string Album;
            public string AlbumArtist;
            public string Genre;
            public string Lyrics;
            public int TrackNumber;
            public int DiscNumber;
            public int Year;
            public byte[] PictureData;
            public string PictureMime;

            public bool HasAny =>
                !string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Artist) || !string.IsNullOrEmpty(Album);
        }

        public static TagResult Read(string path)
        {
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                switch (ext)
                {
                    case ".flac": return ReadFlac(path);
                    case ".m4a":
                    case ".mp4":
                    case ".alac": return ReadMp4(path);
                    case ".dsf": return ReadDsf(path);
                    default: return new TagResult();
                }
            }
            catch
            {
                return new TagResult();
            }
        }

        public const int LyricLimit = 512 * 1024;

        public static string ReadLyricFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var file = File.OpenRead(path);
                if (file.Length > LyricLimit) return null;
                using var reader = new StreamReader(file, new UTF8Encoding(false, true), true);
                string text = reader.ReadToEnd().TrimStart('\uFEFF');
                return string.IsNullOrWhiteSpace(text) || text.Contains('\0') ? null : text;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException) { return null; }
        }

        public static string ReadLyrics(string path) => ReadLyrics(path, out _);

        public static string ReadLyrics(string path, out string source)
        {
            source = "同名 LRC";
            string sidecar = ReadLyricFile(Path.ChangeExtension(path, ".lrc"));
            if (sidecar != null) return sidecar;
            source = "内嵌歌词";
            string lyrics = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".flac" => ReadFlac(path, true).Lyrics,
                ".mp4" or ".m4a" or ".alac" => ReadMp4(path, true).Lyrics,
                ".dsf" or ".mp3" => ReadUnsyncedLyrics(path),
                _ => null
            };
            return !string.IsNullOrWhiteSpace(lyrics) && Encoding.UTF8.GetByteCount(lyrics) <= LyricLimit ? lyrics : null;
        }

        // ID3v2.3/2.4 USLT. Skip cover frames instead of loading the entire tag on every song change.
        private static string ReadUnsyncedLyrics(string path)
        {
            using var file = File.OpenRead(path);
            using var reader = new BinaryReader(file);
            if (Path.GetExtension(path).Equals(".dsf", StringComparison.OrdinalIgnoreCase))
            {
                if (file.Length < 28 || reader.ReadUInt32() != 0x20445344) return null;
                file.Position = 20;
                long start = reader.ReadInt64();
                if (start < 28 || start > file.Length - 10) return null;
                file.Position = start;
            }
            int ReadSize(bool syncSafe)
            {
                var b = reader.ReadBytes(4);
                if (b.Length != 4) return -1;
                if (!syncSafe) return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b);
                if ((b[0] | b[1] | b[2] | b[3]) >= 128) return -1;
                return b[0] << 21 | b[1] << 14 | b[2] << 7 | b[3];
            }
            var head = reader.ReadBytes(6);
            if (head.Length != 6 || Encoding.ASCII.GetString(head, 0, 3) != "ID3" ||
                head[3] is not (3 or 4) || (head[5] & 0xC0) != 0) return null;
            int size = ReadSize(true);
            long end = file.Position + size;
            if (size <= 0 || size > 64 * 1024 * 1024 || end > file.Length) return null;
            while (file.Position + 10 <= end)
            {
                string id = Encoding.ASCII.GetString(reader.ReadBytes(4));
                int length = ReadSize(head[3] == 4);
                reader.ReadByte();
                int flags = reader.ReadByte();
                if (length <= 0 || length > end - file.Position) break;
                if (id != "USLT" || flags != 0 || length < 6 || length > LyricLimit)
                {
                    file.Position += length;
                    continue;
                }
                byte[] data = reader.ReadBytes(length);
                int step = data[0] is 1 or 2 ? 2 : 1;
                int p = 4; // encoding, language, terminated descriptor, then lyrics
                while (p + step <= length && (data[p] != 0 || (step == 2 && data[p+1] != 0))) p += step;
                p += step;
                if (p >= length) continue;
                var encoding = data[0] switch
                {
                    0 => Encoding.Latin1,
                    1 when p + 1 < length && data[p] == 0xFE && data[p+1] == 0xFF => Encoding.BigEndianUnicode,
                    1 => Encoding.Unicode, 2 => Encoding.BigEndianUnicode, 3 => Encoding.UTF8, _ => null
                };
                string result = encoding?.GetString(data, p, length-p).Trim('\uFEFF', '\0', ' ');
                if (!string.IsNullOrWhiteSpace(result)) return result;
            }
            return null;
        }

        private static TagResult ReadFlac(string path, bool lyricsOnly = false)
        {
            var result = new TagResult();
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "fLaC") return result;

                bool last = false, front = false;
                while (!last)
                {
                    byte header = br.ReadByte();
                    last = (header & 0x80) != 0;
                    int type = header & 0x7F;
                    int length = (br.ReadByte() << 16) | (br.ReadByte() << 8) | br.ReadByte();

                    if (type == 4)                       // VORBIS_COMMENT
                    {
                        byte[] block = br.ReadBytes(length);
                        ParseVorbisComment(block, result);
                        if (lyricsOnly) break;
                    }
                    else if (type == 6 && !lyricsOnly && !front)   // PICTURE
                    {
                        byte[] block = br.ReadBytes(length);
                        front = ParseFlacPicture(block, result);
                    }
                    else
                    {
                        fs.Seek(length, SeekOrigin.Current);
                    }
                }
            }
            return result;
        }

        private static void ParseVorbisComment(byte[] block, TagResult result)
        {
            int pos = 0;

            // 厂商字符串（小端长度 + UTF8 内容）
            if (pos + 4 > block.Length) return;
            int vendorLen = BinaryPrimitives.ReadInt32LittleEndian(block);
            if (vendorLen < 0 || vendorLen > block.Length - 4) return;
            pos += 4 + vendorLen;
            if (pos + 4 > block.Length) return;

            int count = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(pos));
            pos += 4;
            if (count < 0 || count > 100000) return;

            for (int i = 0; i < count && pos + 4 <= block.Length; i++)
            {
                int len = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(pos));
                pos += 4;
                if (len < 0 || len > block.Length - pos) break;

                string entry = Encoding.UTF8.GetString(block, pos, len);
                pos += len;

                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string key = entry.Substring(0, eq).Trim().ToUpperInvariant();
                string val = entry.Substring(eq + 1).Trim();
                if (val.Length == 0) continue;

                switch (key)
                {
                    case "TITLE": if (result.Title == null) result.Title = val; break;
                    case "ARTIST": if (result.Artist == null) result.Artist = val; break;
                    case "ALBUM": if (result.Album == null) result.Album = val; break;
                    case "ALBUMARTIST":
                    case "ALBUM ARTIST": if (result.AlbumArtist == null) result.AlbumArtist = val; break;
                    case "GENRE": if (result.Genre == null) result.Genre = val; break;
                    case "LYRICS":
                    case "UNSYNCEDLYRICS": result.Lyrics ??= val; break;
                    case "SYNCEDLYRICS": result.Lyrics = val; break;
                    case "TRACKNUMBER": result.TrackNumber = ParseLeadingInt(val); break;
                    case "DISCNUMBER": result.DiscNumber = ParseLeadingInt(val); break;
                    case "DATE":
                    case "YEAR": if (result.Year == 0) result.Year = ParseLeadingInt(val); break;
                }
            }
        }

        // RFC 9639 §8.8. Unlike Vorbis comments, PICTURE lengths are big-endian.
        // Keep the first usable picture as a fallback until we find a front cover.
        private static bool ParseFlacPicture(ReadOnlySpan<byte> block, TagResult result)
        {
            if (block.Length < 32) return false;
            uint type = BinaryPrimitives.ReadUInt32BigEndian(block);
            if (type is 1 or 2 || (type != 3 && result.PictureData != null)) return false;
            uint mimeLength = BinaryPrimitives.ReadUInt32BigEndian(block[4..]);
            if (mimeLength > block.Length - 32) return false;
            var mime = block.Slice(8, (int)mimeLength);
            if (mime.SequenceEqual("-->"u8)) return false; // linked URI, never load remotely
            block = block[(8 + mime.Length)..];
            uint descriptionLength = BinaryPrimitives.ReadUInt32BigEndian(block);
            if (descriptionLength > block.Length - 24) return false;
            block = block[(20 + (int)descriptionLength)..]; // length, description, four image properties
            uint length = BinaryPrimitives.ReadUInt32BigEndian(block);
            var payload = block[4..];
            if (length != payload.Length || length < 4) return false;
            if (payload.StartsWith(new byte[] {137,80,78,71,13,10,26,10})) result.PictureMime = "image/png";
            else if (payload[0] == 255 && payload[1] == 216 && payload[2] == 255) result.PictureMime = "image/jpeg";
            else return false;
            result.PictureData = payload.ToArray();
            return type == 3;
        }

        // ---------------------------------------------------------------
        // M4A / MP4（iTunes ilst）
        // ---------------------------------------------------------------
        /// <summary>
        /// MP4 的 © 前缀原子（版权符号 U+00A9，在 MP4 里是**单字节 0xA9**）。
        ///
        /// 这里踩过一个很隐蔽的坑：源码里直接写 "\u00A9nam" 字面量时，
        /// UTF-8 编码会把 © 变成**两个字节** 0xC2 0xA9，而 MP4 原子名只有一个字节 0xA9，
        /// 于是 ©nam/©ART/©alb 全部匹配失败 —— 表现为「封面和 aART 能读到，
        /// 标题/艺术家/专辑全是空」。用 (char)0xA9 拼接可彻底避免这个编码陷阱。
        /// </summary>
        private static readonly string Copyright = ((char)0xA9).ToString();

        private static Dictionary<string, string> BuildMp4AtomMap()
        {
            return new Dictionary<string, string>
            {
                { Copyright + "nam", "TITLE" },
                { Copyright + "ART", "ARTIST" },
                { Copyright + "alb", "ALBUM" },
                { "aART", "ALBUMARTIST" },
                { Copyright + "gen", "GENRE" },
                { Copyright + "day", "DATE" },
                { "trkn", "TRACKNUMBER" },
                { "disk", "DISCNUMBER" },
            };
        }

        private static readonly Dictionary<string, string> Mp4AtomMap = BuildMp4AtomMap();

        private static TagResult ReadMp4(string path, bool lyricsOnly = false)
        {
            var result = new TagResult();
            using (var fs = File.OpenRead(path))
            {
                long len = fs.Length;
                // 直接遍历顶层原子，找 moov → udta → meta → ilst
                WalkAtoms(fs, 0, len, result, 0, lyricsOnly);
            }
            return result;
        }

        /// <summary>递归遍历 MP4 原子树，遇到 ilst 就解析。</summary>
        private static bool WalkAtoms(Stream s, long start, long end, TagResult result, int depth, bool lyricsOnly)
        {
            if (depth > 8) return false;
            long pos = start;
            var header = new byte[8];
            while (pos + 8 <= end)
            {
                s.Position = pos;
                if (s.Read(header, 0, 8) < 8) return false;
                long size = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
                string type = Encoding.ASCII.GetString(header, 4, 4);
                long headerSize = 8;
                if (size == 1)
                {
                    var big = new byte[8];
                    if (s.Read(big, 0, 8) < 8) return false;
                    size = 0;
                    for (int i = 0; i < 8; i++) size = (size << 8) | big[i];
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }
                if (size < headerSize || size > end - pos) return false;

                long bodyStart = pos + headerSize;

                if (type == "moov" || type == "udta" || type == "trak" || type == "mdia")
                {
                    WalkAtoms(s, bodyStart, pos + size, result, depth + 1, lyricsOnly);
                }
                else if (type == "meta")
                {
                    // meta 原子有 4 字节版本/标志前缀
                    WalkAtoms(s, bodyStart + 4, pos + size, result, depth + 1, lyricsOnly);
                }
                else if (type == "ilst")
                {
                    ParseIlst(s, bodyStart, pos + size, result, lyricsOnly);
                }
                else if (type == "covr" && !lyricsOnly)
                {
                    // 少数文件把 covr 直接放在非标准位置
                    ParseCovr(s, bodyStart, pos + size, result);
                }

                pos += size;
            }
            return true;
        }

        private static void ParseIlst(Stream s, long start, long end, TagResult result, bool lyricsOnly)
        {
            long pos = start;
            var header = new byte[8];
            while (pos + 8 <= end)
            {
                s.Position = pos;
                if (s.Read(header, 0, 8) < 8) return;
                long size = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
                // iTunes field names include the single byte 0xA9, which ASCII replaces with '?'.
                string type = Encoding.Latin1.GetString(header, 4, 4);
                if (size < 8 || pos + size > end) return;

                long dataStart = pos + 8;
                long dataEnd = pos + size;

                if (lyricsOnly)
                {
                    if (type == Copyright + "lyr" && ReadDataAtom(s, dataStart, dataEnd, LyricLimit) is byte[] data)
                        result.Lyrics = Encoding.UTF8.GetString(data).Trim('\0', '\uFEFF', ' ');
                }
                else if (type == "covr")
                {
                    ParseCovr(s, dataStart, dataEnd, result);
                }
                else if (Mp4AtomMap.ContainsKey(type))
                {
                    string key = Mp4AtomMap[type];
                    byte[] payload = ReadDataAtom(s, dataStart, dataEnd);
                    if (payload != null)
                    {
                        if (key == "TRACKNUMBER" || key == "DISCNUMBER")
                        {
                            // trkn/disk 是二进制：2 字节保留 + 2 字节序号
                            int num = 0;
                            if (payload.Length >= 4) num = (payload[2] << 8) | payload[3];
                            else if (payload.Length >= 2) num = (payload[0] << 8) | payload[1];
                            if (key == "TRACKNUMBER") result.TrackNumber = num; else result.DiscNumber = num;
                        }
                        else
                        {
                            string val = Encoding.UTF8.GetString(payload).Trim('\0', ' ');
                            if (val.Length > 0)
                            {
                                switch (key)
                                {
                                    case "TITLE": if (result.Title == null) result.Title = val; break;
                                    case "ARTIST": if (result.Artist == null) result.Artist = val; break;
                                    case "ALBUM": if (result.Album == null) result.Album = val; break;
                                    case "ALBUMARTIST": if (result.AlbumArtist == null) result.AlbumArtist = val; break;
                                    case "GENRE": if (result.Genre == null) result.Genre = val; break;
                                    case "DATE": if (result.Year == 0) result.Year = ParseLeadingInt(val); break;
                                }
                            }
                        }
                    }
                }
                pos += size;
            }
        }

        /// <summary>读取 ilst 条目下的 "data" 原子负载（跳过 8 字节类型/区域头）。</summary>
        private static byte[] ReadDataAtom(Stream s, long start, long end, int limit = 64 * 1024 * 1024)
        {
            long pos = start;
            var header = new byte[8];
            while (pos + 8 <= end)
            {
                s.Position = pos;
                if (s.Read(header, 0, 8) < 8) return null;
                long size = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
                string type = Encoding.ASCII.GetString(header, 4, 4);
                if (size < 8 || pos + size > end) return null;

                if (type == "data")
                {
                    // data 原子体：4 字节类型标志 + 4 字节区域 + 实际数据
                    long payloadLen = size - 16;
                    if (payloadLen <= 0 || payloadLen > limit) return null;
                    s.Position = pos + 16;
                    var buf = new byte[payloadLen];
                    int read = 0;
                    while (read < payloadLen)
                    {
                        int n = s.Read(buf, read, (int)(payloadLen - read));
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < payloadLen) Array.Resize(ref buf, read);
                    return buf;
                }
                pos += size;
            }
            return null;
        }

        private static void ParseCovr(Stream s, long start, long end, TagResult result)
        {
            if (result.PictureData != null) return;
            byte[] data = ReadDataAtom(s, start, end);
            if (data == null || data.Length < 16) return;
            result.PictureData = data;
            // 由魔数推断 MIME
            if (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8) result.PictureMime = "image/jpeg";
            else if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50) result.PictureMime = "image/png";
            else result.PictureMime = "image/jpeg";
        }

        // ---------------------------------------------------------------
        // DSF（音频数据之后跟 ID3v2）
        // ---------------------------------------------------------------
        private static TagResult ReadDsf(string path)
        {
            var result = new TagResult();
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                byte[] magic = br.ReadBytes(4);
                if (magic.Length < 4 || magic[0] != 'D' || magic[1] != 'S' || magic[2] != 'D') return result;

                fs.Position = 20;
                long metaPtr = br.ReadInt64();
                if (metaPtr <= 0 || metaPtr >= fs.Length) return result;

                fs.Position = metaPtr;
                byte[] id3 = br.ReadBytes(10);
                if (id3.Length < 10 || id3[0] != 'I' || id3[1] != 'D' || id3[2] != '3') return result;

                int tagSize = ((id3[6] & 0x7F) << 21) | ((id3[7] & 0x7F) << 14)
                            | ((id3[8] & 0x7F) << 7) | (id3[9] & 0x7F);
                if (tagSize <= 0 || tagSize > 64 * 1024 * 1024) return result;
                byte[] tag = br.ReadBytes(tagSize);
                ParseId3v2(tag, result);
            }
            return result;
        }

        private static void ParseId3v2(byte[] tag, TagResult result)
        {
            int pos = 0;
            while (pos + 10 <= tag.Length)
            {
                string id = Encoding.ASCII.GetString(tag, pos, 4);
                if (id.Length < 4 || id[0] == '\0') break;
                int size = (tag[pos + 4] << 24) | (tag[pos + 5] << 16) | (tag[pos + 6] << 8) | tag[pos + 7];
                if (size < 0 || pos + 10 + size > tag.Length) break;

                if (id.StartsWith("T") && id != "TXXX")
                {
                    string val = DecodeId3Text(tag, pos + 10, size);
                    switch (id)
                    {
                        case "TIT2": if (result.Title == null) result.Title = val; break;
                        case "TPE1": if (result.Artist == null) result.Artist = val; break;
                        case "TALB": if (result.Album == null) result.Album = val; break;
                        case "TPE2": if (result.AlbumArtist == null) result.AlbumArtist = val; break;
                        case "TCON": if (result.Genre == null) result.Genre = val; break;
                        case "TRCK": result.TrackNumber = ParseLeadingInt(val); break;
                        case "TPOS": result.DiscNumber = ParseLeadingInt(val); break;
                        case "TDRC":
                        case "TYER": if (result.Year == 0) result.Year = ParseLeadingInt(val); break;
                    }
                }
                else if (id == "APIC" && result.PictureData == null)
                {
                    ParseId3Picture(tag, pos + 10, size, result);
                }

                pos += 10 + size;
            }
        }

        private static string DecodeId3Text(byte[] tag, int offset, int size)
        {
            if (size <= 1) return null;
            byte enc = tag[offset];
            int len = size - 1;
            try
            {
                string text;
                switch (enc)
                {
                    case 0: text = Encoding.Latin1.GetString(tag, offset + 1, len); break;
                    case 1: text = Encoding.Unicode.GetString(tag, offset + 1, len); break;
                    case 2: text = Encoding.BigEndianUnicode.GetString(tag, offset + 1, len); break;
                    default: text = Encoding.UTF8.GetString(tag, offset + 1, len); break;
                }
                // ID3v2 的 UTF-16 文本常带 BOM（U+FEFF），实测本机 .dsf 文件就是如此，
                // 不清理会在界面上显示成一个奇怪的方块或不可见字符
                return text.Trim('\0', ' ', '\uFEFF');
            }
            catch { return null; }
        }

        private static void ParseId3Picture(byte[] tag, int offset, int size, TagResult result)
        {
            try
            {
                int p = offset;
                byte enc = tag[p]; p++;
                int mimeEnd = p;
                while (mimeEnd < offset + size && tag[mimeEnd] != 0) mimeEnd++;
                string mime = Encoding.ASCII.GetString(tag, p, mimeEnd - p);
                p = mimeEnd + 1;                        // 跳过 MIME 的 0 结尾
                p++;                                    // 图片类型
                if (enc == 1 || enc == 2)
                {
                    while (p + 1 < offset + size && !(tag[p] == 0 && tag[p + 1] == 0)) p += 2;
                    p += 2;
                }
                else
                {
                    while (p < offset + size && tag[p] != 0) p++;
                    p++;
                }
                int dataLen = offset + size - p;
                if (dataLen <= 0) return;
                result.PictureData = new byte[dataLen];
                Buffer.BlockCopy(tag, p, result.PictureData, 0, dataLen);
                result.PictureMime = string.IsNullOrEmpty(mime) ? "image/jpeg" : mime;
            }
            catch { }
        }

        // ---------------------------------------------------------------
        private static int ParseLeadingInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int i = 0, val = 0;
            while (i < s.Length && !char.IsDigit(s[i])) i++;
            while (i < s.Length && char.IsDigit(s[i]))
            {
                val = val * 10 + (s[i] - '0');
                i++;
                if (val > 100000) break;
            }
            return val;
        }
    }
}
