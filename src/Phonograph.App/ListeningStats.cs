// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Phonograph.App;

// Called by the UI dispatcher, never by an audio callback. One load (including
// a repeated track) is one play opportunity. Pausing and seeking keep its identity.
internal sealed class ListeningStats
{
    private sealed record Entry(double Seconds, long Plays, long Last)
    {
        public Entry Add(Entry other) => new(Seconds + other.Seconds, Plays + other.Plays, Math.Max(Last, other.Last));
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly string _file;
    private readonly Action<string> _log;
    private Dictionary<string, Entry> _songs;
    private Dictionary<string, Entry> _changes = new(Paths);
    private Task _writing = Task.CompletedTask;
    private Dictionary<string, Entry> _unsaved;
    private string _path;
    private int _load;
    private bool _active, _counted;
    private double _lastTick, _lastPosition, _heard, _wall, _audio, _nextSave;

    internal ListeningStats(string profile, Action<string> log)
    {
        _file = Path.Combine(profile, "listening-stats.json");
        _log = log;
    }

    internal void Sample(int load, string path, bool playing, bool seeking, double position,
        double duration, double tick, long now)
    {
        if (_load != load || !Paths.Equals(_path, path))
        {
            _active = _counted = false;
            _heard = 0;
            _load = load;
            _path = path;
        }
        bool valid = !seeking && !string.IsNullOrEmpty(path) && double.IsFinite(position) && position >= 0;
        double elapsed = tick - _lastTick, delta = position - _lastPosition;
        _lastTick = tick;
        _lastPosition = position;
        if (_active && valid && elapsed >= 0 && delta >= 0 && delta <= elapsed + .5)
        {
            // Output buffers advance in blocks. Carry only a small discrepancy to
            // the next sample, never an entire stall, sleep or progress-bar jump.
            _wall += elapsed;
            _audio += delta;
            double credit = Math.Min(_wall, _audio);
            _wall = Math.Min(_wall - credit, .5);
            _audio = Math.Min(_audio - credit, .5);
            if (credit > 0)
            {
                _heard += credit;
                bool count = !_counted && _heard + .001 >= (duration > 0 ? Math.Min(30, duration / 2) : 30);
                _counted |= count;
                var change = new Entry(credit, count ? 1 : 0, now);
                Add(_changes, path, change);
                if (_songs != null) Add(_songs, path, change);
            }
        }
        else _wall = _audio = 0;
        _active = playing && valid;
        if (_changes.Count == 0) return;
        if (_nextSave == 0) _nextSave = tick + 20;
        if ((tick >= _nextSave || !_active) && _writing.IsCompleted)
        {
            _nextSave = tick + 20;
            Flush();
        }
    }

    private static void Add(Dictionary<string, Entry> songs, string path, Entry entry) =>
        songs[path] = songs.TryGetValue(path, out var old) ? old.Add(entry) : entry;

    private Dictionary<string, Entry> Read()
    {
        if (!File.Exists(_file)) return new(Paths);
        var entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllBytes(_file), Json);
        if (entries == null || entries.Values.Any(s => s == null || s.Seconds < 0 || s.Plays < 0))
            throw new InvalidDataException();
        return new(entries, Paths);
    }

    // Snapshot only when a details window or the chart is requested.
    internal JsonObject Query(string path, IEnumerable<string> library)
    {
        if (_songs == null)
        {
            _writing.GetAwaiter().GetResult();
            try { _songs = Read(); }
            catch (Exception e)
            {
                _log("无法读取听歌统计 " + e.GetType().Name);
                return new JsonObject { ["path"] = path, ["error"] = true };
            }
            if (_unsaved != null) foreach (var pair in _unsaved) Add(_songs, pair.Key, pair.Value);
            foreach (var pair in _changes) Add(_songs, pair.Key, pair.Value);
        }
        if (path != null)
        {
            var entry = _songs.GetValueOrDefault(path);
            return new JsonObject { ["path"] = path, ["seconds"] = entry?.Seconds ?? 0,
                ["plays"] = entry?.Plays ?? 0, ["last"] = entry?.Last ?? 0 };
        }
        var top = library.Distinct(Paths).Where(p => p != null && _songs.ContainsKey(p))
            .OrderByDescending(p => _songs[p].Seconds).ThenByDescending(p => _songs[p].Last)
            .Take(5).Select(p => new { path = p, seconds = _songs[p].Seconds });
        return new JsonObject { ["seconds"] = _songs.Values.Sum(s => s.Seconds),
            ["top"] = JsonSerializer.SerializeToNode(top) };
    }

    // Periodic writes merge just this instance's increments, so a second player
    // opened from Explorer cannot overwrite the first player's listening time.
    private void Flush()
    {
        var batch = _changes;
        _changes = new(Paths);
        _writing = Task.Run(() =>
        {
            if (_unsaved != null) foreach (var pair in _unsaved) Add(batch, pair.Key, pair.Value);
            var tmp = _file + ".tmp";
            try
            {
                using var mutex = new Mutex(false, @"Local\Phonograph.ListeningStats");
                try { if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new TimeoutException(); }
                catch (AbandonedMutexException) { }
                try
                {
                    var songs = Read();
                    foreach (var pair in batch) Add(songs, pair.Key, pair.Value);
                    File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(songs, Json));
                    File.Move(tmp, _file, true);
                    _unsaved = null;
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception e)
            {
                _unsaved = batch;
                _log("听歌统计未保存 " + e.GetType().Name);
            }
        });
    }

    internal void Save()
    {
        _writing.GetAwaiter().GetResult();
        if (_changes.Count == 0 && _unsaved == null) return;
        Flush();
        _writing.GetAwaiter().GetResult();
    }
}
