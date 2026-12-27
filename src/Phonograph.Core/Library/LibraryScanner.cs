// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Phonograph.Audio;

namespace Phonograph.Library
{
    /// <summary>
    /// 曲库扫描器。
    ///
    /// 解析策略（**标签优先，目录/文件名兜底**）：
    ///
    ///   部分 M4A 只有 aART 和 covr，可从目录和文件名补全缺失字段。
    ///
    ///   优先级：内嵌标签 > 文件名/目录推断
    ///   每个字段独立兜底，避免"标题有标签但艺术家没有"时整条失败。
    /// </summary>
    public sealed class LibraryScanner
    {
        public sealed class ScanProgress
        {
            public int FilesFound;
            public int FilesParsed;
            public string CurrentFile;
            public bool Done;
        }

        private readonly List<string> _roots = new List<string>();

        public IList<string> Roots => _roots;

        /// <summary>扫描到的曲目（扫描完成后有效）。</summary>
        public List<TrackInfo> Tracks { get; private set; } = new List<TrackInfo>();

        /// <summary>
        /// 直接采用一批已有曲目（来自磁盘缓存），不重新扫描。
        ///
        /// 用途：启动时先把上次的扫描结果装回来，界面立刻有内容，
        /// 不必"每次进软件都重新扫描一遍曲库"（用户实际反馈过这个问题）。
        /// </summary>
        public void AdoptTracks(List<TrackInfo> tracks, bool fromCache = true)
        {
            if (tracks == null) return;
            Tracks = tracks;
            AdoptedFromCache = fromCache && tracks.Count > 0;
            AdoptedCount = fromCache ? tracks.Count : 0;
        }

        /// <summary>本次是否直接采用了磁盘缓存（诊断/测试用）。</summary>
        public bool AdoptedFromCache { get; private set; }

        /// <summary>采用缓存时的曲目数（诊断/测试用）。</summary>
        public int AdoptedCount { get; private set; }

        /// <summary>封面缓存目录（把内嵌封面导出为文件，供界面加载）。</summary>
        public string CoverCacheDir { get; set; }

        public event EventHandler<ScanProgress> Progress;

        public void AddRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return; }
            if (!_roots.Exists(r => StringComparer.OrdinalIgnoreCase.Equals(r, full))) _roots.Add(full);
        }

        /// <summary>同步执行一次完整扫描。</summary>
        public void Scan(CancellationToken cancel = default)
        {
            var files = new List<string>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var progress = new ScanProgress();

            foreach (string root in _roots.ToArray())
            {
                if (!Directory.Exists(root)) continue;
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    if (cancel.IsCancellationRequested) return;
                    string dir = stack.Pop();
                    if (!visited.Add(dir)) continue;
                    try
                    {
                        foreach (string f in Directory.EnumerateFiles(dir))
                        {
                            if (cancel.IsCancellationRequested) return;
                            if (AudioDecoderFactory.IsSupported(f)) files.Add(f);
                        }
                    }
                    catch { }
                    try
                    {
                        // Explicitly selected roots are allowed. Do not follow junctions in a tree.
                        foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                            if ((d.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(d.FullName);
                    }
                    catch { }
                }
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            progress.FilesFound = files.Count;
            RaiseProgress(progress);

            var result = new List<TrackInfo>(files.Count);
            var sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (string f in files)
            {
                if (cancel.IsCancellationRequested) return;
                index++;
                progress.FilesParsed = index;
                progress.CurrentFile = f;
                if (index % 25 == 0 || index == files.Count) RaiseProgress(progress);
                if (cancel.IsCancellationRequested) return;

                try
                {
                    var t = BuildTrack(f, sidecars);
                    if (t != null) result.Add(t);
                }
                catch { }
            }

            if (cancel.IsCancellationRequested) return;
            SortTracks(result);
            if (cancel.IsCancellationRequested) return;
            Tracks = result;
            progress.Done = true;
            RaiseProgress(progress);
        }

        // Upgrade only known paths. Never discover new songs or alter playlists on cache migration.
        public void RefreshCached(IReadOnlyList<TrackInfo> previous, CancellationToken cancel)
        {
            var result = new List<TrackInfo>(previous.Count);
            var sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in previous)
            {
                if (cancel.IsCancellationRequested) return;
                var next = item;
                if (item.NeedsRefresh && File.Exists(item.Path))
                {
                    try { next = BuildTrack(item.Path, sidecars); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                result.Add(next);
            }
            if (!cancel.IsCancellationRequested) Tracks = result;
        }

        private static void SortTracks(List<TrackInfo> result)
        {
            result.Sort((a, b) =>
            {
                int c = string.Compare(a.AlbumKey, b.AlbumKey, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                if (a.DiscNumber != b.DiscNumber) return a.DiscNumber.CompareTo(b.DiscNumber);
                if ((a.TrackNumber > 0) != (b.TrackNumber > 0)) return a.TrackNumber > 0 ? -1 : 1;
                if (a.TrackNumber != b.TrackNumber)
                    return a.TrackNumber.CompareTo(b.TrackNumber);
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });

        }

        private void RaiseProgress(ScanProgress p)
        {
            Progress?.Invoke(this, new ScanProgress { FilesFound = p.FilesFound, FilesParsed = p.FilesParsed,
                CurrentFile = p.CurrentFile, Done = p.Done });
        }

        /// <summary>建立单条曲目信息。</summary>
        private TrackInfo BuildTrack(string path, Dictionary<string, string> sidecars)
        {
            var tag = TagReader.Read(path);
            var info = new TrackInfo
            {
                Path = path,
                Title = tag.Title,
                Artist = tag.Artist,
                Album = tag.Album,
                AlbumArtist = tag.AlbumArtist,
                Genre = tag.Genre,
                TrackNumber = tag.TrackNumber,
                DiscNumber = tag.DiscNumber,
                Year = tag.Year,
            };

            try
            {
                var fi = new FileInfo(path);
                info.FileSize = fi.Length;
                info.ModifiedUtc = fi.LastWriteTimeUtc;
            }
            catch { }

            // ---- 目录/文件名兜底 ----
            DeriveFromPath(path, info);

            // ---- 封面：内嵌优先，其次同目录图片文件 ----
            if (tag.PictureData != null && tag.PictureData.Length > 0)
            {
                info.CoverPath = SaveEmbeddedCover(tag.PictureData, tag.PictureMime);
            }
            if (string.IsNullOrEmpty(info.CoverPath))
            {
                string dir = Path.GetDirectoryName(path);
                if (dir != null)
                {
                    if (!sidecars.TryGetValue(dir, out var cover)) sidecars[dir] = cover = FindSidecarCover(path);
                    info.CoverPath = cover;
                }
            }

            _ = info.Spec; // probe on the scanner worker, never in a WebView request
            return info;
        }

        private static readonly Regex LeadingNumber =
            new Regex(@"^\s*(?:CD\s*)?(\d{1,3})\s*[-._)\]]\s*(.+)$",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TrailingNumber =
            new Regex(@"^(.+?)\s+(\d{1,3})\s*$", RegexOptions.Compiled);

        /// <summary>
        /// 从路径推断缺失的字段。
        /// 示例目录层级为地区、艺术家、专辑、带序号的文件名。
        /// </summary>
        private static void DeriveFromPath(string path, TrackInfo info)
        {
            string dir = null, file = null;
            try
            {
                dir = System.IO.Path.GetDirectoryName(path);
                file = System.IO.Path.GetFileNameWithoutExtension(path);
            }
            catch { return; }
            if (string.IsNullOrEmpty(file)) return;

            // 文件名：拆出序号与标题
            if (string.IsNullOrEmpty(info.Title) || info.TrackNumber == 0)
            {
                var m = LeadingNumber.Match(file);
                if (m.Success)
                {
                    if (info.TrackNumber == 0) info.TrackNumber = SafeInt(m.Groups[1].Value);
                    if (string.IsNullOrEmpty(info.Title)) info.Title = m.Groups[2].Value.Trim();
                }
                else
                {
                    var t = TrailingNumber.Match(file);
                    if (t.Success && info.TrackNumber == 0)
                    {
                        info.TrackNumber = SafeInt(t.Groups[2].Value);
                        if (string.IsNullOrEmpty(info.Title)) info.Title = t.Groups[1].Value.Trim();
                    }
                    else if (string.IsNullOrEmpty(info.Title))
                    {
                        info.Title = file.Trim();
                    }
                }
            }

            if (string.IsNullOrEmpty(dir)) return;

            // 目录链：向上最多取两级作为 专辑 / 艺术家
            var chain = new List<string>();
            string cur = dir;
            for (int i = 0; i < 4 && !string.IsNullOrEmpty(cur); i++)
            {
                string name = null;
                try { name = System.IO.Path.GetFileName(cur); } catch { }
                if (string.IsNullOrEmpty(name)) break;
                chain.Add(name);
                try { cur = System.IO.Path.GetDirectoryName(cur); } catch { break; }
            }

            // chain[0] = 音频所在目录（通常是专辑目录）
            if (string.IsNullOrEmpty(info.Album) && chain.Count >= 1)
            {
                info.Album = CleanFolderName(chain[0]);
            }

            // 艺术家：**向上找第一个"像艺术家"的目录**，而不是死板取上一级。
            // 实测本机曲库的结构并不统一：
            //   \华\Lao Lang\Winter In Beijing\        → 上一级是艺术家
            //   \欧\Hans Zimmer\Interstellar ...\      → 上一级是艺术家
            //   \anime\25\<专辑>\                      → 上一级是系列名（也算有点意义）
            //   \日\2020 大橋彩香《WINGS》[MORA]...\    → 根本没有艺术家层级
            //   \单曲\中\                              → 一级分类，不是艺术家
            // 所以逐级向上找，跳过分类目录、年份目录、明显是专辑名的目录。
            if (string.IsNullOrEmpty(info.Artist))
            {
                for (int i = 1; i < chain.Count; i++)
                {
                    string candidate = CleanFolderName(chain[i]);
                    if (string.IsNullOrEmpty(candidate)) continue;
                    if (IsLikelyCategoryFolder(candidate)) continue;
                    if (LooksLikeAlbumOrRelease(candidate)) continue;
                    info.Artist = candidate;
                    break;
                }
            }
            if (string.IsNullOrEmpty(info.AlbumArtist)) info.AlbumArtist = info.Artist;
        }

        /// <summary>判断目录名看起来是否像"发行信息/专辑名"而不是艺术家名。</summary>
        private static bool LooksLikeAlbumOrRelease(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            // 含发行日期 [2023.11.08]、[231101] 之类
            if (Regex.IsMatch(name, @"[\[\(]\s*\d{4}[\.\-/]?\d{0,2}[\.\-/]?\d{0,2}\s*[\]\)]")) return true;
            if (Regex.IsMatch(name, @"^\s*\d{4}[\s\-\.]")) return true;
            // 含音频规格标记
            if (Regex.IsMatch(name, @"Hi-?Res|\d+bit|\d+kHz|FLAC|WAV|DSD|MORA|OTOTOY", RegexOptions.IgnoreCase)) return true;
            // 含 OST / 原声 / 专辑 之类
            if (Regex.IsMatch(name, @"OST|Original (Motion Picture|Soundtrack)|Soundtrack|Album|Single|EP\b",
                RegexOptions.IgnoreCase)) return true;
            return false;
        }

        /// <summary>去掉目录名上的自购/来源标记，让界面干净些。</summary>
        private static string CleanFolderName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            string s = name;
            // 去掉 [MORA自购] 这类方括号标记（保留纯音乐相关的，如 [Hi-Res]）
            s = Regex.Replace(s, @"\[[^\]]*(?:自购|天使动漫|TSDM|下载|论坛)[^\]]*\]", "");
            s = Regex.Replace(s, @"\s{2,}", " ");
            return s.Trim(' ', '-', '_');
        }

        private static readonly HashSet<string> CategoryFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "anime", "华", "日", "欧", "美", "韩", "单曲", "音乐", "music", "ost", "classical", "古典",
        };

        private static bool IsLikelyCategoryFolder(string name)
        {
            return CategoryFolders.Contains(name);
        }

        private static int SafeInt(string s)
        {
            int v;
            return int.TryParse(s, out v) ? v : 0;
        }

        private static readonly string[] CoverNames =
        {
            "cover.jpg", "cover.jpeg", "cover.png",
            "folder.jpg", "folder.jpeg", "folder.png",
            "front.jpg", "front.jpeg", "front.png",
            "album.jpg", "album.png",
        };

        private static string FindSidecarCover(string audioPath)
        {
            string dir = null;
            try { dir = System.IO.Path.GetDirectoryName(audioPath); } catch { return null; }
            if (string.IsNullOrEmpty(dir)) return null;

            // 1) 专辑目录里的标准封面名
            foreach (string name in CoverNames)
            {
                string p = System.IO.Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }

            // 2) 专辑目录里任意图片（自购专辑常见 Cover_01.jpg / R-xxxx.jpg 这类命名）
            string any = FindAnyImage(dir);
            if (any != null) return any;

            // 3) 向上最多两级找封面（部分专辑把封面放在上一级）
            string parent = dir;
            for (int i = 0; i < 2; i++)
            {
                try { parent = System.IO.Path.GetDirectoryName(parent); } catch { break; }
                if (string.IsNullOrEmpty(parent)) break;
                foreach (string name in CoverNames)
                {
                    string p = System.IO.Path.Combine(parent, name);
                    if (File.Exists(p)) return p;
                }
            }
            return null;
        }

        /// <summary>
        /// 在目录里找一张可用作封面的图片。
        /// 有意识地跳过明显的非封面图（如扫图里的内页），优先取文件名含 cover/front 的。
        /// </summary>
        private static string FindAnyImage(string dir)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { return null; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            string fallback = null;
            foreach (string f in files)
            {
                string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".jpg" && ext != ".jpeg" && ext != ".png") continue;

                string name = System.IO.Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                if (name.Contains("cover") || name.Contains("front") || name.Contains("folder")
                    || name.Contains("jacket") || name.Contains("album"))
                {
                    return f;
                }
                if (fallback == null) fallback = f;
            }
            return fallback;
        }

        /// <summary>把内嵌封面写成缓存文件（内容寻址，同一张图只写一次）。</summary>
        private string SaveEmbeddedCover(byte[] data, string mime)
        {
            if (string.IsNullOrEmpty(CoverCacheDir)) return null;
            try
            {
                Directory.CreateDirectory(CoverCacheDir);
                string ext = (mime != null && mime.Contains("png")) ? ".png" : ".jpg";
                string key = Convert.ToHexString(SHA256.HashData(data));
                string outPath = System.IO.Path.Combine(CoverCacheDir, key + ext);
                var cached = new FileInfo(outPath);
                if (!cached.Exists || cached.Length != data.Length)
                {
                    var temp = outPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temp, data);
                        File.Move(temp, outPath, true);
                    }
                    finally { File.Delete(temp); }
                }
                return outPath;
            }
            catch { return null; }
        }

    }
}
