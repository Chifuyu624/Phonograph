// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Phonograph.Library;

namespace Phonograph.App
{
    public sealed partial class UiBridge
    {
        // Each operation remembers the original groups, not a snapshot of track paths.
        // Retain earlier operations so undoing a combined group restores its children.
        private sealed record MergeRule(string Id, string Type, string Name,
            string[] Sources, string[] Parents, string[] Labels);
        private static readonly JsonSerializerOptions MergeOptions = new(JsonSerializerDefaults.Web);
        private static readonly Regex DiscFolder = new(@"[\\/](?:cd|disc|disk)\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private string TagMergePath => Path.Combine(_svc.DataDir, "tag-merges.json");
        private MergeRule[] _merges = Array.Empty<MergeRule>();
        private Dictionary<string, MergeRule> _artistMerges = new();
        private Dictionary<string, MergeRule> _albumMerges = new();
        private bool _mergeFileInvalid;

        // Windows folder names cannot contain '|'. Preserve the existing CD1/CD2 grouping.
        private static string AlbumSource(TrackInfo t) =>
            DiscFolder.Replace(Path.GetDirectoryName(t.Path) ?? "", "") + "|" + t.DisplayAlbum;
        private string ArtistName(string raw) =>
            raw != null && _artistMerges.TryGetValue(raw, out var rule) ? rule.Name : raw;
        private string AlbumName(TrackInfo t) =>
            _albumMerges.TryGetValue(AlbumSource(t), out var rule) ? rule.Name : t.DisplayAlbum;
        private JsonNode TagMergeJson() => JsonSerializer.SerializeToNode(_merges, MergeOptions);

        private void SetTagMerges(MergeRule[] rules, bool persist)
        {
            if (rules == null) throw new InvalidDataException("合并记录格式无效");
            var active = new Dictionary<string, MergeRule>();
            var ids = new HashSet<string>();
            foreach (var rule in rules)
            {
                if (rule == null || rule.Type is not ("album" or "artist") ||
                    !Guid.TryParseExact(rule.Id, "D", out _) || !ids.Add(rule.Id) ||
                    string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 256 ||
                    rule.Sources == null || rule.Sources.Length < 2 || rule.Sources.Any(string.IsNullOrEmpty) ||
                    rule.Labels == null || rule.Labels.Length < 2 || rule.Parents == null)
                    throw new InvalidDataException("请检查合并名称和所选条目");
                var members = rule.Sources.ToHashSet();
                foreach (var parent in rule.Parents)
                    if (!active.Remove(parent, out var prior) || prior.Type != rule.Type ||
                        !members.IsSupersetOf(prior.Sources))
                        throw new InvalidDataException("合并关系已变化，请重新选择");
                active.Add(rule.Id, rule);
            }
            var artists = new Dictionary<string, MergeRule>();
            var albums = new Dictionary<string, MergeRule>();
            foreach (var rule in active.Values)
            {
                var map = rule.Type == "artist" ? artists : albums;
                foreach (string source in rule.Sources)
                    if (!map.TryAdd(source, rule)) throw new InvalidDataException("同一条目不能同时加入两组合并");
            }
            if (persist)
            {
                string temp = TagMergePath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(rules, MergeOptions));
                if (File.Exists(TagMergePath)) File.Replace(temp, TagMergePath, TagMergePath + ".bak");
                else File.Move(temp, TagMergePath);
            }
            _artistMerges = artists;
            _albumMerges = albums;
            _merges = rules;
        }

        private void LoadTagMerges()
        {
            try
            {
                if (File.Exists(TagMergePath))
                    SetTagMerges(JsonSerializer.Deserialize<MergeRule[]>(File.ReadAllBytes(TagMergePath), MergeOptions), false);
            }
            catch (Exception ex)
            {
                _mergeFileInvalid = true;
                StartupLog.Write("无法载入标签合并记录 " + ex.Message);
                Post("error", new JsonObject { ["text"] = "无法读取 tag-merges.json，已保留原文件并使用原始标签。" });
            }
        }

        private void SaveTagMerges(JsonObject msg)
        {
            try
            {
                if (_mergeFileInvalid) throw new InvalidDataException("请先检查配置目录的 tag-merges.json");
                SetTagMerges(msg["rules"]?.Deserialize<MergeRule[]>(MergeOptions), true);
                Post("tagMergesSaved", new JsonObject { ["rules"] = TagMergeJson() });
            }
            catch (Exception ex)
            {
                Post("tagMergesSaved", new JsonObject { ["error"] = ex.Message });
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
