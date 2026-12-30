// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Threading;
using Phonograph.NativeProbe;

namespace Phonograph.Audio.Dsd;

// The producer packs (L0 L1 R0 R1) MSB-first. ASIO takes two separate
// planes of bytes. Handle the conversion here without a PCM/DoP intermediary.
internal sealed class NativeDsdFeed : INativeFeed
{
    private readonly AsioRingBuffer _ring;
    private readonly byte[] _scratch = new byte[32768];
    private readonly bool _reverse;
    private readonly byte _silence;
    private int _lead, _tail;
    private volatile bool _muted;
    internal volatile bool Paused, Finished;
    internal bool Muted => _muted;
    internal volatile int LastCallback = Environment.TickCount;
    private readonly object _activeRead = new();

    internal NativeDsdFeed(BufferedTrack track, int type, bool paused, bool prime)
    {
        if (track.Reader is not DsfPayloadReader || type is not (32 or 33) ||
            track.Spec.DsdRate != track.Ring.WaveFormat.SampleRate * 16)
            throw new InvalidOperationException("Native DSD 数据格式不匹配");
        _ring = track.Ring;
        _reverse = type == 32;
        _silence = _reverse ? (byte)0x96 : DsdBlocks.SilenceMsb;
        _tail = track.Spec.DsdRate / 32;
        _lead = prime ? _tail : 0;
        Paused = paused;
    }

    public void Mute() => _muted = true;

    // Wait outside the callback for the old read to leave the ring before
    // closing its producer event. A late callback always returns silence.
    internal void Retire()
    {
        Mute();
        lock (_activeRead) { }
    }

    public void Fill(Span<byte> left, Span<byte> right)
    {
        LastCallback = Environment.TickCount;
        left.Fill(_silence);
        right.Fill(_silence);
        if (Paused || Finished || _muted) return;
        lock (_activeRead)
        {
            if (_muted || Paused) return;
            int offset = Math.Min(left.Length, _lead);
            _lead -= offset;
            while (offset < left.Length)
            {
                int count = Math.Min(_scratch.Length, (left.Length - offset) * 2);
                int got = _ring.ReadAvailable(_scratch, 0, count);
                for (int i = 0; i < got; i += 4, offset += 2)
                {
                    left[offset] = Order(_scratch[i]);
                    left[offset+1] = Order(_scratch[i+1]);
                    right[offset] = Order(_scratch[i+2]);
                    right[offset+1] = Order(_scratch[i+3]);
                }
                if (got == count) continue;
                if (_ring.Exhausted && _ring.BufferedBytes == 0)
                {
                    _tail -= left.Length - offset;
                    if (_tail <= 0) Finished = true;
                }
                else _ring.RecordUnderrun((left.Length - offset) * 2);
                break;
            }
            if (_muted)
            {
                left.Fill(_silence);
                right.Fill(_silence);
            }
        }
    }

    private byte Order(byte b) => _reverse ? DsfHeader.ToMsb(b, 1) : b;
}
