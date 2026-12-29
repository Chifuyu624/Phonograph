// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Phonograph.Audio;

namespace Phonograph.Library
{
    /// <summary>
    /// 已有索引根据文件大小、修改时间和缓存版本复用音频规格及封面。
    /// 首页就绪后在后台补查旧版缓存和已变更的文件。新文件仍由用户主动扫描。
    /// </summary>
    public static class TrackCache
    {
        /// <summary>缓存格式版本。结构变了就 +1，旧缓存会被自动丢弃。</summary>
        private const int Version = 1;
        private const int CurrentDetails = 3;
        private static readonly object CommitGate = new();

        private sealed class CacheFile
        {
            public int Version { get; set; }
            public int DetailsVersion { get; set; }
            public string SavedUtc { get; set; }
            public List<Entry> Tracks { get; set; } = new List<Entry>();
        }

        private sealed class Entry
        {
            public string Path { get; set; }
            public string Title { get; set; }
            public string Artist { get; set; }
            public string Album { get; set; }
            public string AlbumArtist { get; set; }
            public string Genre { get; set; }
            public int TrackNumber { get; set; }
            public int DiscNumber { get; set; }
            public int Year { get; set; }
            public long FileSize { get; set; }
            public string ModifiedUtc { get; set; }
            public string CoverPath { get; set; }
            public AudioSpec Spec { get; set; }
            public bool NeedsRefresh { get; set; }
        }

        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public static string PathFor(string dataDir)
        {
            return System.IO.Path.Combine(dataDir, "library-cache.json");
        }

        /// <summary>保存曲库到缓存。失败只记录、不抛（缓存不该影响主流程）。</summary>
        public static void Save(string dataDir, IEnumerable<TrackInfo> tracks, Action<string> log = null,
            CancellationToken cancel = default)
        {
            try
            {
                if (string.IsNullOrEmpty(dataDir) || tracks == null) return;
                var f = new CacheFile
                {
                    Version = Version,
                    DetailsVersion = CurrentDetails,
                    SavedUtc = DateTime.UtcNow.ToString("o"),
                };
                foreach (var t in tracks)
                {
                    if (cancel.IsCancellationRequested) return;
                    if (t == null || string.IsNullOrEmpty(t.Path)) continue;
                    f.Tracks.Add(new Entry
                    {
                        Path = t.Path,
                        Title = t.Title,
                        Artist = t.Artist,
                        Album = t.Album,
                        AlbumArtist = t.AlbumArtist,
                        Genre = t.Genre,
                        TrackNumber = t.TrackNumber,
                        DiscNumber = t.DiscNumber,
                        Year = t.Year,
                        FileSize = t.FileSize,
                        ModifiedUtc = t.ModifiedUtc == default ? null : t.ModifiedUtc.ToString("o"),
                        CoverPath = t.CoverPath,
                        Spec = t.CachedSpec,
                        NeedsRefresh = t.NeedsRefresh || !t.SpecChecked,
                    });
                }
                string path = PathFor(dataDir);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = File.Create(temp)) JsonSerializer.Serialize(output, f, Opts);
                    lock (CommitGate)
                    {
                        if (cancel.IsCancellationRequested) return;
                        File.Move(temp, path, true);
                    }
                }
                finally { File.Delete(temp); }
                if (log != null) log("曲库缓存已保存: " + f.Tracks.Count + " 首");
            }
            catch (Exception ex)
            {
                if (log != null) log("保存曲库缓存失败（忽略）: " + ex.Message);
            }
        }

        /// <summary>
        /// 读回缓存。**只在缓存可用且文件仍存在时返回**；
        /// 否则返回空列表（让调用方决定要不要重扫）。
        ///
        /// 注意会过滤掉**已经被删除的文件** —— 否则界面会列出点不开的曲目。
        /// </summary>
        public static List<TrackInfo> Load(string dataDir, Action<string> log = null)
        {
            var result = new List<TrackInfo>();
            try
            {
                string path = PathFor(dataDir);
                if (!File.Exists(path)) return result;

                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var f = JsonSerializer.Deserialize<CacheFile>(input, Opts);
                if (f == null || f.Version != Version || f.Tracks == null)
                {
                    if (log != null) log("曲库缓存版本不符，忽略（将重新扫描）");
                    return result;
                }

                int missing = 0;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var knownCovers = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in f.Tracks)
                {
                    if (e == null || string.IsNullOrEmpty(e.Path)) continue;
                    if (!seen.Add(e.Path)) continue;
                    DateTime.TryParse(e.ModifiedUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var mod);
                    bool changed;
                    try
                    {
                        var file = new FileInfo(e.Path);
                        if (!file.Exists) { missing++; continue; }
                        changed = file.Length != e.FileSize || file.LastWriteTimeUtc != mod;
                    }
                    catch (Exception) { missing++; continue; }
                    bool missingArt = false;
                    if (!string.IsNullOrEmpty(e.CoverPath))
                    {
                        if (!knownCovers.TryGetValue(e.CoverPath, out bool exists))
                            knownCovers[e.CoverPath] = exists = File.Exists(e.CoverPath);
                        missingArt = !exists;
                    }
                    var t = new TrackInfo
                    {
                        Path = e.Path,
                        Title = e.Title,
                        Artist = e.Artist,
                        Album = e.Album,
                        AlbumArtist = e.AlbumArtist,
                        Genre = e.Genre,
                        TrackNumber = e.TrackNumber,
                        DiscNumber = e.DiscNumber,
                        Year = e.Year,
                        FileSize = e.FileSize,
                        ModifiedUtc = mod,
                        CoverPath = missingArt || changed ? null : e.CoverPath,
                        NeedsRefresh = changed || missingArt || e.NeedsRefresh ||
                            // Version 3 adds MP3 tags and bit rate. Keep other v2 entries warm.
                            (f.DetailsVersion != CurrentDetails && (f.DetailsVersion != 2 ||
                                e.Path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))),
                    };
                    if (!t.NeedsRefresh) t.Spec = e.Spec;
                    result.Add(t);
                }

                if (log != null)
                    log("曲库缓存已载入: " + result.Count + " 首"
                        + (missing > 0 ? "（跳过 " + missing + " 个已不存在的文件）" : ""));
            }
            catch (Exception ex)
            {
                if (log != null) log("读取曲库缓存失败（忽略，将重新扫描）: " + ex.Message);
            }
            return result;
        }

        /// <summary>缓存是否存在且非空（界面据此决定要不要自动扫描）。</summary>
        public static bool Exists(string dataDir)
        {
            try
            {
                string p = PathFor(dataDir);
                return File.Exists(p) && new FileInfo(p).Length > 32;
            }
            catch { return false; }
        }
    }
}
