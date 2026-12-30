// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using NAudio.Wave;

namespace Phonograph.Audio.Dsd;

// Private staging format: two chronological MSB-first bytes per channel.
// Only DopOutput and NativeDsdFeed may consume this data. Never route it to PCM.
internal sealed class DsfPayloadReader : WaveStream
{
    private readonly Stream _file;
    private readonly DsdBlocks _blocks;
    private readonly DsfHeader _header;
    private readonly byte[] _block = new byte[8192];
    private long _loaded = -1, _frame;
    public override WaveFormat WaveFormat { get; }
    public override long Length { get; }
    public override TimeSpan TotalTime => TimeSpan.FromSeconds(_header.DurationSeconds);
    public override long Position
    {
        get => _frame * 4;
        set => _frame = Math.Clamp(value, 0, Length) / 4;
    }

    internal DsfPayloadReader(string path, int rate, TimeSpan start, bool native = false)
    {
        _file = File.OpenRead(path);
        try
        {
            _blocks = new DsdBlocks(_file);
            _header = _blocks.Header;
            if (_header.Channels != 2 || _header.ChannelType != 2 ||
                _header.SampleRate != rate * 16 ||
                (rate is not (176400 or 352800 or 705600) && !(native && rate == 1411200)))
                throw new NotSupportedException(native ? "Native DSD 需要双声道 DSD64 至 DSD512" : "DoP 需要双声道 DSD64、128 或 256");
            WaveFormat = new WaveFormat(rate, 16, 2);
            Length = ((_header.SampleCount + 15) / 16) * 4;
            Position = (long)Math.Round(start.TotalSeconds * rate) * 4;
        }
        catch { _file.Dispose(); throw; }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int frames = (int)Math.Min(count / 4, (Length - Position) / 4);
        int order = _header.BitsPerSample;
        for (int i = 0; i < frames; i++, _frame++)
        {
            long block = _frame / 2048;
            if (block != _loaded)
            {
                _blocks.Read(block, _block);
                _loaded = block;
            }
            int index = (int)(_frame % 2048) * 2;
            long remaining = _header.SampleCount - _frame * 16;
            for (int channel = 0; channel < 2; channel++, index += 4096)
            {
                byte first = DsfHeader.ToMsb(_block[index], order);
                byte second = DsfHeader.ToMsb(_block[index + 1], order);
                if (remaining < 16)
                {
                    // After bit-order conversion the earliest sample is bit 15.
                    // Preserve even a partial byte. Never transmit DSF block padding.
                    int missing = (1 << (16 - (int)remaining)) - 1;
                    int word = ((first << 8 | second) & ~missing) |
                        (DopOutput.Silence * 0x101 & missing);
                    first = (byte)(word >> 8);
                    second = (byte)word;
                }
                buffer[offset++] = first;
                buffer[offset++] = second;
            }
        }
        return frames * 4;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file.Dispose();
        base.Dispose(disposing);
    }
}
