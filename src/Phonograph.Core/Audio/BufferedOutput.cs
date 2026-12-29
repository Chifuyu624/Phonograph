// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Threading;
using NAudio.Wave;

namespace Phonograph.Audio;

// One decoder and producer per track. A compatible successor has its own prefilled
// ring. The hardware callback can straddle a boundary without opening files or drivers.
internal sealed class BufferedTrack : IDisposable
{
    public readonly string Path;
    public readonly WaveStream Reader;
    public readonly AudioSpec Spec;
    public readonly AsioRingBuffer Ring;
    public readonly TimeSpan Start;
    private readonly IDisposable _converter;
    private int _disposed;
    internal int Requested;

    // A mono ASIO stream can reach only the first hardware output. Mirror mono
    // MP3 on the producer thread, leaving the decoder and analysis in native mono.
    internal static int OutputChannels(string path, int channels) =>
        channels == 1 && path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? 2 : channels;

    internal static WaveFormat OutputFormat(string path, WaveFormat source) =>
        OutputChannels(path, source.Channels) == source.Channels ? source :
            WaveFormat.CreateIeeeFloatWaveFormat(source.SampleRate, 2);

    public BufferedTrack(string path, WaveStream reader, AudioSpec spec, TimeSpan start, IWaveProvider converted = null)
    {
        Path = path;
        Reader = reader;
        Start = start;
        Spec = spec;
        _converter = converted as IDisposable;
        var provider = converted ?? reader;
        if (OutputChannels(path, provider.WaveFormat.Channels) != provider.WaveFormat.Channels)
            provider = provider.ToSampleProvider().ToStereo(1, 1).ToWaveProvider();
        Ring = new AsioRingBuffer(provider.WaveFormat);
        Ring.SetSource(provider);
        if (!Ring.Prime() && (Ring.ReadError != null || Ring.BufferedBytes == 0))
        {
            Dispose();
            throw new IOException("音源预读失败", Ring.ReadError);
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Ring.Dispose();
        _converter?.Dispose();
        Reader.Dispose();
    }
}

internal sealed class BufferedOutput : IWaveProvider, IDisposable
{
    private readonly object _swap = new();
    private readonly bool _asio;
    private volatile BufferedTrack _next;
    internal bool ReadyForTransition => _next != null;
    private volatile BufferedTrack _current;
    private bool _ended;
    private bool _disposed;
    public BufferedTrack Current => _current;
    public WaveFormat WaveFormat { get; }
    public Func<string, string> Peek;
    public Func<string, string, bool> Commit;
    public Action<BufferedTrack> Advanced;
    public Action<Exception> End;
    public Action<string> Log;

    public BufferedOutput(BufferedTrack track, bool asio)
    {
        _current = track;
        WaveFormat = track.Ring.WaveFormat;
        _asio = asio;
    }

    public void Watch(BufferedTrack track)
    {
        if (Peek == null) return;
        track.Ring.BufferedToEnd = () => Prepare(track);
        if (track.Ring.Exhausted && track.Ring.ReadError == null) Prepare(track);
    }

    private void Prepare(BufferedTrack track)
    {
        if (Interlocked.Exchange(ref track.Requested, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            WaveStream reader = null;
            BufferedTrack next = null;
            try
            {
                if (track != _current) return;
                var path = Peek(track.Path);
                if (path == null) return;
                reader = AudioDecoderFactory.Open(path, out var spec);
                if (spec.Kind != track.Spec.Kind || spec.BitDepth != track.Spec.BitDepth ||
                    !new PcmFormat(WaveFormat).SameSamples(new PcmFormat(BufferedTrack.OutputFormat(path, reader.WaveFormat)))) return;
                next = new BufferedTrack(path, reader, spec, TimeSpan.Zero);
                reader = null;
                lock (_swap)
                {
                    if (_disposed || _ended || track != _current) return;
                    _next = next;
                    next = null;
                }
            }
            catch (Exception ex) { Log?.Invoke("下一曲无法预读，将按常规切换。" + ex.Message); }
            finally { next?.Dispose(); reader?.Dispose(); }
        });
    }

    public void Replace(BufferedTrack replacement)
    {
        BufferedTrack old, pending;
        lock (_swap)
        {
            old = _current;
            pending = _next;
            _next = null;
            _current = replacement;
            _ended = false;
        }
        Watch(replacement);
        old.Dispose();
        pending?.Dispose();
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_swap)
        {
            if (_disposed) return 0;
            int written = 0;
            while (written < count && !_ended)
            {
                var old = _current;
                var ring = old.Ring;
                written += ring.ReadAvailable(buffer, offset + written, count - written);
                if (written == count) return written;
                if (!ring.Exhausted || ring.BufferedBytes > 0)
                {
                    if (ring.BufferedBytes > 0 && count - written >= WaveFormat.BlockAlign) continue;
                    ring.RecordUnderrun(count - written);
                    break;
                }
                if (ring.ReadError == null && _next != null && Commit?.Invoke(old.Path, _next.Path) == true)
                {
                    var started = _next;
                    _current = started;
                    _next = null;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        old.Dispose();
                        if (started != _current) return;
                        Watch(started);
                        Advanced?.Invoke(started);
                    });
                    continue;
                }
                _ended = true;
                if (_asio || ring.ReadError != null)
                    ThreadPool.QueueUserWorkItem(_ => { if (old == _current) End?.Invoke(ring.ReadError); });
            }
            if (_ended && !_asio) return written;
            buffer.AsSpan(offset + written, count - written).Fill(WaveFormat.BitsPerSample == 8 ? (byte)128 : (byte)0);
            return count;
        }
    }

    public void Dispose()
    {
        BufferedTrack current, pending;
        lock (_swap)
        {
            if (_disposed) return;
            _disposed = true;
            current = _current;
            pending = _next;
            _next = null;
        }
        pending?.Dispose();
        current?.Dispose();
    }
}
