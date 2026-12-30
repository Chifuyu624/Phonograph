// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;


namespace Phonograph.Audio
{
    /// <summary>播放引擎事件参数。</summary>
    public sealed class TrackLoadedEventArgs : EventArgs
    {
        public string Path { get; set; }
        public AudioSpec Spec { get; set; }
        public BitPerfectStatus BitPerfect { get; set; }
        public TimeSpan Duration { get; set; }
    }

    public sealed partial class AudioEngine : IDisposable
    {
        private readonly object _gate = new();
        private SynchronizationContext _sync;
        private IWavePlayer _output;
        private MMDevice _device;
        private BufferedOutput _stream;
        private PcmOutput _pcm;
        private PcmFormat _target;
        private AsioPcmOutput _asioFormat;
        private int _outputRate;
        private bool _exclusive;
        private string _outputName;
        private string _fallback;
        private AsioRingBuffer _asioProvider => _backendInUse == OutputBackend.Asio ? _stream?.Current.Ring : null;
        public Func<string, string> PeekNext { get; set; }
        public Func<string, string, bool> CommitNext { get; set; }

        private string _currentPath;
        private AudioSpec _currentSpec;
        private BitPerfectStatus _bitPerfect;
        private TimeSpan _duration;
        private PlayerState _state = PlayerState.Stopped;
        private float _volume = 1.0f;
        private bool _bitPerfectMode = true;
        private bool _exclusivePreferred = true;
        private string _deviceId;
        private OutputBackend _backend = OutputBackend.Wasapi;
        /// <summary>
        /// **实际生效**的输出后端。
        /// 与 _backend（用户偏好）分开：用户选了 ASIO 但 ASIO 失败时会回退 WASAPI，
        /// 此时 _backend 仍是 Asio（用于下次继续尝试），但 _backendInUse 必须是 Wasapi，
        /// 否则界面会显示"ASIO · 当前使用"而状态点是 WASAPI，自相矛盾。
        /// </summary>
        private OutputBackend _backendInUse = OutputBackend.Wasapi;

        private string _asioDriver;
        private bool _disposed;
        private int _loadGeneration;
        public int LoadGeneration => Volatile.Read(ref _loadGeneration);
        private TimeSpan? _pendingSeek;
        public bool Seeking { get { lock (_gate) return _pendingSeek.HasValue; } }

        public AudioEngine()
        {
            _sync = SynchronizationContext.Current;
        }

        /// <summary>
        /// 指定用于把事件/初始化调度回 UI 线程的同步上下文。
        ///
        /// 为什么需要显式设置：ASIO 必须在 STA 线程实例化，而引擎默认在线程池
        /// （MTA）上打开输出。若 <c>SynchronizationContext.Current</c> 在构造时
        /// 尚不可用（例如引擎在 Application 完全启动前被创建），_sync 会是 null，
        /// 调度就不会发生，ASIO 会一直失败。宿主应在 UI 就绪后调用本方法补上。
        /// </summary>
        public void AttachSynchronizationContext(SynchronizationContext context)
        {
            if (context != null) _sync = context;
        }

        // ---------------- 事件 ----------------

        public event EventHandler<TrackLoadedEventArgs> TrackLoaded;
        public event EventHandler<PlayerState> StateChanged;
        public event EventHandler<string> Error;

        /// <summary>回退提示（例如独占失败改用共享）。UI 应如实展示给用户。</summary>
        public event EventHandler<string> Notice;

        /// <summary>诊断输出（供宿主写日志）。用于排查"为什么某个后端没生效"。</summary>
        public event Action<string> StartupDiagnostics;

        /// <summary>
        /// **一首曲目自然播放结束**（主动 Stop/Pause/换歌**不会**触发）。
        ///
        /// 这是播放列表、列表循环、单曲循环、随机播放的**唯一触发点**。
        /// 本轮之前引擎完全不报告这件事 —— 所以一首放完就彻底停住，
        /// 所谓的"播放模式"根本无从实现。
        ///
        /// 两条路径分别接进来：
        ///   · WASAPI → <see cref="EndTrackingPlayer.EndedNaturally"/>
        ///   · ASIO   → <see cref="BufferedOutput.End"/>（缓冲耗尽，且没有兼容的待播曲目）
        /// </summary>
        public event EventHandler PlaybackEnded;

        // ---------------- 属性 ----------------

        public PlayerState State { get { lock (_gate) return _state; } }

        public string CurrentPath { get { lock (_gate) return _currentPath; } }

        public AudioSpec CurrentSpec { get { lock (_gate) return _currentSpec; } }

        public BitPerfectStatus BitPerfect { get { lock (_gate) return _bitPerfect; } }

        public TimeSpan Duration { get { lock (_gate) return _duration; } }

        public TimeSpan Position
        {
            get
            {
                lock (_gate)
                {
                    if (_pendingSeek.HasValue) return _pendingSeek.Value;
                    var track = _stream?.Current;
                    if (track == null) return TimeSpan.Zero;
                    double elapsed = (double)track.Ring.SourceDelivered / track.Ring.WaveFormat.AverageBytesPerSecond;
                    return TimeSpan.FromSeconds(Math.Min((track.Start.TotalSeconds + elapsed), _duration.TotalSeconds));
                }
            }
        }

        public bool BitPerfectMode
        {
            get { lock (_gate) return _bitPerfectMode; }
            set
            {
                lock (_gate) _bitPerfectMode = value;
                ApplyVolume();
            }
        }

        /// <summary>优先使用 WASAPI 独占。关闭后一律走共享。</summary>
        // Commit the output dialog as one change. A chain of property setters would
        // launch multiple asynchronous reloads of the same track.
        public void ConfigureOutput(string mode, string id, bool bitPerfect, int dopLimit = 0, int nativeLimit = 0)
        {
            lock (_gate)
            {
                _backend = mode == "asio" ? OutputBackend.Asio : OutputBackend.Wasapi;
                if (_backend == OutputBackend.Asio) _asioDriver = id;
                else
                {
                    _deviceId = string.IsNullOrEmpty(id) ? null : id;
                    _exclusivePreferred = mode == "exclusive";
                }
                _bitPerfectMode = bitPerfect;
                SetDopPreference(dopLimit);
                SetNativePreference(nativeLimit);
                Reload();
            }
        }

        public bool ExclusivePreferred
        {
            get { lock (_gate) return _exclusivePreferred; }
            set
            {
                bool changed;
                lock (_gate)
                {
                    changed = _exclusivePreferred != value;
                    _exclusivePreferred = value;
                }
                if (changed) Reload();
            }
        }

        /// <summary>输出设备 ID（null = 系统默认设备）。切换后自动重开输出。</summary>
        public string DeviceId
        {
            get { lock (_gate) return _deviceId; }
            set
            {
                bool changed;
                lock (_gate)
                {
                    changed = _deviceId != value;
                    _deviceId = value;
                }
                if (changed && CurrentPath != null) Reload();
            }
        }

        /// <summary>
        /// 输出后端。切到 ASIO 时必须同时给出 <see cref="AsioDriver"/>。
        ///
        /// Windows 播放器以 x86 编译，选择与进程位数匹配的 ASIO 驱动。
        /// </summary>
        public OutputBackend Backend
        {
            get { lock (_gate) return _backend; }
            set
            {
                bool changed;
                lock (_gate)
                {
                    changed = _backend != value;
                    _backend = value;
                }
                if (changed && CurrentPath != null) Reload();
            }
        }

        /// <summary>
        /// ASIO 缓冲欠载次数（只读，诊断用）。
        ///
        /// 音频回调取不到足够数据时累加。**这是判断爆音成因的直接证据**：
        ///   · 持续增长 → 缓冲不足或解码太慢（供给问题）
        ///   · 保持为 0 但仍有爆音 → 问题在别处（驱动/格式/时钟）
        /// </summary>
        public long AsioUnderrunCount
        {
            get
            {
                var p = _asioProvider;
                return p == null ? 0 : System.Threading.Interlocked.Read(ref p.UnderrunCount);
            }
        }

        /// <summary>
        /// 因供给不足而补进去的静音字节数（只读，诊断用）。
        ///
        /// 这是**比欠载次数更直接**的爆音度量：它按字节数算，
        /// 哪怕每个回调只差一点（听感上就是持续爆音），也会如实累加，
        /// 不会像"只在取到 0 字节时才 +1"那样漏报。
        /// </summary>
        public long AsioPaddedBytes
        {
            get
            {
                var p = _asioProvider;
                return p == null ? 0 : System.Threading.Interlocked.Read(ref p.BytesPadded);
            }
        }

        /// <summary>
        /// 已由后台填充线程送进缓冲的音频总字节数（只读，诊断用）。
        /// 与 <see cref="AsioPaddedBytes"/> 一起用，可以算出"送到驱动的数据里有多少是静音"。
        /// </summary>
        public long AsioPumpedBytes
        {
            get
            {
                var p = _asioProvider;
                return p == null ? 0 : System.Threading.Interlocked.Read(ref p.BytesPumped);
            }
        }

        /// <summary>
        /// 中继层的采样率（= 驱动协商的采样率）。null 表示当前没有活动的 ASIO 中继层。
        /// 界面用它判断"这一行诊断该不该显示成 ASIO"，
        /// 而不要用 AsioUnderrunCount（它在非 ASIO 下也返回 0，无法区分）。
        /// </summary>
        public int? AsioRelayRate
        {
            get
            {
                var p = _asioProvider;
                return _native?.Rate ?? p?.LockedRate;
            }
        }

        /// <summary>ASIO 缓冲里当前积压的字节数（诊断用）。</summary>
        public int AsioBufferedBytes
        {
            get
            {
                var p = _asioProvider;
                return p == null ? 0 : p.BufferedBytes;
            }
        }

        /// <summary>
        /// ASIO 中继层的格式（只读，诊断/回归用）。
        ///
        /// **必须是 IEEE float。** 中继层只搬字节，而音源输出 float32；
        /// 若这里变成 `32bit PCM`，NAudio 会按声明选**直通**转换器，
        /// 把 float 位型当 int32 送给驱动 → **持续失真**（真实用户踩过，且
        /// 所有供给类指标全绿、完全测不出来）。所以这条要有断言守着。
        /// </summary>
        public WaveFormat AsioRelayFormat
        {
            get
            {
                var p = _asioProvider;
                return p == null ? null : _pcm?.WaveFormat;
            }
        }

        /// <summary>
        /// ASIO 缓冲当前积压的毫秒数（诊断用）。
        /// 给界面看的：字节数用户判断不了"够不够"，毫秒数一眼就知道缓冲有多深。
        /// </summary>
        public int AsioBufferedMs
        {
            get
            {
                var p = _asioProvider;
                if (p == null) return 0;
                int bps = p.WaveFormat.AverageBytesPerSecond;
                if (bps <= 0) return 0;
                return (int)((long)p.BufferedBytes * 1000 / bps);
            }
        }
        /// <summary>实际生效的输出后端（只读）。界面应显示这个，而不是用户偏好。</summary>
        public OutputBackend BackendInUse
        {
            get { lock (_gate) return _backendInUse; }
        }

        /// <summary>ASIO 驱动名（Backend 为 Asio 时使用）。</summary>
        public string AsioDriver
        {
            get { lock (_gate) return _asioDriver; }
            set
            {
                bool changed;
                lock (_gate)
                {
                    changed = _asioDriver != value;
                    _asioDriver = value;
                }
                if (changed && CurrentPath != null) Reload();
            }
        }

        /// <summary>音量 0.0~1.0。在输出前实时生效。</summary>
        public float Volume
        {
            get { lock (_gate) return _volume; }
            set
            {
                lock (_gate) _volume = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
                ApplyVolume();
            }
        }

        // ---------------- 播放控制 ----------------

        /// <summary>加载并开始播放一个文件。</summary>
        public void Load(string path) => BeginLoad(path, null, false);

        // Restore directly at the saved position, without a burst from the beginning.
        public void ResumeAt(string path, TimeSpan position) => BeginLoad(path, position, false, true);

        private void BeginLoad(string path, TimeSpan? position, bool seek, bool resume = false)
        {
            ThrowIfDisposed();
            int version;
            lock (_gate)
            {
                version = Interlocked.Increment(ref _loadGeneration);
                _pendingSeek = position;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                WaveStream reader = null;
                BufferedTrack primed = null;
                try
                {
                    reader = AudioDecoderFactory.OpenAt(path, position ?? TimeSpan.Zero, out var spec,
                        () => version != LoadGeneration);
                    if (spec.Kind == SampleKind.Dsd && version == LoadGeneration &&
                        NativeBlockReason(spec, NativeLimit, Volume, BitPerfectMode) == null)
                    {
                        try { primed = PrimeNative(path, spec, position ?? TimeSpan.Zero); }
                        catch (Exception ex) { AudioEngineLog("Native DSD · " + ex.Message); }
                    }
                    // Prepare the decoder on a worker. Only device changes require the ASIO STA.
                    void Start()
                    {
                        lock (_gate)
                        {
                            if (version != LoadGeneration || _disposed) return;
                            bool paused = !resume && position.HasValue && _state == PlayerState.Paused;
                            var start = position ?? TimeSpan.Zero;
                            bool replace = _native == null && _dop == null && (spec.Kind != SampleKind.Dsd || !DirectDsd) &&
                                (seek || position == null) && _stream != null &&
                                _backendInUse == _backend && _outputRate == spec.SampleRate &&
                                _stream.Current.Spec.Kind == spec.Kind && _stream.Current.Spec.BitDepth == spec.BitDepth &&
                                _stream.Current.Spec.SampleRate == spec.SampleRate &&
                                new PcmFormat(_stream.WaveFormat).SameSamples(new PcmFormat(BufferedTrack.OutputFormat(path, reader.WaveFormat))) &&
                                (_backendInUse == OutputBackend.Asio || _output.PlaybackState == PlaybackState.Playing);
                            if (replace)
                            {
                                var replacement = new BufferedTrack(path, reader, spec, start);
                                reader = null;
                                _stream.Replace(replacement);
                                BindQueue(_stream, version);
                                if (!paused && _state == PlayerState.Paused) _output.Play();
                            }
                            else if (!ReplaceNative(ref primed, paused, version))
                            {
                                DisposeOutput();
                                var first = reader;
                                reader = null;
                                OpenOutput(path, first, spec, start, paused, version, ref primed);
                            }
                            _state = paused ? PlayerState.Paused : PlayerState.Playing;
                            _pendingSeek = null;
                            UpdateTrack(_stream.Current);
                        }
                    }

                    if ((Backend == OutputBackend.Asio || BackendInUse == OutputBackend.Asio) && _sync != null &&
                        Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                    {
                        Exception failed = null;
                        _sync.Send(_ => { try { Start(); } catch (Exception ex) { failed = ex; } }, null);
                        if (failed != null) throw failed;
                    }
                    else Start();
                    if (version != LoadGeneration) return;
                    if (!position.HasValue || resume) AnnounceTrack();
                    RaiseState();
                }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (version != LoadGeneration) return;
                        _pendingSeek = null;
                        if (_output == null && _native == null) _state = PlayerState.Stopped;
                        else
                        {
                            BindQueue(_stream, version);
                            if (_native != null) WatchNative(_nativeFeed);
                        }
                    }
                    RaiseState();
                    ReportError("加载失败 " + Path.GetFileName(path) + " · " + ex.Message);
                }
                finally { primed?.Dispose(); reader?.Dispose(); }
            });
        }

        private void UpdateTrack(BufferedTrack track)
        {
            _currentPath = track.Path;
            _currentSpec = track.Spec;
            _duration = track.Reader.TotalTime;
            UpdateStatus();
        }

        private void AnnounceTrack()
        {
            TrackLoaded?.Invoke(this, new TrackLoadedEventArgs
            {
                Path = CurrentPath, Spec = CurrentSpec, Duration = Duration, BitPerfect = BitPerfect
            });
        }

        private void BindQueue(BufferedOutput stream, int version)
        {
            stream.Peek = _native == null && _dop == null && _outputRate == stream.Current.Spec.SampleRate &&
                (stream.Current.Spec.Kind != SampleKind.Dsd || !DirectDsd) ? PeekNext : null;
            stream.Commit = (current, next) => LoadGeneration == version && CommitNext?.Invoke(current, next) == true;
            stream.Advanced = track => Dispatch(() =>
            {
                lock (_gate)
                {
                    if (version != LoadGeneration || _stream != stream || stream.Current != track) return;
                    UpdateTrack(track);
                }
                AudioEngineLog("连续播放 · 保留输出流 " + _outputRate + " Hz");
                AnnounceTrack();
                RaiseState();
            });
            stream.End = error => Dispatch(() =>
            {
                lock (_gate)
                {
                    if (version != LoadGeneration || _stream != stream) return;
                }
                if (error != null)
                {
                    Stop();
                    ReportError("音频读取失败 · " + error.Message);
                }
                else PlaybackEnded?.Invoke(this, EventArgs.Empty);
            });
            stream.Log = AudioEngineLog;
            stream.Watch(stream.Current);
        }
        private void Dispatch(Action callback)
        {
            if (_sync != null) _sync.Post(_ => callback(), null);
            else ThreadPool.QueueUserWorkItem(_ => callback());
        }

        public void Reload()
        {
            lock (_gate)
                if (_currentPath != null && _state != PlayerState.Stopped) BeginLoad(_currentPath, Position, false);
        }

        public void Play()
        {
            ThrowIfDisposed();
            lock (_gate)
            {
                if (_nativeFeed != null)
                {
                    _nativeFeed.Paused = false;
                    if (_nativeMonitor == null) WatchNative(_nativeFeed);
                }
                else
                {
                    if (_output == null) return;
                    if (_state == PlayerState.Paused) _dop?.PrepareResume();
                    try { _output.Play(); }
                    catch (Exception ex) { ReportError("恢复播放失败 " + ex.Message); return; }
                }
                _state = PlayerState.Playing;
            }
            RaiseState();
        }

        public void Pause()
        {
            lock (_gate)
            {
                if (_nativeFeed != null) _nativeFeed.Paused = true;
                else
                {
                    if (_output == null) return;
                    try { _output.Pause(); } catch { }
                }
                _state = PlayerState.Paused;
            }
            RaiseState();
        }

        public void Stop()
        {
            lock (_gate)
            {
                Interlocked.Increment(ref _loadGeneration);
                _pendingSeek = null;
                DisposeOutput();
                _state = PlayerState.Stopped;
            }
            RaiseState();
        }

        public void Seek(TimeSpan position)
        {
            lock (_gate)
            {
                if (_stream == null || _state == PlayerState.Stopped) return;
                position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, _duration.Ticks));
                BeginLoad(_currentPath, position, true);
            }
            RaiseState();
        }

        public void SeekFraction(double fraction)
        {
            TimeSpan d = Duration;
            Seek(TimeSpan.FromSeconds(d.TotalSeconds * Math.Max(0, Math.Min(1, fraction))));
        }

        public string OutputModeDescription => BitPerfect == null ? "未加载" :
            BackendInUse == OutputBackend.Asio ? "ASIO" : BitPerfect.ExclusiveMode ? "WASAPI 独占" : "WASAPI 共享";

        private void AudioEngineLog(string message)
        {
            try { StartupDiagnostics?.Invoke(message); } catch { }
        }
        private void OpenOutput(string path, WaveStream first, AudioSpec spec, TimeSpan start, bool paused, int version,
            ref BufferedTrack primed)
        {
            int outputChannels = BufferedTrack.OutputChannels(path, spec.Channels);
            _fallback = null;
            _bitPerfect = null;
            // A failed open can have consumed several seconds of input. Never re-use that decoder.
            WaveStream FreshReader()
            {
                if (first == null) return AudioDecoderFactory.OpenAt(path, start, out _);
                var source = first;
                first = null;
                return source;
            }
            void Attach(bool asio, int rate, PcmFormat destination)
            {
                var reader = FreshReader();
                try
                {
                    MediaFoundationResampler resampler = rate == spec.SampleRate ? null :
                        new MediaFoundationResampler(reader, WaveFormat.CreateIeeeFloatWaveFormat(rate, spec.Channels));
                    var track = new BufferedTrack(path, reader, spec, start, resampler);
                    reader = null;
                    _stream = new BufferedOutput(track, asio);
                    _outputRate = rate;
                    _pcm = new PcmOutput(_stream, destination) { Gain = _volume };
                }
                finally { reader?.Dispose(); }
            }

            try
            {
                if (_nativeUnsafe) throw new InvalidOperationException(RecoveryError);
                _nativeReason = null;
                _dopReason = null;
                if (spec.Kind == SampleKind.Dsd && NativeLimit > 0 &&
                    TryNative(spec, ref primed, paused, version)) return;
                // An injected driver must never fall through to real ASIO or the default endpoint.
                if (NativeHost != null) throw new InvalidOperationException(_nativeReason ?? "No virtual output");
                if (spec.Kind == SampleKind.Dsd)
                {
                    if (DopLimit > 0 && TryOpenDop(path, spec, start, paused, version)) return;
                    if (_nativeReason != null) AudioEngineLog("Native DSD → PCM · " + _nativeReason);
                }

                if (_backend == OutputBackend.Asio && !string.IsNullOrEmpty(_asioDriver))
                {
                    try
                    {
                        // Publish ownership before any probing, priming or Init that might fail.
                        var asio = new AsioOut(_asioDriver);
                        _output = asio;
                        int rate = spec.SampleRate;
                        if (!SupportsRate(asio, rate))
                        {
                            rate = new[] {44100,48000,88200,96000,176400,192000,352800,384000}
                                .Where(r => SupportsRate(asio, r)).OrderBy(r => Math.Abs(r - spec.SampleRate))
                                .FirstOrDefault(spec.SampleRate);
                        }
                        _target = new PcmFormat(WaveFormat.CreateIeeeFloatWaveFormat(rate, outputChannels));
                        Attach(true, rate, _target);
                        asio.Init(_pcm);
                        _asioFormat = AsioPcmOutput.Configure(asio, outputChannels);
                        _outputName = _asioDriver;
                        _exclusive = true;
                        _backendInUse = OutputBackend.Asio;
                        BindQueue(_stream, version);
                        if (!paused) asio.Play();
                        AudioEngineLog("ASIO " + rate + " Hz · " + _asioFormat.Description);
                        return;
                    }
                    catch (Exception ex)
                    {
                        DisposeOutput();
                        _fallback = "ASIO 打开失败，改用 WASAPI · " + ex.Message;
                        AudioEngineLog(_fallback);
                        Notice?.Invoke(this, _fallback);
                    }
                }

                _backendInUse = OutputBackend.Wasapi;
                List<PcmFormat> formats = new();
                if (_exclusivePreferred)
                {
                    using var device = AudioDeviceProbe.GetDevice(_deviceId);
                    var original = first ??= AudioDecoderFactory.OpenAt(path, start, out _);
                    formats = AudioDeviceProbe.Matches(device, new PcmFormat(BufferedTrack.OutputFormat(path, original.WaveFormat)));
                }
                foreach (var format in formats)
                {
                    try
                    {
                        OpenWasapi(format);
                        if (spec.Kind == SampleKind.Lossless && format.Valid < spec.BitDepth)
                            Notice?.Invoke(this, $"WASAPI 独占 · {spec.BitDepth} 位音源已转换为 {format.Valid} 位输出");
                        return;
                    }
                    catch (Exception ex)
                    {
                        AudioEngineLog("独占初始化失败 " + format.Describe + " · " + ex.Message);
                        DisposeOutput();
                    }
                }
                if (_exclusivePreferred)
                {
                    string reason = formats.Count == 0 ? "未匹配到同采样率的独占格式" : "独占初始化失败";
                    _fallback = reason + "，已改用共享模式";
                }
                OpenWasapi(null);
                if (_exclusivePreferred) Notice?.Invoke(this, _fallback);
            }
            catch
            {
                DisposeOutput();
                throw;
            }
            finally { first?.Dispose(); }

            void OpenWasapi(PcmFormat format)
            {
                _device = AudioDeviceProbe.GetDevice(_deviceId);
                _outputName = _device.FriendlyName;
                _exclusive = format != null;
                var raw = new WasapiOut(_device, _exclusive ? AudioClientShareMode.Exclusive : AudioClientShareMode.Shared,
                    false, _exclusive ? 100 : 150);
                var output = new EndTrackingPlayer(raw);
                _output = output;
                Attach(false, spec.SampleRate, format ??
                    new PcmFormat(WaveFormat.CreateIeeeFloatWaveFormat(spec.SampleRate, outputChannels)));
                output.Init(_pcm);
                _target = new PcmFormat(output.OutputWaveFormat);
                if (_exclusive && !format.SameSamples(_target))
                    throw new InvalidOperationException("独占实际格式与请求不一致");
                if (!_exclusive)
                {
                    using var client = _device.AudioClient;
                    _target = new PcmFormat(client.MixFormat);
                }
                StartWasapi(output, paused, version);
                AudioEngineLog("WASAPI " + (_exclusive ? "独占 " : "共享 ") + _target.Describe);
            }
        }

        private void StartWasapi(EndTrackingPlayer output, bool paused, int version)
        {
            var stream = _stream;
            BindQueue(stream, version);
            output.EndedNaturally += (sender, e) =>
            {
                if (stream.Current.Ring.ReadError == null) stream.End(null);
            };
            output.PlaybackStopped += (sender, e) =>
            {
                if (e.Exception != null && !output.StoppedByUs) stream.End(e.Exception);
            };
            if (!paused) output.Play();
        }

        private static bool SupportsRate(AsioOut asio, int rate)
        {
            try { return asio.IsSampleRateSupported(rate); } catch { return false; }
        }

        private void UpdateStatus()
        {
            if (_stream == null) return;
            var spec = _currentSpec;
            if (_native != null)
            {
                UpdateNativeStatus(spec);
                return;
            }
            if (_target == null) return;
            if (_dop != null)
            {
                UpdateDopStatus(spec);
                return;
            }
            var source = new PcmFormat(_stream.Current.Reader.WaveFormat);
            bool asio = _backendInUse == OutputBackend.Asio;
            bool verified = asio ? _asioFormat.Verified : _exclusive;
            int depth = asio ? _asioFormat.Bits : _target.Valid;
            int precision = asio ? Math.Min(24, _asioFormat.Precision) : _target.Precision;
            bool preserves = source.Float ? !asio && _target.Float : precision >= source.Valid;
            bool lossless = spec.Kind == SampleKind.Lossless && _stream.Current.Reader is not MediaFoundationReader;
            var bp = new BitPerfectStatus
            {
                Backend = _backendInUse, DeviceName = _outputName, AsioDriver = asio ? _outputName : null,
                Source = spec, SourceIsDsd = spec.Kind == SampleKind.Dsd,
                SourceBitDepth = spec.Kind == SampleKind.Dsd ? 1 : spec.BitDepth, OutputBitDepth = depth, ExclusiveMode = _exclusive,
                DepthReduced = _exclusive && verified && !source.Float && precision < source.Valid,
                RateMatches = verified && _outputRate == spec.SampleRate,
                DepthSufficient = verified && preserves,
                ChannelsMatch = verified && _target.Format.Channels == spec.Channels,
                NoSoftwareProcessing = lossless && _volume == 1 && _bitPerfectMode && preserves,
                OutputFormat = asio ? $"{_outputRate / 1000d:0.###} kHz · " + _asioFormat.Description : _target.Describe,
            };
            var reasons = new List<string>();
            if (!_exclusive) reasons.Add("共享混音，最终格式由 Windows 决定");
            else if (!verified) reasons.Add("未核实驱动格式");
            if (spec.Kind == SampleKind.Dsd)
            {
                reasons.Add("DSD 转 PCM");
                bp.NativeReason = _nativeReason;
                if (_nativeReason != null) reasons.Add(_nativeReason);
                bp.DopReason = _nativeReason != null && DopLimit == 0 ? null :
                    _dopReason ?? DopBlockReason(spec, DopLimit, _volume, _bitPerfectMode);
                if (bp.DopReason != null && bp.DopReason != bp.NativeReason) reasons.Add(bp.DopReason);
            }
            else if (!lossless) reasons.Add("解码后的 PCM，未验证源精度");
            if (_outputRate != spec.SampleRate) reasons.Add("已重采样");
            if (bp.DepthReduced) reasons.Add("位深降低");
            if (source.Float && !preserves && !bp.SourceIsDsd) reasons.Add("浮点源格式转换");
            if (_volume != 1) reasons.Add(_volume == 0 ? "已静音" : $"软件音量 {_volume:P0}");
            if (!_bitPerfectMode) reasons.Add("已关闭位完美偏好");
            bp.Reason = reasons.Count > 0 ? string.Join(" · ", reasons) : null;
            _bitPerfect = bp;
            BitPerfectErrorMessage = _fallback;
        }

        public string BitPerfectErrorMessage { get; private set; }
        public static MMDevice GetDefaultRenderDevice() => AudioDeviceProbe.GetDevice(null);

        private void ApplyVolume()
        {
            lock (_gate)
            {
                if (_nativeFeed != null && !_nativeFeed.Muted && (_volume != 1 || !_bitPerfectMode))
                {
                    _nativeFeed.Mute();
                    UpdateStatus();
                    Reload();
                    return;
                }
                if (_dop != null && !_dop.Muted && (_volume != 1 || !_bitPerfectMode))
                {
                    _dop.Muted = true;
                    UpdateStatus();
                    Reload();
                    return;
                }
                if (_pcm == null) return;
                // Returning to unity after a software volume change requires
                // re-opening the selected DSD route.
                bool resumeDirect = _pcm.Gain != 1 && _volume == 1 && _currentSpec?.Kind == SampleKind.Dsd &&
                    DirectDsd && _bitPerfectMode;
                _pcm.Gain = _volume;
                UpdateStatus();
                if (resumeDirect) Reload();
            }
        }

        private void DisposeOutput()
        {
            CloseNative();
            var player = _output;
            var stream = _stream;
            _stream = null;
            _output = null;
            _pcm = null;
            if (_dop != null) _dop.Muted = true;
            _dop = null;
            _target = null;
            _asioFormat = null;
            try { player?.Stop(); } catch { }
            // NAudio 2.2.1 does not wait for an in-flight ASIO callback on teardown.
            // Compatible track changes never enter this path.
            if (player is AsioOut) Thread.Sleep(250);
            try { player?.Dispose(); } catch { }
            stream?.Dispose();
            _device?.Dispose();
            _device = null;
        }

        private void RaiseState()
        {
            var h = StateChanged;
            if (h == null) return;
            PlayerState s = State;
            if (_sync != null) _sync.Post(_ => h(this, s), null);
            else h(this, s);
        }

        private void ReportError(string message)
        {
            var h = Error;
            if (h == null) return;
            if (_sync != null) _sync.Post(_ => h(this, message), null);
            else h(this, message);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AudioEngine));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _loadGeneration);
            lock (_gate)
            {
                DisposeOutput();
                _state = PlayerState.Stopped;
            }
        }
    }
}
