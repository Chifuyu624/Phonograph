// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using NAudio.Wave;
using Phonograph.App;

internal static class AnalysisTests
{
    // --analysis <published app directory> exercises the real child process with
    // synthetic WAV files only. No sound device or user cache is opened.
    internal static void Run(string appDir, Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("PhonographAnalysis-");
        try
        {
            var messages = new BlockingCollection<JsonObject>();
            using var service = new ListeningAnalysis(dir.FullName, Path.GetFullPath(appDir),
                messages.Add, Console.WriteLine);
            string Wave(string filename, int seconds)
            {
                var path = Path.Combine(dir.FullName, filename);
                using var writer = new WaveFileWriter(path, new WaveFormat(44100, 16, 1));
                for (int i = 0; i < 44100 * seconds; i++)
                    writer.WriteSample((float)(0.25 * Math.Sin(i * .031)));
                return path;
            }
            var a = Wave("一 首.wav", 4);
            var b = Wave("two.wav", 6);
            var broken = Wave("short.wav", 1);
            var missing = Path.Combine(dir.FullName, "missing.wav");
            var cache = Path.Combine(dir.FullName, "analysis", "discogs-v1");
            JsonObject RunRequest(string action, string[] paths, bool auto = false)
            {
                service.Request(paths, action, auto);
                for (;;)
                {
                    if (!messages.TryTake(out var m, 30000)) throw new TimeoutException(action);
                    var phase = m["phase"].GetValue<string>();
                    if (phase == "error") throw new Exception(m.ToString());
                    if (phase is "done" or "idle" or "paused") return m;
                }
            }
            var idle = RunRequest("sync", [a,b]);
            check(idle["phase"].ToString()=="idle" && !Directory.Exists(cache), "no automatic work on first run");
            var result = RunRequest("start", [missing,broken,a,a,b]);
            check((int)result["done"]==2 && (int)result["failed"]==2 && (int)result["total"]==4,
                "skip missing and too-short tracks, deduplicate, keep decoding");
            var files = Directory.GetFiles(cache, "*.json");
            check(files.Length==2 && files.All(f=>!File.ReadAllText(f).Contains(dir.Name)), "private per-track checkpoints");
            var markers = Directory.GetFiles(cache,"*.failed");
            check(markers.Length==2 && markers.All(f=>!File.ReadAllText(f).Contains(dir.Name)), "failure markers contain no file paths");
            var newTrack = Wave("new.wav", 5);
            using (var restarted = new ListeningAnalysis(dir.FullName, Path.GetFullPath(appDir),
                messages.Add, Console.WriteLine))
            {
                var seen = new HashSet<string>();
                JsonObject Sync(string action, string target = null)
                {
                    seen.Clear();
                    restarted.Request([a,b,missing,broken,newTrack],action,true,target);
                    for (;;)
                    {
                        if (!messages.TryTake(out var m,30000)) throw new TimeoutException(action);
                        if (m["path"] != null) seen.Add((string)m["path"]);
                        if ((string)m["phase"]=="error") throw new Exception(m.ToString());
                        if ((string)m["phase"] is "done" or "idle" or "paused") return m;
                    }
                }
                var afterRestart = Sync("sync");
                check((int)afterRestart["done"]==3 && (int)afterRestart["failed"]==2 && seen.SetEquals([newTrack]),
                    "restart skips failures while analyzing only new songs");
                check(Sync("start")["failures"].AsObject().Count==2 && seen.Count==0,
                    "normal analysis keeps errors and does not retry");
                check((int)Sync("retry",broken)["failed"]==2 && seen.SetEquals([broken]), "manual single retry");
                check((int)Sync("retry")["failed"]==2 && seen.SetEquals([broken,missing]), "manual retry only failed");
                Wave("short.wav", 4);
                check((int)Sync("retry",broken)["done"]==4 && seen.SetEquals([broken]), "retry a repaired song without a rescan");
                Wave("missing.wav", 4);
                var repaired = Sync("sync");
                check((int)repaired["done"]==5 && seen.SetEquals([missing]) &&
                    !Directory.GetFiles(cache,"*.failed").Any(), "replaced and reconnected files become eligible");
                Wave("short.wav", 1);
                check((int)Sync("sync")["failed"]==1 && seen.SetEquals([broken]), "new failure after song modification");
                Wave("short.wav", 5);
                check((int)Sync("sync")["failed"]==0 && seen.SetEquals([broken]), "new version of failed song analyzed silently");
            }
            var times = files.Select(File.GetLastWriteTimeUtc).ToArray();
            var retained = RunRequest("start", [a,b]);
            check(retained["items"].AsObject().Count==2 && files.Select(File.GetLastWriteTimeUtc).SequenceEqual(times),
                "unchanged tracks not rewritten");
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(-20));
            var partial = RunRequest("sync", [a,b]);
            check((int)partial["done"]==1 && partial["items"][b]!=null, "modified file invalidated");
            check((int)RunRequest("sync", [a,b],true)["done"]==2, "opt-in incremental scan");
            var damaged = files[0];
            File.WriteAllText(damaged,"{");
            check((int)RunRequest("sync", [a,b])["done"]==1, "ignore partial cache entry");
            check((int)RunRequest("start", [a,b])["done"]==2, "repair missing entry");
            var invalid = JsonNode.Parse(File.ReadAllText(damaged));
            invalid["result"].AsObject().Remove("sad");
            File.WriteAllText(damaged,invalid.ToJsonString());
            check((int)RunRequest("sync", [a,b])["done"]==1, "reject incomplete scores");
            var one = RunRequest("sync", [a]);
            check((int)one["total"]==1 && one["items"][b]==null, "removed song is absent");
        }
        finally { dir.Delete(true); }
    }
}
