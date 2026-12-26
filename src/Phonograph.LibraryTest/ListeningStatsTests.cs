// SPDX-License-Identifier: GPL-3.0-only
using Phonograph.App;

internal static class ListeningStatsTests
{
    internal static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("PhonographStats-");
        try
        {
            var stats = new ListeningStats(dir.FullName, Console.WriteLine);
            void Tick(double tick, double position, bool playing = true, bool seeking = false,
                int load = 1, string path = "a", double duration = 180) =>
                stats.Sample(load, path, playing, seeking, position, duration, tick, (long)(tick * 1000));
            double Seconds(string path) => (double)stats.Query(path, [])["seconds"];
            long Plays(string path) => (long)stats.Query(path, [])["plays"];
            Tick(0, 90, false);
            Tick(10, 90);
            Tick(12, 92, false);
            Tick(22, 92);
            Tick(25, 95);
            check(Seconds("a") == 5 && Plays("a") == 0, "resume bookmark and paused time excluded");
            Tick(26, 145, seeking:true);
            Tick(27, 145);
            Tick(30, 148);
            Tick(31, 9);
            Tick(32, 179);
            check(Seconds("a") == 8, "ignore scrub, backward jump and unannounced forward jump");
            Tick(33, 10, seeking:true);
            Tick(34, 10);
            Tick(56, 32);
            Tick(116, 92);
            check(Plays("a") == 1 && Seconds("a") == 90, "one play across pause, seek and threshold");
            Tick(117, 0, load:2);
            Tick(147, 30, load:2);
            check(Plays("A") == 2 && Seconds("a") == 120, "same-track repeat starts a new play");
            Tick(148, 0, load:3, path:"b", duration:12);
            Tick(154, 6, load:3, path:"b", duration:12);
            check(Plays("b") == 1 && Seconds("b") == 6, "half of a short track counts");
            Tick(254, 6, load:3, path:"b");
            Tick(255, 7, load:3, path:"b");
            check(Seconds("b") == 7, "stalled clock does not earn credit");
            for (int i=1; i<=5; i++)
            {
                Tick(i*20+260, 0, load:i+3, path:"s"+i);
                Tick(i*20+260+i, i, load:i+3, path:"s"+i);
            }
            var chart = stats.Query(null, ["s1","a","a","s5","s4","s3","s2","unknown"]);
            var top = chart["top"].AsArray();
            check(top.Count==5 && (string)top[0]["path"]=="a" && (string)top[4]["path"]=="s2"
                && (double)chart["seconds"]==142, "top five current songs by seconds, lifetime total includes removed files");
            stats.Save();
            var next = new ListeningStats(dir.FullName, Console.WriteLine);
            check((long)next.Query("a",[])["plays"]==2 && (double)next.Query(null,[])["seconds"]==142,
                "native listening stats survive restart");
            next.Sample(1,"a",true,false,0,200,0,0);
            next.Sample(1,"a",true,false,2,200,2,2000);
            Tick(385, 0, load:10, path:"a");
            Tick(388, 3, load:10, path:"a");
            stats.Save();
            next.Save();
            var merged = new ListeningStats(dir.FullName, Console.WriteLine);
            check((double)merged.Query("a",[])["seconds"]==125, "two windows merge their increments");
            var file=Path.Combine(dir.FullName,"listening-stats.json");
            File.WriteAllText(file,"{");
            var invalid=new ListeningStats(dir.FullName, _=>{});
            invalid.Sample(1,"a",true,false,0,100,0,0);
            invalid.Sample(1,"a",true,false,2,100,2,2000);
            invalid.Save();
            check((bool)invalid.Query("a",[])["error"] && File.ReadAllText(file)=="{", "protect unreadable stats");
        }
        finally { dir.Delete(true); }
    }
}
