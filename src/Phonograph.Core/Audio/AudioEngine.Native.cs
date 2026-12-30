// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Diagnostics;
using System.Threading;
using Phonograph.Audio.Dsd;
using Phonograph.NativeProbe;

namespace Phonograph.Audio;

public sealed partial class AudioEngine
{
    private string _nativeDevice, _nativeReason;
    private int _nativeLimit;
    private NativeSession _native;
    private NativeDsdFeed _nativeFeed;
    private Timer _nativeMonitor;
    private bool _nativeUnsafe;
    private const string RecoveryError = "未确认驱动已恢复 PCM，请停止播放，重新连接设备并重启播放器";

    // Use the same host as the isolated trial. Tests can substitute a device
    // without installing a driver or touching a physical audio endpoint.
    internal Func<string, IHost> NativeHost;
    private static IHost OpenNativeDevice(string name)
    {
        using var process = Process.GetCurrentProcess();
        return new Device(name, process.MainWindowHandle);
    }

    public int NativeLimit
    {
        get { lock (_gate) return _backend == OutputBackend.Asio && _nativeDevice != null &&
            _nativeDevice == DirectDevice ? _nativeLimit : 0; }
    }
    public string NativeDevice { get { lock (_gate) return NativeLimit == 0 ? null : _nativeDevice; } }
    private bool DirectDsd => NativeLimit > 0 || DopLimit > 0;

    private void SetNativePreference(int limit)
    {
        _nativeLimit = _backend == OutputBackend.Asio && _bitPerfectMode &&
            limit is 64 or 128 or 256 or 512 ? limit : 0;
        _nativeDevice = _nativeLimit == 0 ? null : DirectDevice;
    }

    public void RestoreNativePreference(string device, int limit)
    {
        lock (_gate) SetNativePreference(device == DirectDevice ? limit : 0);
    }

    internal static string NativeBlockReason(AudioSpec spec, int limit, float volume, bool perfect)
    {
        if (limit == 0 || !perfect) return "未启用直通";
        if (volume != 1f) return "调节音量时使用 PCM";
        if (spec.Kind != SampleKind.Dsd || spec.Channels != 2 || spec.DstCompressed ||
            spec.DsdRate is not (2822400 or 5644800 or 11289600 or 22579200))
            return "Native DSD 需要双声道 DSD64 至 DSD512";
        return spec.DsdRate / 44100 > limit ? "超过所选 Native DSD 上限" : null;
    }

    // Prime outside the UI thread. The caller owns this object until a Native
    // session takes it. PCM fallback always keeps its own decoder.
    private static BufferedTrack PrimeNative(string path, AudioSpec spec, TimeSpan start)
    {
        var reader = new DsfPayloadReader(path, spec.DsdRate / 16, start, native:true);
        try { return new BufferedTrack(path, reader, spec, start); }
        catch { reader.Dispose(); throw; }
    }

    private bool ReplaceNative(ref BufferedTrack next, bool paused, int version)
    {
        if (next == null || _native == null || _native.Fault || _nativeFeed.Muted ||
            _outputName != _asioDriver || _native.Rate != next.Spec.DsdRate ||
            NativeBlockReason(next.Spec, NativeLimit, _volume, _bitPerfectMode) != null) return false;

        var feed = new NativeDsdFeed(next, _native.SampleType, paused, prime:false);
        _native.ReplaceFeed(feed);
        _nativeFeed.Retire();
        _nativeFeed = feed;
        _stream.Replace(next);
        next = null;
        BindQueue(_stream, version);
        WatchNative(feed);
        return true;
    }

    private bool TryNative(AudioSpec spec, ref BufferedTrack primed, bool paused, int version)
    {
        _nativeReason = NativeBlockReason(spec, NativeLimit, _volume, _bitPerfectMode);
        if (_nativeReason != null) return false;
        try
        {
            if (primed == null) throw new InvalidOperationException("Native DSD 数据准备失败");
            _stream = new BufferedOutput(primed, true);
            primed = null;
            _native = new NativeSession((NativeHost ?? OpenNativeDevice)(_asioDriver));
            _native.Prepare(spec.DsdRate, type =>
                _nativeFeed = new NativeDsdFeed(_stream.Current, type, paused, prime:true));
            _outputRate = spec.DsdRate;
            _outputName = _asioDriver;
            _backendInUse = OutputBackend.Asio;
            _exclusive = true;
            BindQueue(_stream, version);
            _native.Start();
            WatchNative(_nativeFeed);
            AudioEngineLog($"Native DSD{spec.DsdMultiplier} · {_outputName} · {_outputRate} Hz · " +
                $"type={_native.SampleType} · buffer={_native.Samples}");
            return true;
        }
        catch (Exception ex)
        {
            AudioEngineLog($"Native DSD{spec.DsdMultiplier} · {_asioDriver} · {ex.Message}");
            _nativeReason = _native?.FailureReason ?? "Native DSD 初始化失败";
            DisposeOutput();
            if (_nativeUnsafe) throw new InvalidOperationException(RecoveryError);
            return false;
        }
    }

    // No dispatcher or application calls on ASIO's audio callback. An old
    // timer cannot advance a replacement track or close a new driver.
    private void WatchNative(NativeDsdFeed feed)
    {
        _nativeMonitor?.Dispose();
        feed.LastCallback = Environment.TickCount;
        _nativeMonitor = new Timer(_ =>
        {
            lock (_gate)
            {
                if (feed != _nativeFeed || _disposed || _nativeMonitor == null) return;
                bool fault = _native.Fault || unchecked((uint)(Environment.TickCount - feed.LastCallback)) > 4000;
                if (!fault && (!feed.Finished || feed.Paused || _pendingSeek.HasValue)) return;
                _nativeMonitor.Dispose();
                _nativeMonitor = null;
                if (fault) feed.Mute();
                _stream.End?.Invoke(fault ? new InvalidOperationException("Native DSD 驱动要求重置或停止响应") :
                    _stream.Current.Ring.ReadError);
            }
        }, null, 60, 60);
    }

    private void UpdateNativeStatus(AudioSpec spec)
    {
        _bitPerfect = new BitPerfectStatus
        {
            Backend = OutputBackend.Asio, AsioDriver = _outputName, DeviceName = _outputName,
            Source = spec, SourceIsDsd = true, IsNativeDsd = true,
            SourceBitDepth = 1, OutputBitDepth = 1, ExclusiveMode = true,
            RateMatches = spec.DsdRate == _native.Rate, ChannelsMatch = true, DepthSufficient = true,
            NoSoftwareProcessing = !_nativeFeed.Muted,
            Reason = _nativeFeed.Muted ? "静音，切换至 PCM" : null,
            OutputFormat = $"Native DSD{spec.DsdMultiplier} · {spec.DsdRate / 1000000d:0.####} MHz · " +
                (_native.SampleType == 33 ? "MSB" : "LSB")
        };
        BitPerfectErrorMessage = null;
    }

    private void CloseNative()
    {
        _nativeMonitor?.Dispose();
        _nativeMonitor = null;
        var session = _native;
        _native = null;
        _nativeFeed?.Retire();
        _nativeFeed = null;
        if (session == null) return;
        try { _nativeUnsafe = !session.Close(); }
        catch (Exception ex) { _nativeUnsafe = true; AudioEngineLog(ex.Message); }
        if (_nativeUnsafe)
        {
            AudioEngineLog(RecoveryError);
            ReportError(RecoveryError);
        }
    }
}
