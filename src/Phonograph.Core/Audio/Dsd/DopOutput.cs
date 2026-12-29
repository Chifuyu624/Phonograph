// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Threading;
using NAudio.Wave;

namespace Phonograph.Audio.Dsd;

// DoP 1.1. Markers belong to the outgoing clock, including startup, underruns
// and drain. Never run the payload through BufferedOutput's PCM zero filler.
internal sealed class DopOutput : IWaveProvider
{
    internal const byte Silence = DsdBlocks.SilenceMsb;
    private readonly byte[] _payload = new byte[4096 * 4];
    private readonly BufferedOutput _source;
    private readonly bool _asio;
    private int _lead, _tail;
    private int _restart;
    private bool _ended;
    private byte _marker = 0x05;
    public volatile bool Muted;
    public WaveFormat WaveFormat { get; }

    internal DopOutput(BufferedOutput source, PcmFormat target, bool asio)
    {
        if (source.Current.Reader is not DsfPayloadReader ||
            source.WaveFormat.SampleRate != target.Format.SampleRate || target.Format.Channels != 2 ||
            target.Float || target.Valid < 24)
            throw new NotSupportedException("DoP 需要匹配的 24 或 32 位双声道整数输出");
        _source = source;
        _asio = asio;
        WaveFormat = target.Format;
        _lead = _tail = WaveFormat.SampleRate / 10;
    }

    public void PrepareResume() => Interlocked.Exchange(ref _restart, 1);

    public int Read(byte[] buffer, int offset, int count)
    {
        if (Interlocked.Exchange(ref _restart, 0) != 0) _lead = WaveFormat.SampleRate / 10;
        int stride = WaveFormat.BlockAlign;
        int written = 0;
        var ring = _source.Current.Ring;
        while (count - written >= stride)
        {
            int frames = Math.Min(_payload.Length / 4, (count - written) / stride);
            if (_ended && !_asio) break;
            int got = 0;
            if (_lead > 0)
            {
                frames = Math.Min(frames, _lead);
                _lead -= frames;
            }
            else if (!_ended)
            {
                got = ring.ReadAvailable(_payload, 0, frames * 4);
                if (got < frames * 4)
                {
                    if (ring.Exhausted && ring.BufferedBytes == 0)
                    {
                        _tail -= frames - got / 4;
                        if (_tail <= 0)
                        {
                            _ended = true;
                            if (_asio || ring.ReadError != null)
                                ThreadPool.QueueUserWorkItem(_ => _source.End?.Invoke(ring.ReadError));
                        }
                    }
                    else ring.RecordUnderrun(frames * 4 - got);
                }
            }
            _payload.AsSpan(got, frames * 4 - got).Fill(Silence);
            int p = offset + written;
            for (int i = 0; i < frames * 4; i += 4)
            {
                for (int ch = 0; ch <= 2; ch += 2)
                {
                    if (stride == 8) buffer[p++] = 0;
                    buffer[p++] = _payload[i + ch + 1];
                    buffer[p++] = _payload[i + ch];
                    buffer[p++] = _marker;
                }
                _marker ^= 0xff;
            }
            written += frames * stride;
        }
        // Hard mute cancels transmission immediately while the engine reopens PCM.
        if (Muted) buffer.AsSpan(offset, written).Clear();
        return written;
    }
}
