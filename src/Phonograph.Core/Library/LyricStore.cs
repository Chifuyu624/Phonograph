// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Phonograph.Library
{
    // An offset can be saved on its own. In that case the original lyrics stay live.
    public sealed record LyricChoice(string Text = null, int Offset = 0, bool Instrumental = false);

    public static class LyricStore
    {
        private static string Location(string dataDir, string path)
        {
            var id = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
            return Path.Combine(dataDir, "lyrics", Convert.ToHexString(id) + ".json");
        }

        private static void Validate(LyricChoice choice)
        {
            if (choice == null || choice.Offset is < -30000 or > 30000 ||
                (choice.Instrumental && (choice.Text != null || choice.Offset != 0)) ||
                (choice.Text != null && (string.IsNullOrWhiteSpace(choice.Text) || choice.Text.Contains('\0') ||
                 Encoding.UTF8.GetByteCount(choice.Text) > TagReader.LyricLimit)))
                throw new InvalidDataException("请检查歌词文本或时间偏移量。");
        }

        public static LyricChoice Get(string dataDir, string path)
        {
            string file = Location(dataDir, path);
            if (!File.Exists(file)) return new LyricChoice();
            using var stream = File.OpenRead(file);
            if (stream.Length > 6 * TagReader.LyricLimit + 1024) throw new InvalidDataException();
            var choice = JsonSerializer.Deserialize<LyricChoice>(stream);
            Validate(choice);
            return choice;
        }

        public static void Save(string dataDir, string path, LyricChoice choice)
        {
            Validate(choice);
            string file = Location(dataDir, path);
            if (choice == new LyricChoice())
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(choice));
                File.Move(temp, file, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static string Resolve(string path, LyricChoice choice, string folder, out string source)
        {
            if (choice.Instrumental) { source = "纯音乐"; return null; }
            if (choice.Text != null) { source = "本机保存的歌词"; return choice.Text; }
            var text = TagReader.ReadLyrics(path, out source);
            if (text != null) return text;
            if (!string.IsNullOrEmpty(folder))
            {
                text = TagReader.ReadLyricFile(Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".lrc"));
                if (text != null) { source = "歌词文件夹"; return text; }
            }
            source = "暂无歌词";
            return null;
        }
    }
}
