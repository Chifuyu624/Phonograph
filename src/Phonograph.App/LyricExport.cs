// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Phonograph.Library;

namespace Phonograph.App;

// Keep the same bounded set of online choices as the lyric view. The web
// command only identifies a choice. It supplies neither content nor a target.
internal sealed class LyricMatches
{
    private readonly List<(string Key, MatchItem Item)> _recent = new();
    private string _lookupPath;
    private MatchItem[] _lookup = [];

    internal void Remember(string path, string slot, MatchItem[] results)
    {
        if (slot == "lookup")
        {
            _lookupPath = path;
            _lookup = results;
        }
        else if (results.Length == 1)
            Keep(slot == "pin" ? "id:" + results[0].Id : path, results[0]);
    }

    private void Keep(string key, MatchItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Text)) return;
        _recent.RemoveAll(e => e.Key == key);
        _recent.Add((key, item));
        if (_recent.Count > 64) _recent.RemoveAt(0);
    }

    internal void Selected(JsonObject options)
    {
        if (_lookupPath == null) return;
        var id = options?["pins"]?[_lookupPath]?["id"]?.GetValue<string>();
        var item = _lookup.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        Keep("id:" + id, item);
    }

    internal MatchItem Current(JsonObject options, string current, string path, string id)
    {
        if (string.IsNullOrEmpty(path) || path != current || string.IsNullOrEmpty(id) ||
            options?["lyricExport"]?.GetValue<bool>() != true ||
            options["skipLyrics"]?[path]?.GetValue<bool>() == true) return null;
        var pin = options["pins"]?[path]?["id"]?.GetValue<string>();
        if (pin != null)
        {
            if (pin != id) return null;
            var chosen = _recent.Find(e => e.Key == "id:" + id).Item;
            if (chosen != null) return chosen;
        }
        else if (options["autoLyrics"]?.GetValue<bool>() != true) return null;
        return _recent.Find(e => e.Key == path && e.Item.Id == id).Item;
    }
}

internal static class LyricExport
{
    // A link contains no lyrics. Reading it does not depend on a network request.
    private sealed record Link(string File, string Id, int Offset, string Digest);
    private static readonly Regex OffsetTag = new(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string LinkFile(string dataDir, string path) =>
        Path.Combine(dataDir, "lyrics", Digest(Path.GetFullPath(path).ToUpperInvariant()) + ".export.json");
    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // Positive user delay means a smaller LRC offset. Do not round timestamps,
    // rewrite duplicate lines, or discard author tags / word timing.
    internal static string WithTiming(string text, int delay)
    {
        if (delay == 0) return text;
        var match = OffsetTag.Match(text);
        long original = 0;
        if (match.Success && !long.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out original)) throw new InvalidDataException();
        string tag = "[offset:" + checked(original - delay).ToString(CultureInfo.InvariantCulture) + "]";
        return match.Success ? OffsetTag.Replace(text, tag, 1) : tag + "\r\n" + text;
    }

    internal static string Write(string directory, string song, MatchItem match, int delay)
    {
        if (string.IsNullOrWhiteSpace(match.Text) || match.Text.Contains('\0') ||
            delay is < -30000 or > 30000) throw new InvalidDataException();
        string stem = Path.GetFileNameWithoutExtension(song);
        if (string.IsNullOrWhiteSpace(stem)) stem = "歌词";
        string extension = match.Timed ? ".lrc" : ".txt";
        string text = match.Text.TrimStart('\uFEFF');
        if (match.Timed) text = WithTiming(text, delay);
        byte[] content = Encoding.UTF8.GetBytes(text);
        if (content.Length > TagReader.LyricLimit) throw new InvalidDataException();
        // Write a complete file before publishing it. Never replace a sidecar,
        // even if another program just created the same filename.
        string temp = Path.Combine(directory, ".phonograph-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(content);
            }
            for (int i = 1; ; i++)
            {
                string name = stem + (i == 1 ? "" : " (" + i + ")") + extension;
                string target = Path.Combine(directory, name);
                try { File.Move(temp, target); created = false; return target; }
                catch (IOException) when (i < 1000 && (File.Exists(target) || Directory.Exists(target))) { }
            }
        }
        finally { if (created) File.Delete(temp); }
    }

    internal static void RememberFile(string dataDir, string song, string target, MatchItem match, int offset)
    {
        string path = LinkFile(dataDir, song);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = match.Text.TrimStart('\uFEFF');
        var link = new Link(target, match.Id, match.Timed ? offset : 0,
            Digest(match.Timed ? WithTiming(text, offset) : text));
        string temp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(link));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static (string Id, string Text) Read(string dataDir, string song, string pin)
    {
        try
        {
            string path = LinkFile(dataDir, song);
            if (!File.Exists(path)) return default;
            using var file = File.OpenRead(path);
            if (file.Length > 65536) return default;
            var link = JsonSerializer.Deserialize<Link>(file);
            if (link == null || string.IsNullOrEmpty(link.Id) || (pin != null && pin != link.Id) ||
                link.Offset is < -30000 or > 30000 || !Path.IsPathFullyQualified(link.File) ||
                Path.GetExtension(link.File) is not (".lrc" or ".txt")) return default;
            string text = TagReader.ReadLyricFile(link.File);
            if (text == null || Digest(text) != link.Digest) return default;
            return (link.Id, WithTiming(text, -link.Offset));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            // A moved file or an unreadable link must not break ordinary lyric resolution.
            return default;
        }
    }
}
