// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Phonograph.Library
{
    public sealed partial class PlayQueue
    {
        // IDs refer to entries, not files. Two copies of a song can occupy different
        // positions, while Previous and the loop order must refer to the same copy.
        public record SavedEntry(string Path, bool Manual, bool Once);
        public record Snapshot(string Name, RepeatMode Repeat, bool Shuffle, bool Cleared,
            SavedEntry[] Entries, int[] Normal, int[] Upcoming, int[] Past, int Current, int Anchor);

        public Snapshot Capture()
        {
            lock (_gate)
            {
                var ids = new Dictionary<Entry, int>();
                var entries = new List<SavedEntry>();
                int Id(Entry e)
                {
                    if (e == null) return -1;
                    if (ids.TryGetValue(e, out int index)) return index;
                    ids.Add(e, entries.Count);
                    entries.Add(new SavedEntry(e.Track.Path, e.Manual, e.Once));
                    return entries.Count - 1;
                }
                var normal = _normal.Select(Id).ToArray();
                var upcoming = _upcoming.Select(Id).ToArray();
                var past = _past.Select(Id).ToArray();
                int current = Id(_current), anchor = Id(_anchor);
                return new Snapshot(_name, _repeat, _shuffle, _cleared, entries.ToArray(),
                    normal, upcoming, past, current, anchor);
            }
        }

        public bool Restore(Snapshot saved, IEnumerable<TrackInfo> library)
        {
            if (saved?.Entries == null || saved.Normal == null || saved.Upcoming == null ||
                saved.Past == null || !Enum.IsDefined(saved.Repeat) ||
                string.IsNullOrEmpty(saved.Name)) return false;
            var tracks = new Dictionary<string, TrackInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in library) tracks[t.Path] = t;
            var entries = new Entry[saved.Entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                var e = saved.Entries[i];
                if (string.IsNullOrEmpty(e?.Path)) return false;
                if (tracks.TryGetValue(e.Path, out var t)) entries[i] = new Entry(t, e.Manual, e.Once);
            }
            bool Valid(int id) => (uint)id < entries.Length;
            if (!saved.Normal.All(Valid) || !saved.Upcoming.All(Valid) || !saved.Past.All(Valid)
                || (saved.Current != -1 && !Valid(saved.Current)) || (saved.Anchor != -1 && !Valid(saved.Anchor)))
                return false;
            var ordinary = saved.Normal.ToHashSet();
            if (ordinary.Count != saved.Normal.Length || ordinary.Any(i => saved.Entries[i].Once)
                || (saved.Anchor != -1 && !ordinary.Contains(saved.Anchor))
                || saved.Upcoming.Distinct().Count() != saved.Upcoming.Length
                || saved.Upcoming.Any(i => !saved.Entries[i].Once && !ordinary.Contains(i))) return false;
            Entry Get(int id) => id == -1 ? null : entries[id];
            IEnumerable<Entry> Resolve(int[] ids) => ids.Select(Get).Where(e => e != null);
            if (Get(saved.Current) == null && !Resolve(saved.Upcoming).Any()) return false;
            lock (_gate)
            {
                _normal.Clear();
                _normal.AddRange(Resolve(saved.Normal));
                _upcoming.Clear();
                _upcoming.AddRange(Resolve(saved.Upcoming));
                _past.Clear();
                _past.AddRange(Resolve(saved.Past));
                _current = Get(saved.Current);
                _anchor = Get(saved.Anchor);
                _cleared = saved.Cleared && _current != null;
                _name = saved.Name;
                _repeat = saved.Repeat;
                _shuffle = saved.Shuffle;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }
}
