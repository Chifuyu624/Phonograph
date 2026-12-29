// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Phonograph.App;

// Only the player's current library can supply paths. Never touch the active decoder,
// playback queue, source tags or audio devices. All file checks and inference run off the UI thread.
internal sealed class ListeningAnalysis : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _directory, _exe;
    private readonly Action<string> _log;
    private readonly Action<JsonObject> _post;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private CancellationTokenSource _cancellation;
    private Task _pending = Task.CompletedTask;
    private int _generation;
    private bool _running;
    private int _needsVisualCppAt = -1;
    internal bool NeedsVisualCpp => Volatile.Read(ref _needsVisualCppAt) == _generation;
    internal ListeningAnalysis(string profile, string appDir, Action<JsonObject> post, Action<string> log)
    {
        // Bump the cache namespace when changing models or the feature pipeline.
        _directory = Path.Combine(profile, "analysis", "discogs-v1");
        _exe = Path.Combine(appDir, "analysis", "Phonograph.Analysis.exe");
        _post = post;
        _log = log;
    }

    // Owner calls on the dispatcher only. A rescan supersedes the old list and continues
    // the same run. Cancelling a song discards only its in-flight result.
    internal void Request(IEnumerable<string> paths, string action, bool auto, string retryPath = null)
    {
        if (action is not ("sync" or "start" or "pause" or "retry")) return;
        var run = action == "start" || action == "sync" && (auto || (_running && !_pending.IsCompleted));
        _running = run;
        Stop();
        var id = ++_generation;
        var cts = _cancellation = new CancellationTokenSource();
        var token = cts.Token;
        var library = paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _post(new JsonObject { ["phase"] = "checking", ["id"] = id, ["total"] = library.Length });
        _pending = Task.Run(async () =>
        {
            try
            {
                await _serial.WaitAsync(token);
                try { await ProcessLibrary(library, run, action, retryPath, id, token); }
                finally { _serial.Release(); }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (MissingVisualCppException)
            {
                if (id != Volatile.Read(ref _generation)) return;
                _log("听感分析需要 Microsoft Visual C++ x64 运行库");
                Volatile.Write(ref _needsVisualCppAt, id);
                _post(new JsonObject { ["phase"] = "error", ["id"] = id, ["dependency"] = "vc-x64",
                    ["message"] = "听感分析需要 Visual C++ x64 运行库。请运行下载的安装程序，再点重试。播放不受影响。" });
            }
            catch (Exception ex)
            {
                _log("本地分析中断 " + ex.GetType().Name + " " + ex.Message);
                _post(new JsonObject { ["phase"] = "error", ["id"] = id,
                    ["message"] = ex is UnauthorizedAccessException ? "无法写入分析缓存，请检查配置目录权限。" :
                    ex is IOException ? "读写分析缓存或连接分析进程失败，请检查磁盘和文件权限。" :
                    "分析组件启动或运行失败，请检查 analysis 文件夹和模型。" });
            }
        });
    }

    private void Stop()
    {
        var old = _cancellation;
        _cancellation = null;
        if (old == null) return;
        old.Cancel();
        _ = _pending.ContinueWith(_ => old.Dispose(), TaskScheduler.Default);
    }
    public void Dispose() => Stop();

    private sealed record Scores(
        [property: System.Text.Json.Serialization.JsonRequired] double Happy,
        [property: System.Text.Json.Serialization.JsonRequired] double Sad,
        [property: System.Text.Json.Serialization.JsonRequired] double Relaxed,
        [property: System.Text.Json.Serialization.JsonRequired] double Aggressive,
        [property: System.Text.Json.Serialization.JsonRequired] double Positive,
        string[] Styles)
    {
        public bool Valid() => Happy is >= 0 and <= 1 && Sad is >= 0 and <= 1 && Relaxed is >= 0 and <= 1
            && Aggressive is >= 0 and <= 1 && Positive is >= 0 and <= 1
            && Styles is { Length: 3 } && Styles.All(s => !string.IsNullOrWhiteSpace(s) && s.Length < 128);
    }
    private sealed record Stamp(long Size, long Modified);
    private sealed record Cached(Stamp Source, Scores Result);
    private sealed record Failure(Stamp Source, string Reason);

    private static Stamp Inspect(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new Stamp(file.Length, file.LastWriteTimeUtc.Ticks) : null;
    }
    private string CacheFile(string path) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))) + ".json");

    private Scores Read(string path)
    {
        var entry = new FileInfo(CacheFile(path));
        if (!entry.Exists || entry.Length > 16384) return null;
        try
        {
            var cached = JsonSerializer.Deserialize<Cached>(File.ReadAllBytes(entry.FullName), Json);
            if (cached?.Source != null && cached.Result?.Valid() == true && cached.Source == Inspect(path))
                return cached.Result;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    // Missing files have a null stamp. Keep their marker separate so unplugging
    // a drive never destroys a successful result for the original file.
    private string ReadFailure(string path, bool explicitRetry)
    {
        var file = new FileInfo(CacheFile(path) + ".failed");
        if (!file.Exists || file.Length > 16384) return null;
        try
        {
            var failure = JsonSerializer.Deserialize<Failure>(File.ReadAllBytes(file.FullName), Json);
            if (!string.IsNullOrWhiteSpace(failure?.Reason) && (explicitRetry || failure.Source == Inspect(path)))
                return failure.Reason;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static void Commit<T>(string file, T entry)
    {
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(entry, Json));
            File.Move(tmp, file, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private async Task ProcessLibrary(string[] library, bool run, string action, string retryPath,
        int id, CancellationToken token)
    {
        var loaded = new Dictionary<string, Scores>();
        var failures = new Dictionary<string, string>();
        var pending = new List<string>();
        bool retry = action == "retry";
        var canRun = Environment.Is64BitOperatingSystem && File.Exists(_exe);
        var hasCache = Directory.Exists(_directory);
        foreach (var path in library)
        {
            token.ThrowIfCancellationRequested();
            var result = hasCache ? Read(path) : null;
            if (result != null) { loaded.Add(path, result); continue; }
            // A user can repair a file immediately before pressing Retry.
            // Include its old marker even if its stamp has just changed.
            bool selected = retry && (retryPath == null || StringComparer.OrdinalIgnoreCase.Equals(path, retryPath));
            var reason = hasCache ? ReadFailure(path, selected) : null;
            if (reason != null) failures.Add(path, reason);
            if (retry ? selected && reason != null : reason == null) pending.Add(path);
        }
        int done = loaded.Count;
        string IdlePhase() => done + failures.Count == library.Length && library.Length > 0 ? "done" :
            action == "pause" || done > 0 ? "paused" : "idle";
        void Report(string phase, string current = null, Scores result = null, string reason = null, bool snapshot = false)
        {
            token.ThrowIfCancellationRequested();
            var data = new JsonObject { ["id"] = id, ["phase"] = phase, ["total"] = library.Length,
                ["done"] = done, ["failed"] = failures.Count, ["available"] = canRun };
            if (snapshot)
            {
                data["items"] = JsonSerializer.SerializeToNode(loaded, Json);
                data["failures"] = JsonSerializer.SerializeToNode(failures, Json);
            }
            if (current != null) data["path"] = current;
            if (result != null) data["scores"] = JsonSerializer.SerializeToNode(result, Json);
            if (reason != null) data["reason"] = reason;
            _post(data);
        }
        if (pending.Count == 0 || (!run && !retry) || !canRun)
        {
            Report(IdlePhase(), snapshot: true);
            return;
        }

        Directory.CreateDirectory(_directory);
        Report("running", snapshot: true);
        using var worker = new Worker(_exe, token, _log);
        await worker.Start();
        // DSD decimation takes considerably longer. Make the faster results usable first.
        foreach (var path in pending.OrderBy(p => Path.GetExtension(p).ToLowerInvariant() is ".dsf" or ".dff"))
        {
            token.ThrowIfCancellationRequested();
            Report("running", path);
            var before = Inspect(path);
            Scores scores = null;
            string error = "文件不存在或无法访问";
            if (before != null)
            {
                (scores, error) = await worker.Analyze(path);
                if (before != Inspect(path)) { scores = null; error = "分析期间文件发生变化"; }
            }
            token.ThrowIfCancellationRequested();
            var file = CacheFile(path);
            if (scores != null)
            {
                Commit(file, new Cached(before, scores));
                File.Delete(file + ".failed");
                failures.Remove(path);
                done++;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(error)) error = "无法分析此文件";
                Commit(file + ".failed", new Failure(before, error));
                failures[path] = error;
            }
            Report("running", path, scores, error);
        }
        Report(IdlePhase());
    }

    internal sealed class MissingVisualCppException : Exception { }

    internal static void CheckStartup(string response)
    {
        if (response == "missing-vc-x64") throw new MissingVisualCppException();
        if (response != "ready-v1") throw new InvalidOperationException("分析组件未就绪");
    }

    // A persistent, low-priority x64 subprocess isolates native models from x86 ASIO.
    // No shell or command-line paths. stdin EOF also ends the worker on parent exit.
    private sealed class Worker : IDisposable
    {
        private readonly string _exe;
        private readonly CancellationToken _token;
        private readonly Action<string> _log;
        private Process _child;
        private CancellationTokenRegistration _kill;

        public Worker(string exe, CancellationToken token, Action<string> log) => (_exe, _token, _log) = (exe, token, log);

        public async Task Start()
        {
            _token.ThrowIfCancellationRequested();
            var process = _child = new Process { StartInfo = new ProcessStartInfo(_exe, "--worker") {
                WorkingDirectory = Path.GetDirectoryName(_exe), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, RedirectStandardError = true
            }};
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) _log("本地模型 " + e.Data); };
            process.Start();
            _kill = _token.Register(() => Kill(process));
            process.BeginErrorReadLine();
            CheckStartup(await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60), _token));
        }

        public async Task<(Scores, string)> Analyze(string path)
        {
            try
            {
                await _child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(path));
                string line = await _child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(15), _token);
                if (line == null) throw new EndOfStreamException();
                using var json = JsonDocument.Parse(line);
                if (json.RootElement.TryGetProperty("error", out var error)) return (null, error.GetString());
                var scores = json.RootElement.Deserialize<Scores>(Json);
                if (scores?.Valid() != true) throw new InvalidDataException("无效的模型输出");
                return (scores, null);
            }
            catch (Exception e) when (e is IOException or TimeoutException)
            {
                _token.ThrowIfCancellationRequested();
                Dispose();
                await Start();
                return (null, e is TimeoutException ? "分析超时" : "解码进程意外退出");
            }
        }

        private static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose()
        {
            _kill.Dispose();
            if (_child == null) return;
            Kill(_child);
            _child.Dispose();
            _child = null;
        }
    }
}
