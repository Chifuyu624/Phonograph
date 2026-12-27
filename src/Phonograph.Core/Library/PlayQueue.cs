// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;

namespace Phonograph.Library
{
    /// <summary>播放模式。</summary>
    public enum RepeatMode
    {
        /// <summary>列表循环：顺序播完一轮后回到开头继续。</summary>
        All = 0,
        /// <summary>单曲循环：始终重播当前这首。</summary>
        One = 1,
        /// <summary>顺序播放：播到列表末尾就停，不回头。</summary>
        None = 2,
    }

    /// <summary>
    /// 按显示顺序管理后续播放。每次加入都会得到独立的队列项，同一路径可以出现多次。
    /// 歌单只在 SetItems 时读入，编辑队列不会改写歌单。
    /// </summary>
    public sealed partial class PlayQueue
    {
        private sealed class Entry
        {
            public readonly TrackInfo Track;
            public readonly bool Manual;
            public readonly bool Once;
            public Entry(TrackInfo track, bool manual = false, bool once = false)
            {
                Track = track;
                Manual = manual;
                Once = once;
            }
        }

        private readonly object _gate = new();
        // 列表循环和退出随机模式时使用的普通曲目。临时插播不加入这里。
        private readonly List<Entry> _normal = new();
        // 和 Upcoming 返回的两段拼接顺序完全相同，所有编辑和步进均使用这一个顺序。
        private readonly List<Entry> _upcoming = new();
        private readonly List<Entry> _past = new();
        private Entry _current;
        private Entry _anchor;
        private bool _cleared;
        private string _name = "全部曲目";
        private bool _shuffle;
        private RepeatMode _repeat = RepeatMode.All;

        public string Name { get { lock (_gate) return _name; } }
        public TrackInfo Current { get { lock (_gate) return _current?.Track; } }
        public bool IsInterlude { get { lock (_gate) return _current?.Manual == true; } }

        // Index/Items 保留歌单的普通曲目索引，插播期间锚点不动。
        public int Index { get { lock (_gate) return _normal.IndexOf(_anchor); } }
        public IList<TrackInfo> Items { get { lock (_gate) return _normal.ConvertAll(e => e.Track); } }
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    int count = _normal.Count + (_cleared || _current?.Once == true ? 1 : 0);
                    foreach (var e in _upcoming) if (e.Once) count++;
                    return count;
                }
            }
        }

        public RepeatMode Repeat
        {
            get { lock (_gate) return _repeat; }
            set
            {
                lock (_gate)
                {
                    bool wrapChanged = (_repeat == RepeatMode.All) != (value == RepeatMode.All);
                    _repeat = value;
                    if (wrapChanged && !_shuffle) ResetOrderLocked();
                }
            }
        }

        public bool Shuffle
        {
            get { lock (_gate) return _shuffle; }
            set
            {
                lock (_gate)
                {
                    if (_shuffle == value) return;
                    _shuffle = value;
                    ResetOrderLocked();
                }
            }
        }

        public event EventHandler Changed;

        public void SetItems(IEnumerable<TrackInfo> items, string name, string keepCurrentPath = null)
        {
            lock (_gate)
            {
                _upcoming.Clear();
                _past.Clear();
                _normal.Clear();
                if (items != null)
                    foreach (var track in items) _normal.Add(new Entry(track));
                if (!string.IsNullOrEmpty(name)) _name = name;
                _cleared = false;
                _current = _anchor = string.IsNullOrEmpty(keepCurrentPath) ? null :
                    _normal.Find(e => SamePath(e, keepCurrentPath));
                ResetOrderLocked();
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private static bool SamePath(Entry entry, string path) =>
            string.Equals(entry.Track.Path, path, StringComparison.OrdinalIgnoreCase);

        public void SetCurrentPath(string path)
        {
            lock (_gate)
            {
                if (_current != null && SamePath(_current, path)) return;
                var target = _normal.Find(e => SamePath(e, path));
                if (target == null) return;
                _current = _anchor = target;
                _cleared = false;
                _past.Clear();
                ResetOrderLocked();
            }
        }

        public int IndexOfPath(string path)
        {
            lock (_gate) return _normal.FindIndex(e => SamePath(e, path));
        }

        private void ResetOrderLocked()
        {
            // 播放模式切换后仍将待插播歌曲留在原位置，不能让随机播放打乱优先顺序。
            var ordinary = new List<Entry>();
            int index = _normal.IndexOf(_anchor);
            if (_shuffle)
            {
                ordinary.AddRange(_normal);
                if (index >= 0) ordinary.RemoveAt(index);
                ShuffleLocked(ordinary);
            }
            else
            {
                for (int i = index + 1; i < _normal.Count; i++) ordinary.Add(_normal[i]);
                if (_repeat == RepeatMode.All && index >= 0)
                {
                    for (int i = 0; i < index; i++) ordinary.Add(_normal[i]);
                    if (_current != _anchor) ordinary.Add(_anchor);
                }
            }
            for (int i = 0; i < _upcoming.Count; i++)
                if (_upcoming[i].Once) ordinary.Insert(Math.Min(i, ordinary.Count), _upcoming[i]);
            _upcoming.Clear();
            _upcoming.AddRange(ordinary);
        }

        private static void ShuffleLocked(List<Entry> entries)
        {
            for (int i = entries.Count - 1; i > 0; i--)
            {
                int j = Random.Shared.Next(i + 1);
                (entries[i], entries[j]) = (entries[j], entries[i]);
            }
        }

        public void PlayNext(TrackInfo track)
        {
            lock (_gate)
            {
                RemoveNext(track.Path);
                _upcoming.Insert(0, new Entry(track, manual: true, once: true));
            }
        }

        public void RemoveNext(string path)
        {
            lock (_gate) _upcoming.RemoveAll(e => e.Once && SamePath(e, path));
        }

        public void Append(TrackInfo track)
        {
            lock (_gate)
            {
                var entry = new Entry(track, manual: true);
                _upcoming.Add(entry);
                // 列表循环时，显示的队尾在当前曲之前，未必是文件原顺序的末尾。
                int index = _repeat == RepeatMode.All && !_shuffle && _current == _anchor
                    ? _normal.IndexOf(_anchor) : -1;
                if (index > 0) _normal.Insert(index, entry);
                else _normal.Add(entry);
            }
        }

        public void MoveUpcoming(int from, int to)
        {
            lock (_gate)
            {
                if (from == to || (uint)from >= _upcoming.Count || (uint)to >= _upcoming.Count) return;
                var entry = _upcoming[from];
                _upcoming.RemoveAt(from);
                _upcoming.Insert(to, entry);
                if (_shuffle || entry.Once) return;

                // 只改待播的普通位置，保留已播前缀和当前项。跨过列表末尾时也按屏幕顺序写回。
                int cursor = _normal.IndexOf(_anchor) + 1;
                foreach (var e in _upcoming)
                {
                    if (e.Once) continue;
                    if (cursor == _normal.Count) cursor = 0;
                    _normal[cursor++] = e;
                }
            }
        }

        public void RemoveUpcoming(int offset)
        {
            lock (_gate)
            {
                if ((uint)offset >= _upcoming.Count) return;
                var entry = _upcoming[offset];
                _upcoming.RemoveAt(offset);
                if (entry.Once) return;
                _normal.Remove(entry);
                _past.RemoveAll(e => e == entry);
                if (_anchor == entry) _anchor = null;
            }
        }

        public void ClearUpcoming()
        {
            lock (_gate)
            {
                _upcoming.Clear();
                _normal.Clear();
                _past.Clear();
                _anchor = null;
                _name = "手动添加";
                // 让播放器继续听完当前曲。清空优先于单曲和列表循环。
                _cleared = _current != null;
            }
        }

        public (TrackInfo[] Priority, TrackInfo[] Following) Upcoming()
        {
            lock (_gate)
            {
                int prefix = 0;
                while (prefix < _upcoming.Count && _upcoming[prefix].Once) prefix++;
                var priority = new TrackInfo[prefix];
                var following = new TrackInfo[_upcoming.Count - prefix];
                for (int i = 0; i < prefix; i++) priority[i] = _upcoming[i].Track;
                for (int i = prefix; i < _upcoming.Count; i++) following[i - prefix] = _upcoming[i].Track;
                return (priority, following);
            }
        }

        public TrackInfo Jump(int offset)
        {
            lock (_gate)
            {
                if ((uint)offset >= _upcoming.Count) return null;
                return TakeLocked(offset);
            }
        }

        public TrackInfo Next()
        {
            lock (_gate) return AdvanceLocked(manual: true);
        }

        public TrackInfo AdvanceAfterEnd()
        {
            lock (_gate) return AdvanceLocked(manual: false);
        }

        // Look ahead without consuming the queue. Never guess a new shuffle order.
        public string PeekAfterEnd(string currentPath)
        {
            lock (_gate)
            {
                if (_current == null || !SamePath(_current, currentPath)) return null;
                if (!_cleared && _repeat == RepeatMode.One && (_upcoming.Count == 0 || !_upcoming[0].Once))
                    return _current.Track.Path;
                if (_upcoming.Count > 0) return _upcoming[0].Track.Path;
                if (_repeat != RepeatMode.All || _normal.Count == 0 || (_shuffle && _normal.Count > 1)) return null;
                return _normal[0].Track.Path;
            }
        }

        // Called only at an audio boundary. Never wait on a UI queue edit.
        public bool TryAdvancePrepared(string currentPath, string prepared)
        {
            if (prepared == null || !System.Threading.Monitor.TryEnter(_gate)) return false;
            try
            {
                if (PeekAfterEnd(currentPath) != prepared) return false;
                return AdvanceLocked(manual: false)?.Path == prepared;
            }
            finally { System.Threading.Monitor.Exit(_gate); }
        }

        private TrackInfo AdvanceLocked(bool manual)
        {
            bool priority = _upcoming.Count > 0 && _upcoming[0].Once;
            if (!manual && !_cleared && !priority && _repeat == RepeatMode.One)
                return _current?.Track;
            if (_upcoming.Count == 0)
            {
                if (_normal.Count == 0 || (!manual && _repeat != RepeatMode.All)) return null;
                _upcoming.AddRange(_normal);
                if (_shuffle)
                {
                    ShuffleLocked(_upcoming);
                    if (_upcoming.Count > 1 && _upcoming[0] == _current)
                        (_upcoming[0], _upcoming[1]) = (_upcoming[1], _upcoming[0]);
                }
            }
            return TakeLocked(0);
        }

        // 记录实际经过的顺序，让上一首能返回插播曲和拖动后的曲目。
        private TrackInfo TakeLocked(int offset)
        {
            for (int i = 0; i <= offset; i++)
            {
                if (_current != null && !_cleared)
                {
                    _past.Add(_current);
                    if (!_current.Once && !_shuffle && _repeat == RepeatMode.All && _upcoming[i] != _current)
                        _upcoming.Add(_current);
                }
                _cleared = false;
                _current = _upcoming[i];
                if (!_current.Once) _anchor = _current;
            }
            _upcoming.RemoveRange(0, offset + 1);
            // 限制长时间循环时的历史占用，至少保留最近 256 首或一个完整周期。
            int excess = _past.Count - Math.Max(256, _normal.Count);
            if (excess > 0) _past.RemoveRange(0, excess);
            return _current.Track;
        }

        public TrackInfo Prev()
        {
            lock (_gate)
            {
                if (_current == null) return AdvanceLocked(manual: true);
                if (_cleared) return null;
                Entry previous;
                if (_past.Count > 0)
                {
                    previous = _past[^1];
                    _past.RemoveAt(_past.Count - 1);
                }
                else
                {
                    if (_normal.Count == 0) return null;
                    int i = _normal.IndexOf(_anchor);
                    previous = _normal[i <= 0 ? _normal.Count - 1 : i - 1];
                }
                _upcoming.Remove(previous);
                _upcoming.Remove(_current);
                if (_current != previous) _upcoming.Insert(0, _current);
                _current = previous;
                _anchor = previous.Once ? _past.FindLast(e => !e.Once) : previous;
                return _current.Track;
            }
        }
    }
}
