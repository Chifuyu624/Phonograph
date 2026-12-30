// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Phonograph.SourceCheck;

internal static class Program
{
    internal const string Version = "1.1.0";
    // Pair alignment and report layout do not change the per-file measurements.
    private const string MeasurementVersion = "1.0.0";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Entry(string Path, string? Title = null, string? Artist = null, string? Album = null);
    private sealed record Index(Entry[] Tracks);
    private static bool paused;
    private static readonly CancellationTokenSource Stop = new();

    private static bool IsDsd(string path) => Path.GetExtension(path).ToLowerInvariant() is ".dsf" or ".dff";
    internal static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".flac" or ".wav" or ".dsf" or ".dff" or ".alac" or ".m4a" or ".mp3";
    internal static bool Local(string p)
    {
        if (string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p) || p.StartsWith(@"\\") || p.Contains("://")) return false;
        try { return new DriveInfo(Path.GetPathRoot(p)!).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch { return false; }
    }
    internal static void AtomicWrite(string target, string content)
    {
        var tmp = target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp,target,true);
        }
        finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }
    public static int Main(string[] args)
    {
        UiLanguage.Use(Environment.GetEnvironmentVariable("PHONOGRAPH_UI_LANGUAGE"));
        Console.OutputEncoding = Encoding.UTF8;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Stop.Cancel(); };
        try { return Run(args); }
        catch (OperationCanceledException) { Console.Error.WriteLine("已中止，完成的检测已缓存。"); return 2; }
        catch (Exception ex) { Console.Error.WriteLine($"未完成 · {ex.GetType().Name} · {ex.Message}"); return 1; }
    }
    private static int Run(string[] args)
    {
        if (args.Length == 3 && args[0] == "--compare")
        {
            var a = Path.GetFullPath(args[1]); var b = Path.GetFullPath(args[2]);
            if (!Local(a) || !Local(b) || !Supported(a) || !Supported(b)) throw new ArgumentException("请选择两首本地音频");
            Console.WriteLine(JsonSerializer.Serialize(VersionComparison.Compare(a,b),
                new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }
        var items = new List<Entry>();
        int windows = 0;
        var indexes = new List<string>();
        bool onlyDsd = false, refresh = false, jsonCopy = false, pairs = false;
        var output = Path.GetFullPath("音源分析.html");
        for (int i=0;i<args.Length;i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("缺少参数值");
            switch(args[i])
            {
                case "--library":
                    var location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phonograph","library-cache.json");
                    indexes.Add(location); ReadIndex(location,items); break;
                case "--index": indexes.Add(Path.GetFullPath(Next())); ReadIndex(indexes[^1],items); break;
                case "--folder":
                    var dir = Path.GetFullPath(Next());
                    if (!Local(dir)) throw new ArgumentException("请选择本地目录");
                    items.AddRange(Directory.EnumerateFiles(dir,"*",new EnumerationOptions {
                        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
                    }).Where(Supported).Select(p=>new Entry(p))); break;
                case "--out": output=Path.GetFullPath(Next()); break;
                case "--windows": windows=int.Parse(Next()); break;
                case "--refresh": refresh = true; break;
                case "--dsd": onlyDsd = true; break;
                case "--json": jsonCopy = true; break;
                case "--pairs": pairs = true; break;
                default:
                    if (args[i].StartsWith("--")) throw new ArgumentException("未知选项");
                    items.Add(new Entry(Path.GetFullPath(args[i]))); break;
            }
        }
        if (!Local(output) || !output.EndsWith(".html",StringComparison.OrdinalIgnoreCase) || (windows != 0 && windows is < 4 or > 96))
            throw new ArgumentException("报告需为本机 HTML，片段数量为 4～96");
        if (jsonCopy && indexes.Contains(Path.ChangeExtension(output,".json"),StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("报告的 JSON 不能覆盖输入索引");
        var inputs = items.Where(x=>!string.IsNullOrWhiteSpace(x.Path) && (!onlyDsd || IsDsd(x.Path)))
            .DistinctBy(e=>e.Path,StringComparer.OrdinalIgnoreCase).OrderByDescending(e=>IsDsd(e.Path)).ToList();
        if (inputs.Count == 0) throw new ArgumentException("没有可用条目。可指定 --library、--folder 目录、音频文件或 --compare 文件1 文件2。");
        string template = ReportTemplate();
        if(!template.Contains("__REPORT_JSON__")) throw new InvalidDataException("报告模板无效");
        string parent = Path.GetDirectoryName(output)!;
        string cache = Path.Combine(parent,".sourcecheck-cache");
        Directory.CreateDirectory(cache);
        var results = new List<Track>();
        int reused = 0;
        var stopwatch = Stopwatch.StartNew();
        string scope = windows==0 ? "PCM 36 段，DSD 72 段" : $"每首最多 {windows} 段";
        Console.WriteLine($"音源分析 {Version} · {inputs.Count} 首 · {scope} · 空格暂停 / 继续，Esc 结束并保留进度");
        foreach (var entry in inputs)
        {
            do
            {
                if (!Console.IsInputRedirected && Console.KeyAvailable)
                {
                    var key=Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Escape) Stop.Cancel();
                    if (key == ConsoleKey.Spacebar) {paused = !paused; Console.WriteLine(paused?UiLanguage.T("已暂停"):"继续分析");}
                }
                if (paused) Thread.Sleep(150);
                Stop.Token.ThrowIfCancellationRequested();
            } while (paused);
            results.Add(Inspect(entry,windows,cache,refresh,ref reused,Stop.Token));
            if (results.Count <= 3 || results.Count % 20 == 0 || results.Count == inputs.Count)
                Console.WriteLine($"{results.Count,4} / {inputs.Count} · {stopwatch.Elapsed.TotalSeconds:F1} 秒 · 复用 {reused}");
        }
        var aligned = new List<object>();
        if (pairs)
        {
            var candidates = Enumerable.Range(0,results.Count)
                .Where(i=>results[i].Spectrum.Length>0 && !string.IsNullOrWhiteSpace(results[i].Artist))
                .GroupBy(i=>(results[i].Artist,results[i].Title));
            foreach(var group in candidates.Where(g=>g.Count()==2))
            {
                Stop.Token.ThrowIfCancellationRequested();
                int[] indices = group.OrderBy(i=>results[i].Rate).ToArray();
                int a=indices[0], b=indices[1];
                if(results[a].Rate==results[b].Rate) continue;
                try { aligned.Add(new { a,b,info=VersionComparison.Compare(inputs[a].Path,inputs[b].Path) }); }
                catch (Exception ex) when(ex is not OutOfMemoryException and not OperationCanceledException)
                { Console.WriteLine("一组文件无法做波形对比，保留原检测。"); }
            }
            Console.WriteLine($"已对照 {aligned.Count} 组同名不同采样率的曲目。");
        }
        var json = Serialize(results,aligned);
        AtomicWrite(output,template.Replace("__REPORT_JSON__",json));
        if (jsonCopy) AtomicWrite(Path.ChangeExtension(output,".json"),json);
        Console.WriteLine(string.Join("  ",results.GroupBy(x=>x.Status).Select(g=>$"{g.Key} {g.Count()}")));
        Console.WriteLine($"报告已保存至 {output}");
        return 0;
    }

    internal static string ReportTemplate() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Report.html"))
            .Replace("/*__LOCALE__*/",UiLanguage.Script(UiLanguage.Code)+UiLanguage.Read("locale.js"))
            .Replace("/*__ALIGNMENT__*/",UiLanguage.Read("Alignment.js"));

    internal static string Serialize(List<Track> results,List<object>? pairs=null, AlignedSpectra? alignment=null) =>
        JsonSerializer.Serialize(new{version=Version,created=DateTimeOffset.Now.ToString("o"),tracks=results,pairs,alignment},Json);

    internal static Track Inspect(Entry entry,int windows,string cache,bool refresh,ref int reused,CancellationToken token)
    {
            if (windows == 0) windows = IsDsd(entry.Path) ? 72 : 36;
            Track track;
            try { track = Scan(entry.Path, windows, cache, refresh, ref reused, token); }
            catch (Exception e) when(e is not OperationCanceledException and not OutOfMemoryException)
            {
                track = new Track { Format = Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant(),
                    Status = e is NotSupportedException ? "skip" : "error",
                    Summary = e switch {
                        FileNotFoundException or DirectoryNotFoundException => UiLanguage.T("文件不在原位置"),
                        NotSupportedException => UiLanguage.T("暂不支持此格式"),
                        UnauthorizedAccessException => UiLanguage.T("没有读取权限"),
                        InvalidDataException or EndOfStreamException => UiLanguage.T("文件不完整或格式异常"),
                        _ => UiLanguage.T("读取或解码失败")
                    }, Notes = [e.GetType().Name+UiLanguage.T(" · 本曲未作音源判断。")] };
            }
            track.File = Path.GetFileName(entry.Path);
            track.Title = string.IsNullOrWhiteSpace(entry.Title) ? Path.GetFileNameWithoutExtension(entry.Path) : entry.Title;
            track.Artist = entry.Artist ?? ""; track.Album = entry.Album ?? "";
            return track;
    }

    internal static void ReadIndex(string path, List<Entry> items)
    {
        if (!Local(path)) throw new ArgumentException("只允许本地索引");
        using var stream = File.OpenRead(path);
        var index = JsonSerializer.Deserialize<Index>(stream,Json);
        items.AddRange(index?.Tracks ?? []);
    }

    private static Track Scan(string path,int windows,string cache,bool refresh,ref int reused,CancellationToken token)
    {
        if (!Local(path) || !Supported(path)) throw new NotSupportedException();
        var f = new FileInfo(path);
        if (!f.Exists) throw new FileNotFoundException();
        long size=f.Length, ticks=f.LastWriteTimeUtc.Ticks;
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{MeasurementVersion}-{windows}|{path}|{size}|{ticks}")));
        string slot=Path.Combine(cache,key+".json");
        if (!refresh && File.Exists(slot))
        {
            try
            {
                var existing=JsonSerializer.Deserialize<Track>(File.ReadAllText(slot),Json);
                if (existing != null && existing.Summary.Length != 0)
                {
                    if (existing.Language != UiLanguage.Code) existing.Describe();
                    reused++;
                    return existing;
                }
            }
            catch(JsonException) { }
        }
        var result=Track.Analyze(path,windows,token);
        f.Refresh();
        if(!f.Exists || size!=f.Length || ticks!=f.LastWriteTimeUtc.Ticks) throw new IOException("分析期间文件发生更改");
        // No names, original paths, or audio in on-disk measurement cache.
        AtomicWrite(slot,JsonSerializer.Serialize(result,Json));
        return result;
    }
}
