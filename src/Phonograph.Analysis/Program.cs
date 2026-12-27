// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Phonograph.Analysis;

// One CPU worker per analysis run. Standard I/O is the only connection to the player.
// A request is a JSON string (a local library path), followed by one response line.
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is not ["--worker"] || !Console.IsInputRedirected) return 1;
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (System.ComponentModel.Win32Exception) { }
        try
        {
            // Do not silently switch to the system ONNX build if extraction was incomplete.
            foreach (var name in new[] { "onnxruntime.dll", "onnxruntime_providers_shared.dll" })
                if (!File.Exists(Path.Combine(AppContext.BaseDirectory, name)))
                    throw new FileNotFoundException($"缺少分析组件 {name}，请重新完整解压播放器。");
            // Probe from the x64 worker. A registry or System32 check in the
            // 32-bit player could report a working x86 CRT instead.
            var missing = RuntimeProbe.FirstMissing(LoadRuntime);
            if (missing != null)
            {
                Console.Error.WriteLine("Missing x64 runtime component " + missing);
                Console.WriteLine("missing-vc-x64");
                return 3;
            }
            using var models = new Models();
            Console.WriteLine("ready-v1");
            while (Console.ReadLine() is { } request)
            {
                try
                {
                    var path = JsonSerializer.Deserialize<string>(request)!;
                    var scores = models.Analyze(path);
                    Console.WriteLine(JsonSerializer.Serialize(scores));
                }
                catch (OnnxRuntimeException) { throw; }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { error = e switch {
                        FileNotFoundException => "文件不存在",
                        UnauthorizedAccessException => "没有读取权限",
                        EndOfStreamException => "音频提前结束，请检查源文件",
                        NotSupportedException => "暂不支持这种音频格式",
                        _ => "无法解码或可分析的音频太短"
                    }}));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
            return 2;
        }
    }

    private static bool LoadRuntime(string name)
    {
        var flags = DllImportSearchPath.System32 | DllImportSearchPath.ApplicationDirectory;
        if (!NativeLibrary.TryLoad(name, typeof(Program).Assembly, flags, out var handle)) return false;
        NativeLibrary.Free(handle);
        return true;
    }
}

internal sealed class Models : IDisposable
{
    private static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "models");
    private readonly List<InferenceSession> _sessions = new();
    private readonly InferenceSession _base;
    private readonly string[] _styles;
    private readonly (InferenceSession Session, int Size, int Index)[] _heads;

    public Models()
    {
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        (InferenceSession, string[]) Load(string name)
        {
            var prefix = Path.Combine(DirectoryPath, name);
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(prefix + ".json"));
            var classes = metadata.RootElement.GetProperty("classes").Deserialize<string[]>()!;
            var session = new InferenceSession(prefix + ".onnx", options);
            _sessions.Add(session);
            return (session, classes);
        }
        (InferenceSession, int, int) Head(string name, string label)
        {
            var (session, classes) = Load(name + "-discogs-effnet-1");
            var index = Array.IndexOf(classes, label);
            if (index < 0) throw new InvalidDataException(name);
            return (session, classes.Length, index);
        }
        try
        {
            (_base, _styles) = Load("discogs-effnet-bsdynamic-1");
            _heads = [
                Head("mood_happy", "happy"), Head("mood_sad", "sad"),
                Head("mood_relaxed", "relaxed"), Head("mood_aggressive", "aggressive"),
                Head("mtg_jamendo_moodtheme", "positive") ];
        }
        catch { Dispose(); throw; }
    }

    // Share the encoder across the five heads. Accumulate means online, never keep a song's
    // spectrogram or embeddings on disk. Each row represents approximately one second.
    public object Analyze(string path)
    {
        const int patchSize = 128 * 96;
        var buffer = new float[8 * patchSize];
        var genres = new double[_styles.Length];
        var sums = new double[_heads.Length];
        int count = 0;
        foreach (var batch in MelReader.Read(path).Chunk(8))
        {
            for (int i = 0; i < batch.Length; i++) batch[i].CopyTo(buffer, i * patchSize);
            var tensor = new DenseTensor<float>(buffer.AsMemory(0, batch.Length * patchSize),
                [batch.Length, 128, 96]);
            var input = NamedOnnxValue.CreateFromTensor("melspectrogram", tensor);
            using var features = _base.Run([input], ["activations", "embeddings"]);
            var style = features.First(o => o.Name == "activations").AsTensor<float>().ToArray();
            if (style.Length != batch.Length * genres.Length) throw new InvalidDataException();
            for (int i = 0; i < style.Length; i++) genres[i % genres.Length] += style[i];
            var embeddings = features.First(o => o.Name == "embeddings").AsTensor<float>();
            var shared = NamedOnnxValue.CreateFromTensor("embeddings", embeddings);
            for (int i = 0; i < _heads.Length; i++)
            {
                var (session, size, index) = _heads[i];
                using var outputs = session.Run([shared], ["activations"]);
                var values = outputs.First().AsTensor<float>().ToArray();
                if (values.Length != batch.Length * size) throw new InvalidDataException();
                for (int j = index; j < values.Length; j += size) sums[i] += values[j];
            }
            count += batch.Length;
        }
        if (count == 0 || !sums.All(double.IsFinite) || !genres.All(double.IsFinite))
            throw new InvalidDataException();
        double Score(int i) => Math.Round(Math.Clamp(sums[i] / count, 0, 1), 7);
        var top = Enumerable.Range(0, genres.Length).OrderByDescending(i => genres[i])
            .Select(i => _styles[i].Split("---").Last()).Distinct().Take(3).ToArray();
        return new { happy = Score(0), sad = Score(1), relaxed = Score(2),
            aggressive = Score(3), positive = Score(4), styles = top };
    }

    public void Dispose()
    {
        foreach (var session in _sessions) session.Dispose();
        _sessions.Clear();
    }
}
