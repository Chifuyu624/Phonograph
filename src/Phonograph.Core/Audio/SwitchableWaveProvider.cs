// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using NAudio.Wave;

namespace Phonograph.Audio
{
    /// <summary>
    /// 可切换音源的中继层。存在的唯一目的是**规避 NAudio 2.x 的 ASIO dispose 竞态**。
    ///
    /// 问题背景（实测 + 官方文档确认）：
    ///   NAudio 2.x 的 <c>AsioOut.Dispose()</c> **不会等待在途的 buffer-switch 回调结束**
    ///   就释放 COM 驱动。于是"停止 → 释放 → 立刻新建"这个动作会让音频线程撞上已释放的
    ///   对象，抛 <c>NullReferenceException</c>，而且崩在音频回调线程上，
    ///   应用层 try/catch 抓不到（进程直接挂）。
    ///
    ///   NAudio 3 的 AsioDevice 修了这一点（官方迁移文档把它列为 "Phase 0 audit findings"），
    ///   但 NAudio 3.1.0 要求 .NET 9，本项目在 .NET 8 上，无法升级。
    ///
    /// 解法：**ASIO 驱动实例一旦建立就不再销毁**。
    ///   把解码器变化收敛到这个中继层 —— ASIO 侧始终读同一个 provider 对象，
    ///   换歌只是替换内部的音源，驱动完全不知情，自然也不需要在途回调配合。
    ///
    /// 行为：
    ///   · 没有音源，或音源已读完 → 输出**静音**（而不是让 ASIO 回调拿到 null）
    ///   · 格式必须与驱动协商好的格式一致；不一致的会在外部先转换好再交进来
    /// </summary>
    public sealed class SwitchableWaveProvider : IWaveProvider
    {
        private readonly object _gate = new object();
        private IWaveProvider _source;
        private readonly WaveFormat _format;
        private readonly byte[] _silence;

        /// <summary>当前音源读完（或被清空）时触发，供引擎推进到下一首。</summary>
        public event EventHandler SourceEnded;

        private bool _endNotified;

        public SwitchableWaveProvider(WaveFormat format)
        {
            _format = format ?? throw new ArgumentNullException(nameof(format));
            // 预分配一小块静音缓冲，避免每次回调都分配
            int bytes = Math.Max(format.BlockAlign, format.AverageBytesPerSecond / 10);
            bytes -= bytes % format.BlockAlign;
            if (bytes <= 0) bytes = format.BlockAlign;
            _silence = new byte[bytes];
        }

        public WaveFormat WaveFormat => _format;

        /// <summary>当前是否有音源。</summary>
        public bool HasSource
        {
            get { lock (_gate) return _source != null; }
        }

        /// <summary>
        /// 换音源。传 null 表示静音（停止播放但保持驱动存活）。
        /// 调用是线程安全的：读回调可能正在另一个线程上跑。
        /// </summary>
        public void SetSource(IWaveProvider source)
        {
            lock (_gate)
            {
                _source = source;
                _endNotified = false;
            }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            IWaveProvider src;
            lock (_gate) src = _source;

            // 没有音源 → 给静音，并且不能让 ASIO 回调拿到 0 字节
            // （0 字节会让某些驱动进入异常状态）
            if (src == null) return FillSilence(buffer, offset, count);

            int read;
            try
            {
                read = src.Read(buffer, offset, count);
            }
            catch
            {
                // 音源读取异常不能让音频线程崩掉 —— 退化为静音
                read = 0;
            }

            if (read < count)
            {
                // 剩余部分补静音，保证每次都给满
                for (int i = offset + read; i < offset + count; i++) buffer[i] = 0;
                read = count;
            }

            if (read == 0 || (!HasMoreData(src) && !_endNotified))
            {
                _endNotified = true;
                var h = SourceEnded;
                if (h != null) { try { h(this, EventArgs.Empty); } catch { } }
            }
            return read;
        }

        /// <summary>
        /// 判断音源是否还有数据。优先用 WaveStream 的 Position/Length，
        /// 拿不到就认为"还有"（宁可多读一次，也不要误判结束）。
        /// </summary>
        private static bool HasMoreData(IWaveProvider src)
        {
            var ws = src as WaveStream;
            if (ws != null)
            {
                try { return ws.Position < ws.Length; }
                catch { return true; }
            }
            return true;
        }

        private int FillSilence(byte[] buffer, int offset, int count)
        {
            int written = 0;
            while (written < count)
            {
                int n = Math.Min(_silence.Length, count - written);
                Buffer.BlockCopy(_silence, 0, buffer, offset + written, n);
                written += n;
            }
            return written;
        }
    }
}
