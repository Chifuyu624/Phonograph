// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Text.Json;
using Phonograph.Audio;
using Phonograph.Library;

namespace Phonograph.App
{
    public sealed partial class UiBridge
    {
        private record Bookmark(string Path, double Position, double Duration);
        private record Session(int Version, PlayQueue.Snapshot Queue, string PlaylistId, Bookmark Bookmark, string[] Moods = null);
        private string SessionPath => Path.Combine(_svc.DataDir, "playback.json");
        private bool _initialized;
        internal bool UseSession { get; init; } = true;
        // A bookmark is UI state only. No decoder or audio endpoint is opened on startup.
        private volatile Bookmark _resume;

        private void RestorePlayback()
        {
            try
            {
                var file = new FileInfo(SessionPath);
                if (!file.Exists || file.Length > 32 * 1024 * 1024) return;
                var saved = JsonSerializer.Deserialize<Session>(File.ReadAllBytes(file.FullName));
                if (saved?.Version != 1 || !_svc.Queue.Restore(saved.Queue, _svc.Library.Tracks)) return;
                _customQueue = true;
                _playlistId = saved.PlaylistId;
                _queueMoods = saved.Moods ?? Array.Empty<string>();
                var mark = saved.Bookmark;
                if (mark != null && mark.Path == _svc.Queue.Current?.Path && !string.IsNullOrEmpty(mark.Path)
                    && mark.Duration > 0 && mark.Duration < TimeSpan.MaxValue.TotalSeconds
                    && mark.Position >= 0 && mark.Position < mark.Duration)
                    _resume = mark;
            }
            catch (Exception ex) { StartupLog.Write("无法恢复播放位置 " + ex.Message); }
        }

        private void SetRememberPlayback(bool enabled)
        {
            var cfg = _svc.LoadConfig();
            cfg.RememberPlayback = enabled;
            _svc.SaveConfig(cfg);
            if (!enabled) File.Delete(SessionPath);
        }

        private void SavePlayback()
        {
            try
            {
                if (!_svc.LoadConfig().RememberPlayback) return;
                var engine = _svc.Engine;
                var mark = _resume;
                if (engine.State != PlayerState.Stopped && engine.CurrentPath != null)
                    mark = new Bookmark(engine.CurrentPath, engine.Position.TotalSeconds, engine.Duration.TotalSeconds);
                var snapshot = _svc.Queue.Capture();
                if (snapshot.Current < 0 && snapshot.Upcoming.Length == 0)
                {
                    if (_customQueue) File.Delete(SessionPath);
                    return;
                }
                if (snapshot.Current >= 0)
                {
                    // The queue may have moved while a decoder was still opening.
                    if (mark == null) { File.Delete(SessionPath); return; }
                    if (snapshot.Entries[snapshot.Current].Path != mark.Path) return;
                    if (mark.Position >= mark.Duration) mark = mark with { Position = 0 };
                }
                var session = new Session(1, snapshot, _playlistId, mark, _queueMoods);
                string temp = SessionPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(session));
                File.Move(temp, SessionPath, true);
            }
            catch (Exception ex) { StartupLog.Write("无法保存播放位置 " + ex.Message); }
        }

        private void LoadTrack(string path)
        {
            _resume = null;
            _svc.Engine.Load(path);
        }

        private void PlayOrResume()
        {
            var pending = _resume;
            if (pending == null || _svc.Engine.CurrentPath != null) { _svc.Engine.Play(); return; }
            _svc.Engine.ResumeAt(pending.Path, TimeSpan.FromSeconds(pending.Position));
        }
    }
}
