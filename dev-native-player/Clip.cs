// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using Phonograph.Audio.Dsd;

namespace Phonograph.NativeProbe;

// Read at most twelve seconds before touching the ASIO driver. No I/O, DoP
// framing, gain, decoding, allocation or interleaving on the realtime thread.
internal sealed class Clip
{
    public const int Seconds = 12;
    public readonly int Rate;
    public readonly byte[] Left, Right;
    public int Order { get; private set; }
    public readonly long ValidBits;
    public byte Silence => Order == 32 ? (byte)0x96 : DsdBlocks.SilenceMsb;
    public double Duration => (double)ValidBits / Rate;
    public static DsfHeader Inspect(string path)
    {
        using var file = File.OpenRead(path);
        var h = new DsdBlocks(file).Header;
        Validate(h);
        return h;
    }

    private static void Validate(DsfHeader h)
    {
        if (h.Channels != 2 || h.ChannelType != 2 || h.SampleRate is not (2822400 or 5644800 or 11289600 or 22579200))
            throw new NotSupportedException("验证版只支持双声道 DSD64 至 DSD512 的 DSF 和未压缩 DFF。");
    }

    internal Clip(Stream input, int second, int order = 33)
    {
        if (order is not (32 or 33) || second < 0) throw new ArgumentException();
        var blocks = new DsdBlocks(input);
        var h = blocks.Header;
        Validate(h);
        Rate = h.SampleRate;
        Order = order;
        long start = (long)second * Rate;
        if (start >= h.SampleCount) throw new ArgumentOutOfRangeException(nameof(second));
        ValidBits = Math.Min(h.SampleCount - start, Seconds * Rate);
        int length = checked((int)((ValidBits + 7) / 8));
        Left = new byte[length];
        Right = new byte[length];
        long offset = start / 8;
        Span<byte> buffer = stackalloc byte[8192];
        for (int written = 0; written < length;)
        {
            int first = (int)(offset % 4096);
            int count = Math.Min(4096 - first, length - written);
            blocks.Read(offset / 4096, buffer);
            for (int ch = 0; ch < 2; ch++)
            {
                var src = buffer.Slice(ch * 4096 + first, count);
                var dst = (ch == 0 ? Left : Right).AsSpan(written, count);
                if (h.BitsPerSample == 8) src.CopyTo(dst);
                else for (int i = 0; i < count; i++) dst[i] = DsfHeader.ToMsb(src[i], 1);
            }
            written += count;
            offset += count;
        }

        // Only the missing low bits are silence. Reverse after correcting
        // a short final byte, so valid samples stay in chronological order.
        int tail = (int)(ValidBits % 8);
        foreach (byte[] data in new[] { Left, Right })
        {
            if (tail != 0)
            {
                int mask = (1 << (8-tail)) - 1;
                data[^1] = (byte)((data[^1] & ~mask) | (DsdBlocks.SilenceMsb & mask));
            }
            if (order == 32) Reverse(data);
        }
    }

    private static void Reverse(byte[] data)
    {
        for (int i = 0; i < data.Length; i++) data[i] = DsfHeader.ToMsb(data[i], 1);
    }

    internal void MatchOrder(int target)
    {
        if (target == Order) return;
        if (target is not (32 or 33)) throw new NotSupportedException();
        Reverse(Left);
        Reverse(Right);
        Order = target;
    }
}

internal sealed partial class NativeSession
{
    public Render Stream { get; private set; }
    internal void Prepare(Clip clip) => Prepare(clip.Rate, type =>
    {
        clip.MatchOrder(type);
        return Stream = new Render(clip);
    });
}

internal sealed class Render : INativeFeed
{
    private readonly Clip _clip;
    private int _lead, _tail, _offset, _muted;
    public volatile bool Paused;
    public volatile bool Finished;
    public int Offset => Volatile.Read(ref _offset);
    public bool Muted => Volatile.Read(ref _muted) != 0;
    public void Mute() => Interlocked.Exchange(ref _muted, 1);

    public Render(Clip clip)
    {
        _clip = clip;
        _lead = _tail = clip.Rate / 8 / 4;
    }

    public void Fill(Span<byte> left, Span<byte> right)
    {
        left.Fill(_clip.Silence);
        right.Fill(_clip.Silence);
        if (Muted || Paused || Finished || left.Length != right.Length) return;
        int skip = Math.Min(left.Length, _lead);
        _lead -= skip;
        int take = Math.Min(left.Length - skip, _clip.Left.Length - _offset);
        if (take > 0)
        {
            _clip.Left.AsSpan(_offset, take).CopyTo(left[skip..]);
            _clip.Right.AsSpan(_offset, take).CopyTo(right[skip..]);
            _offset += take;
        }
        if (_offset == _clip.Left.Length)
        {
            _tail -= left.Length - skip - take;
            if (_tail <= 0) Finished = true;
        }
    }
}
