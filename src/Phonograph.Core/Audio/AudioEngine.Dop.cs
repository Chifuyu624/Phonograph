// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Phonograph.Audio.Dsd;

namespace Phonograph.Audio;

public sealed partial class AudioEngine
{
    private DopOutput _dop;
    private string _dopReason, _dopDevice;
    private int _dopLimit;

    // Never inherit DoP consent when switching drivers or following the system default.
    private string DirectDevice => _backend == OutputBackend.Asio
        ? (string.IsNullOrWhiteSpace(_asioDriver) ? null : "asio:" + _asioDriver)
        : (_exclusivePreferred && !string.IsNullOrWhiteSpace(_deviceId) ? "exclusive:" + _deviceId : null);

    public int DopLimit { get { lock (_gate) return DirectDevice != null && DirectDevice == _dopDevice ? _dopLimit : 0; } }
    public string DopDevice { get { lock (_gate) return DopLimit == 0 ? null : _dopDevice; } }

    private void SetDopPreference(int limit)
    {
        _dopLimit = limit is 64 or 128 or 256 && _bitPerfectMode ? limit : 0;
        _dopDevice = _dopLimit == 0 ? null : DirectDevice;
    }

    public void RestoreDopPreference(string device, int limit)
    {
        lock (_gate) SetDopPreference(device == DirectDevice ? limit : 0);
    }

    internal static string DopBlockReason(AudioSpec spec, int limit, float volume, bool bitPerfect)
    {
        if (limit == 0 || !bitPerfect) return "未启用直通";
        if (volume != 1f) return "调节音量时使用 PCM";
        if (spec.Channels != 2 || spec.DsdRate is not (2822400 or 5644800 or 11289600))
            return "直通仅支持双声道 DSD64 至 DSD256";
        return spec.DsdRate / 44100 > limit ? "超过所选 DoP 上限" : null;
    }

    internal static void RequireDopRate(Func<int, bool> supports, int rate)
    {
        bool accepted;
        try { accepted = supports(rate); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("无法查询 ASIO 载波采样率", ex);
        }
        if (!accepted) throw new NotSupportedException("ASIO 驱动不支持所需载波采样率");
    }

    private bool TryOpenDop(string path, AudioSpec spec, TimeSpan start, bool paused, int version)
    {
        int limit = DopLimit;
        int rate = spec.DsdRate / 16;
        _dopReason = DopBlockReason(spec, limit, _volume, _bitPerfectMode);
        string attempt = $"DSD{spec.DsdRate / 44100} · DoP {rate} Hz · {_backend} · limit={limit}";
        if (_dopReason != null)
        {
            AudioEngineLog($"{attempt} · PCM · {_dopReason}");
            return false;
        }
        bool asio = _backend == OutputBackend.Asio;
        try
        {
            var reader = new DsfPayloadReader(path, rate, start);
            _stream = new BufferedOutput(new BufferedTrack(path, reader, spec, start), asio);
            _outputRate = rate;
            _exclusive = true;
            _backendInUse = _backend;
            var packed = new PcmFormat(new WaveFormat(rate, 24, 2));
            if (asio)
            {
                var driver = new AsioOut(_asioDriver);
                _output = driver;
                _outputName = _asioDriver;
                // A failed capability query and a negative answer are different diagnostics.
                RequireDopRate(driver.IsSampleRateSupported, rate);
                _dop = new DopOutput(_stream, packed, true);
                // Exactly represent all signed 24-bit words in the existing float relay.
                // The unity relay is private and cannot receive the player's gain slider.
                var relay = new PcmOutput(_dop, new PcmFormat(WaveFormat.CreateIeeeFloatWaveFormat(rate, 2)));
                driver.Init(relay);
                _asioFormat = AsioPcmOutput.Configure(driver, 2);
                _target = new PcmFormat(driver.OutputWaveFormat);
                if (!_asioFormat.Verified || _target.Float || _target.Valid < 24 || _target.Format.SampleRate != rate)
                    throw new NotSupportedException("ASIO 未确认匹配的高位深整数格式");
                BindQueue(_stream, version);
                if (!paused) driver.Play();
            }
            else
            {
                _device = AudioDeviceProbe.GetDevice(_deviceId);
                _outputName = _device.FriendlyName;
                var target = AudioDeviceProbe.Matches(_device, packed).FirstOrDefault(f => !f.Float && f.Valid >= 24)
                    ?? throw new NotSupportedException("独占模式未找到所需的 24 位或更高整数格式");
                _dop = new DopOutput(_stream, target, false);
                var output = new EndTrackingPlayer(new WasapiOut(_device, AudioClientShareMode.Exclusive, false, 100));
                _output = output;
                output.Init(_dop);
                _target = new PcmFormat(output.OutputWaveFormat);
                if (!target.SameSamples(_target)) throw new NotSupportedException("独占输出格式发生变化");
                StartWasapi(output, paused, version);
            }
            AudioEngineLog($"{attempt} · DoP · {_outputName} · {_target.Describe}");
            return true;
        }
        catch (Exception ex)
        {
            DisposeOutput();
            _dopReason = ex.Message;
            string message = $"DoP 未开启，改用 PCM · {rate / 1000d:0.###} kHz · {_dopReason}";
            AudioEngineLog($"{attempt} · {message} · {ex.GetBaseException().GetType().Name} · {ex.GetBaseException().Message}");
            Notice?.Invoke(this, message);
            return false;
        }
    }

    private void UpdateDopStatus(AudioSpec spec)
    {
        _bitPerfect = new BitPerfectStatus
        {
            Backend = _backendInUse, DeviceName = _outputName,
            AsioDriver = _backendInUse == OutputBackend.Asio ? _outputName : null,
            Source = spec, SourceIsDsd = true, SourceBitDepth = 1, OutputBitDepth = _target.Valid,
            NativeReason = _nativeReason, IsDop = true, ExclusiveMode = true, RateMatches = _outputRate * 16 == spec.DsdRate,
            DepthSufficient = true, ChannelsMatch = true, NoSoftwareProcessing = !_dop.Muted,
            Reason = _dop.Muted ? "静音，切换至 PCM" : null,
            OutputFormat = $"DoP · {_outputRate / 1000d:0.###} kHz · {_target.Valid} 位载波"
        };
        BitPerfectErrorMessage = null;
    }
}
