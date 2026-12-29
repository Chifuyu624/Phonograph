// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using NAudio.Wave;

namespace Phonograph.Audio.Dsd
{
    /// <summary>
    /// 将 DSF 或非压缩 DFF 转为 PCM 波形流。DsdBlocks 将两种布局统一为分声道块。
    ///
    /// 数据布局（DSF 规范，已用真实文件验证）：
    ///   data 区以「块」为单位，每块内按声道顺序排列：
    ///     [L 声道 BlockSizePerChannel 字节][R 声道 BlockSizePerChannel 字节][L][R]...
    ///   每个字节内的 8 个 DSD 采样按文件头的位序标志解包。
    ///
    /// 位极性：DSD 里 1 = 脉冲正、0 = 脉冲负。若极性相反，输出波形会整体反相，
    /// 听感上通常难以察觉，但会导致与其他音源相位不一致，所以这里显式声明并测试。
    /// </summary>
    public sealed class DsfPcmReader : WaveStream
    {
        /// <summary>DSD 位到振幅的映射：bit=1 → +1.0。此假设由 DsdSelfTest 的合成信号验证。</summary>
        public const double HighBitValue = 1.0;
        public const double LowBitValue = -1.0;

        private readonly Stream _stream;
        private readonly DsdBlocks _blocks;
        private readonly DsfHeader _header;
        private readonly WaveFormat _waveFormat;
        private readonly DsdDecimator[] _decimators;      // 每声道一个
        private readonly double[][] _bitBuffers;          // 每声道的解包缓冲
        private readonly float[][] _pcmBuffers;           // 每声道的抽取输出
        private readonly byte[] _blockBuffer;
        private readonly int _bytesPerChannelPerBlock;
        private readonly long _blockCount;
        private readonly long _totalFrames;

        private float[] _interleaved;                     // 交织后的待读数据
        private int _interleavedCount;                     // 有效样本数（已交织）
        private int _interleavedRead;                      // 已读走多少
        private long _framesRead;                          // 已输出帧数
        private long _currentBlock;                        // 下一个要读的块号
        private int _discardFrames;
        private bool _disposed;

        /// <summary>DSD 原始规格。</summary>
        public DsfHeader Header => _header;

        /// <summary>DSD 原始采样率（如 5644800）。</summary>
        public int DsdSampleRate => _header.SampleRate;

        public DsfPcmReader(string path, int outputRate = 176400)
            : this(File.OpenRead(path), outputRate, ownsStream: true)
        {
        }

        public DsfPcmReader(Stream stream, int outputRate = 176400, bool ownsStream = false)
        {
            _stream = stream;
            _ownsStream = ownsStream;
            try
            {
                _blocks = new DsdBlocks(stream);
                _header = _blocks.Header;

                _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(outputRate, _header.Channels);

                _bytesPerChannelPerBlock = _header.BlockSizePerChannel;
                int bytesPerBlock = _bytesPerChannelPerBlock * _header.Channels;

                // 每声道每块可解出的 DSD 采样数（bit 数）
                int bitsPerChannelPerBlock = _bytesPerChannelPerBlock * 8;

                // 完整块数量（最后一块可能不满，但 DSF 通常按块对齐）
                _blockCount = 1 + (_header.SampleCount - 1) / bitsPerChannelPerBlock;

                _decimators = new DsdDecimator[_header.Channels];
                _bitBuffers = new double[_header.Channels][];
                _pcmBuffers = new float[_header.Channels][];
                for (int ch = 0; ch < _header.Channels; ch++)
                {
                    _decimators[ch] = new DsdDecimator(_header.SampleRate, outputRate);
                    _bitBuffers[ch] = new double[bitsPerChannelPerBlock];
                    _pcmBuffers[ch] = new float[bitsPerChannelPerBlock];   // 抽取后一定更少，够用
                }

                _blockBuffer = new byte[bytesPerBlock];
                _interleaved = new float[bitsPerChannelPerBlock * _header.Channels];
                _interleavedCount = 0;
                _interleavedRead = 0;

                // 总帧数：采样数按抽取比换算（用实际抽取比，避免与头信息不一致）
                int ratio = _header.SampleRate / outputRate;
                _totalFrames = _header.SampleCount / ratio;

                SeekToFrame(0);
            }
            catch
            {
                if (ownsStream) stream.Dispose();
                throw;
            }
        }

        private readonly bool _ownsStream;

        public override WaveFormat WaveFormat => _waveFormat;

        public override long Length => _totalFrames * _waveFormat.BlockAlign;

        public override long Position
        {
            get => _framesRead * _waveFormat.BlockAlign;
            set => SeekToFrame(value / _waveFormat.BlockAlign);
        }

        public override TimeSpan TotalTime =>
            TimeSpan.FromSeconds((double)_totalFrames / _waveFormat.SampleRate);

        public override TimeSpan CurrentTime
        {
            get => TimeSpan.FromSeconds((double)_framesRead / _waveFormat.SampleRate);
            set => SeekToFrame((long)Math.Round(value.TotalSeconds * _waveFormat.SampleRate));
        }

        private void SeekToFrame(long frame)
        {
            if (frame < 0) frame = 0;
            if (frame > _totalFrames) frame = _totalFrames;

            int ratio = _header.SampleRate / _waveFormat.SampleRate;
            int bitsPerChannelPerBlock = _bytesPerChannelPerBlock * 8;
            // Start early enough to rebuild both filters, including at a block boundary.
            int delay = _decimators[0].DelayFrames;
            long block = Math.Max(0, frame - delay - 1) * ratio / bitsPerChannelPerBlock;
            _discardFrames = checked((int)(frame - block * bitsPerChannelPerBlock / ratio + delay));

            _currentBlock = block;

            // 关键：必须清空抽取器历史，否则 seek 后前几百个采样会带旧数据（爆音）
            for (int ch = 0; ch < _decimators.Length; ch++) _decimators[ch].Reset();

            _interleavedCount = 0;
            _interleavedRead = 0;
            _framesRead = frame;

        }

        private bool FillNextBlock()
        {
            // Drain the filter beyond the last real sample using zero amplitude.
            // Reading the file's zero bits here would inject full-scale negative DC.
            if (_currentBlock < _blockCount) _blocks.Read(_currentBlock, _blockBuffer);
            int channels = _header.Channels;
            int perCh = _bytesPerChannelPerBlock;
            int bits = perCh * 8;
            int valid = (int)Math.Clamp(_header.SampleCount - _currentBlock * bits, 0, bits);

            int produced = -1;
            for (int ch = 0; ch < channels; ch++)
            {
                int offset = ch * perCh;
                double[] bitsBuf = _bitBuffers[ch];
                for (int b = 0; b < (valid + 7) / 8; b++)
                {
                    byte v = DsfHeader.ToMsb(_blockBuffer[offset + b], _header.BitsPerSample);
                    int idx = b * 8;
                    // MSB first
                    bitsBuf[idx + 0] = (v & 0x80) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 1] = (v & 0x40) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 2] = (v & 0x20) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 3] = (v & 0x10) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 4] = (v & 0x08) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 5] = (v & 0x04) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 6] = (v & 0x02) != 0 ? HighBitValue : LowBitValue;
                    bitsBuf[idx + 7] = (v & 0x01) != 0 ? HighBitValue : LowBitValue;
                }

                if (valid < bits) Array.Clear(bitsBuf, valid, bits - valid);
                int n = _decimators[ch].Process(bitsBuf, bits, _pcmBuffers[ch]);
                if (produced < 0) produced = n;
            }

            if (produced <= 0)
            {
                _interleavedCount = 0;
                _interleavedRead = 0;
                _currentBlock++;
                return false;
            }

            // 交织
            int frames = produced;
            int total = frames * channels;
            if (_interleaved.Length < total) _interleaved = new float[total];
            for (int f = 0; f < frames; f++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    _interleaved[f * channels + ch] = _pcmBuffers[ch][f];
                }
            }

            _interleavedCount = total;
            int skip = Math.Min(frames, _discardFrames);
            _interleavedRead = skip * channels;
            _discardFrames -= skip;
            _currentBlock++;
            return true;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DsfPcmReader));

            // File padding is 0x00, which would become full-scale negative DC.
            count = (int)Math.Min(count, Length - Position);
            count -= count % _waveFormat.BlockAlign;
            int bytesWritten = 0;
            while (bytesWritten < count)
            {
                while (_interleavedRead >= _interleavedCount)
                {
                    if (!FillNextBlock()) throw new InvalidDataException("DSD 转换未产生音频帧");
                }

                int availableFloats = _interleavedCount - _interleavedRead;
                int wantFloats = (count - bytesWritten) / 4;
                int takeFloats = Math.Min(availableFloats, wantFloats);
                if (takeFloats <= 0) break;

                Buffer.BlockCopy(_interleaved, _interleavedRead * 4, buffer, offset + bytesWritten, takeFloats * 4);
                _interleavedRead += takeFloats;
                bytesWritten += takeFloats * 4;
            }

            _framesRead += bytesWritten / _waveFormat.BlockAlign;
            return bytesWritten;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing && _ownsStream)
                {
                    try { _stream.Dispose(); } catch { }
                }
            }
            base.Dispose(disposing);
        }
    }
}
