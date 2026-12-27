// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Phonograph.Audio;

namespace Phonograph.Library
{
    /// <summary>一首曲目的全部信息。</summary>
    public sealed class TrackInfo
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
        public DateTime ModifiedUtc { get; set; }

        private AudioSpec _spec;
        private bool _specLoaded;
        // UI snapshots must never open files on the dispatcher.
        public AudioSpec CachedSpec => _spec;
        internal bool SpecChecked => _specLoaded;
        public bool NeedsRefresh { get; internal set; }

        /// <summary>
        /// 音频规格。**按需读取**：扫描 568 个文件时若每个都打开解码器，
        /// 会白白多花几百毫秒；而规格只需读文件头即可获得。
        /// 首次访问时读取并缓存，之后直接返回。
        /// </summary>
        public AudioSpec Spec
        {
            get
            {
                if (!_specLoaded)
                {
                    _specLoaded = true;
                    try
                    {
                        _spec = Phonograph.Audio.AudioSpecProbe.Probe(Path);
                    }
                    catch
                    {
                        _spec = null;
                    }
                }
                return _spec;
            }
            set
            {
                _spec = value;
                _specLoaded = true;
            }
        }

        /// <summary>封面图路径（外挂或从内嵌封面导出的缓存文件）。</summary>
        public string CoverPath { get; set; }

        /// <summary>标题为空时的显示名（退回文件名）。</summary>
        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrEmpty(Title)) return Title;
                // 注意：本类有个属性叫 Path，会遮蔽 System.IO.Path 类型，故必须写全限定名
                try { return System.IO.Path.GetFileNameWithoutExtension(Path); }
                catch { return Path; }
            }
        }

        public string DisplayArtist
        {
            get
            {
                if (!string.IsNullOrEmpty(Artist)) return Artist;
                if (!string.IsNullOrEmpty(AlbumArtist)) return AlbumArtist;
                return "未知艺术家";
            }
        }

        public string DisplayAlbum
        {
            get { return string.IsNullOrEmpty(Album) ? "未知专辑" : Album; }
        }

        /// <summary>专辑分组键（用于界面按专辑聚合）。</summary>
        public string AlbumKey
        {
            get { return DisplayAlbum + "\u0000" + (string.IsNullOrEmpty(AlbumArtist) ? DisplayArtist : AlbumArtist); }
        }
    }
}
