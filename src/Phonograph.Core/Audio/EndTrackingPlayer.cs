// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using NAudio.Wave;

namespace Phonograph.Audio
{
    /// <summary>
    /// 给任意 <see cref="IWavePlayer"/> 套一层，把 <c>PlaybackStopped</c> **原样转发**并
    /// 补上两个关键信息：**这次停止是"播完了"还是"我们主动停的"**。
    ///
    /// ============================ 为什么需要它 ============================
    ///
    /// 【问题一：引擎原先根本不报告"一首放完了"】
    ///   WASAPI 与 ASIO 两条路径都把 <c>PlaybackStopped</c> 事件丢掉了，
    ///   于是**一首歌放完就没有下一首** —— 播放列表、循环、随机全都无从谈起。
    ///   （这是本轮做播放列表时发现的第一个拦路虎：不是"模式没做"，是"续播从来没有过"。）
    ///
    /// 【问题二：PlaybackStopped 分不清"自然结束"与"被 Stop() 打断"】
    ///   换歌、停止、切后端时我们也会 <c>Stop()</c>，它同样触发这个事件。
    ///   若不区分，换歌会立刻被当成"上一首放完了"→ 再触发一次续播 → **无限跳歌**。
    ///
    ///   所以这里显式记录"是不是我们主动停的"：
    ///     · <see cref="Stop"/> / <see cref="Pause"/> 主动调用 → 标记为主动
    ///     · 其余（NAudio 自己判定播放结束）→ 标记为自然结束
    ///
    /// 【为什么要包一层而不是直接订阅】
    ///   输出对象是**每次换歌都新建**的（引擎里 <c>output.Init(...)</c> 之后才 <c>_output = output</c>），
    ///   订阅点分散在 WASAPI / ASIO 两条路径、且有的在赋值之前就已经 <c>Play()</c> 了。
    ///   包一层能把"订阅"这件事收敛到一个地方，两条路径都不必各写一遍。
    /// </summary>
    public sealed class EndTrackingPlayer : IWavePlayer
    {
        private readonly IWavePlayer _inner;
        private volatile bool _stoppedByUs;

        /// <summary>自然播放结束时触发（主动 Stop/Pause 不触发）。</summary>
        public event EventHandler EndedNaturally;

        public EndTrackingPlayer(IWavePlayer inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _inner.PlaybackStopped += OnInnerStopped;
        }

        /// <summary>这次停止是不是我们自己调 Stop/Pause 造成的。</summary>
        public bool StoppedByUs { get { return _stoppedByUs; } }

        private void OnInnerStopped(object sender, StoppedEventArgs e)
        {
            // 主动停止：不报告为"播完了"
            if (_stoppedByUs) return;
            // 出错导致的停止也不当成自然结束（否则会在错误状态下继续跳歌）
            if (e != null && e.Exception != null) return;

            var h = EndedNaturally;
            if (h != null) { try { h(this, EventArgs.Empty); } catch { } }
        }

        // ---------------- IWavePlayer 转发 ----------------

        public PlaybackState PlaybackState { get { return _inner.PlaybackState; } }

        public float Volume
        {
            get { return _inner.Volume; }
            set { _inner.Volume = value; }
        }

        public WaveFormat OutputWaveFormat { get { return _inner.OutputWaveFormat; } }

        public void Init(IWaveProvider waveProvider) { _inner.Init(waveProvider); }

        public void Play()
        {
            _stoppedByUs = false;   // 重新开始播放，清掉上次的主动停止标记
            _inner.Play();
        }

        public void Pause()
        {
            _stoppedByUs = true;
            _inner.Pause();
        }

        public void Stop()
        {
            _stoppedByUs = true;
            _inner.Stop();
        }

        public event EventHandler<StoppedEventArgs> PlaybackStopped
        {
            // 对外的 PlaybackStopped 仍然转发（保留给需要它的调用方），
            // 但"是否自然结束"请用 EndedNaturally / StoppedByUs 判断。
            add { _inner.PlaybackStopped += value; }
            remove { _inner.PlaybackStopped -= value; }
        }

        public void Dispose()
        {
            // 先标记为主动停止，避免 Dispose 过程中的 Stop 被误报成"播完了"
            _stoppedByUs = true;
            try { _inner.PlaybackStopped -= OnInnerStopped; } catch { }
            _inner.Dispose();
        }
    }
}
