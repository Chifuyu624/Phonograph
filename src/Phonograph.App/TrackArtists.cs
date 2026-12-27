// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Phonograph.Library;

namespace Phonograph.App
{
    public sealed partial class UiBridge
    {
        // Keep assignments independent of the scanner and of library-wide alias rules.
        // Two sources may currently have the same display name. Keep both for unmerge.
        private const string UnknownArtist = "未知艺术家";
        private string TrackArtistPath => Path.Combine(_svc.DataDir, "track-artists.json");
        private Dictionary<string, string[]> _trackArtists = new(StringComparer.OrdinalIgnoreCase);
        private bool _artistFileInvalid;

        private string ArtistText(TrackInfo track) =>
            _trackArtists.TryGetValue(track.Path, out var sources)
                ? string.Join("、", sources.Select(ArtistName).Distinct())
                : ArtistName(track.DisplayArtist);

        private JsonArray ArtistCredits(TrackInfo track)
        {
            if (!_trackArtists.TryGetValue(track.Path, out var sources)) return null;
            var credits = new JsonArray();
            foreach (var source in sources)
                credits.Add(new JsonObject { ["source"] = source, ["name"] = ArtistName(source) });
            return credits;
        }

        private void LoadTrackArtists()
        {
            if (!File.Exists(TrackArtistPath)) return;
            try
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllBytes(TrackArtistPath));
                if (data == null || data.Any(p => string.IsNullOrWhiteSpace(p.Key) ||
                    p.Value == null || p.Value.Length == 0 || p.Value.Any(string.IsNullOrWhiteSpace)))
                    throw new InvalidDataException("艺术家记录格式无效");
                _trackArtists = new(data, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                _artistFileInvalid = true;
                StartupLog.Write("无法读取歌曲艺术家记录 " + ex.Message);
                Post("error", new JsonObject { ["text"] = "无法读取 track-artists.json，已保留原文件并使用原始标签。" });
            }
        }

        private string[] EditArtists(string[] sources, string mode, string[] names, string from)
        {
            if (mode == "rename")
            {
                if (!sources.Any(s => ArtistName(s) == from))
                    throw new InvalidDataException("艺术家已变化，请重新选择");
                return sources.Select(s => ArtistName(s) == from ? names[0] : s).Distinct().ToArray();
            }
            var result = new List<string>();
            if (mode == "append")
                result.AddRange(sources.Where(s => !string.IsNullOrWhiteSpace(s) && ArtistName(s) != UnknownArtist));
            foreach (var name in names)
            {
                if (mode == "append" && result.Any(s => ArtistName(s) == name)) continue;
                // Reusing a merged name must not change the identity of a previous credit.
                var previous = sources.Where(s => ArtistName(s) == name);
                result.AddRange(previous.DefaultIfEmpty(name));
            }
            return result.Distinct().ToArray();
        }

        private void SaveTrackArtists(JsonObject msg)
        {
            try
            {
                if (_artistFileInvalid) throw new InvalidDataException("请先检查配置目录的 track-artists.json");
                string mode = msg["mode"]?.GetValue<string>();
                string from = msg["from"]?.GetValue<string>();
                var paths = msg["paths"]?.Deserialize<string[]>();
                var names = msg["names"]?.Deserialize<string[]>() ?? Array.Empty<string>();
                if (mode is not ("append" or "replace" or "missing" or "rename" or "reset") ||
                    paths == null || paths.Length == 0 || paths.Any(string.IsNullOrWhiteSpace) ||
                    (mode != "reset" && names.Length == 0) ||
                    (mode == "rename" && (string.IsNullOrWhiteSpace(from) || from == UnknownArtist || names.Length != 1)) ||
                    names.Any(n => string.IsNullOrWhiteSpace(n) || n.Trim() != n || n.Length > 256 ||
                        n.Any(char.IsControl) || n == UnknownArtist || ArtistName(n) != n))
                    throw new InvalidDataException("请检查所选歌曲和艺术家名称");

                var pending = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = new Dictionary<string, string[]>(_trackArtists, StringComparer.OrdinalIgnoreCase);
                int changed = 0;
                foreach (var track in _svc.Library.Tracks)
                {
                    if (!pending.Remove(track.Path)) continue;
                    if (mode == "missing" && ArtistText(track) != UnknownArtist) continue;
                    if (mode == "reset")
                    {
                        if (next.Remove(track.Path)) changed++;
                        continue;
                    }
                    var current = next.GetValueOrDefault(track.Path) ?? new[] { track.DisplayArtist };
                    var result = EditArtists(current, mode, names, from);
                    if (current.SequenceEqual(result)) continue;
                    if (result.Length == 1 && result[0] == track.DisplayArtist) next.Remove(track.Path);
                    else next[track.Path] = result;
                    changed++;
                }
                if (pending.Count > 0) throw new InvalidDataException("有歌曲已不在资料库中，请重新选择");
                if (changed > 0)
                {
                    string temp = TrackArtistPath + "." + Environment.ProcessId + ".tmp";
                    File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next));
                    if (File.Exists(TrackArtistPath)) File.Replace(temp, TrackArtistPath, TrackArtistPath + ".bak");
                    else File.Move(temp, TrackArtistPath);
                    _trackArtists = next;
                }
                Post("trackArtistsSaved", new JsonObject { ["changed"] = changed });
            }
            catch (Exception ex)
            {
                Post("trackArtistsSaved", new JsonObject { ["error"] = ex.Message });
                return;
            }
            if (_mediaPath != null)
            {
                _mediaPath = null;
                UpdateSystemMedia();
            }
        }
    }
}
