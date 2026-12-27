// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Threading;
using NAudio.Wave;

namespace Phonograph.Audio
{
    /// <summary>
    /// ASIO 输出的中继层：**环形缓冲 + 单一线程填充 + 回调只做内存拷贝**。
    ///
    /// ============================ 为什么这样设计 ============================
    ///
    /// 【已解决·爆音根因：两个线程同时读音源】
    ///   原实现的 <c>Prime()</c> 会在**调用方线程**里直接调用 <c>_source.Read()</c>，
    ///   而同一时刻后台填充线程也在调用 <c>_source.Read()</c>。
    ///   音源通常是 <c>MediaFoundationResampler</c>（COM 组件）或 <c>FlacBox</c> 解码器，
    ///   **都不是线程安全的**。两个线程同时读，会把解码器的内部状态读坏：
    ///     · 之后 <c>Read()</c> 返回 0 或抛异常
    ///     · 旧版 PumpLoop 将解码异常当成曲终，现由 ReadError 单独报告。
    ///     · 于是填充线程事实上死掉，环形缓冲被抽干后再也不补
    ///
    ///   实测证据（本机 48kHz/32bit/2ch，回调 800 帧）：
    ///     · 保留 Prime() → 缓冲 300ms 抽干后恒为 0，162/180 次回调取不到数据
    ///     · 跳过 Prime() → 缓冲稳定在 736000/768000 字节，欠载 0 次
    ///   差别只在于"有没有第二个线程去读同一个音源"。
    ///
    ///   现在 <see cref="Prime"/> **自己不再读音源**，只等填充线程把缓冲填到目标水位。
    ///   **规矩：<c>_source.Read()</c> 只允许在 <see cref="PumpLoop"/> 这一个线程里出现。**
    ///
    /// 【失真根因二（本轮已修）：格式声明与实际数据位型不一致 —— 更隐蔽】
    ///   本类只做**字节搬运**，原样转存音源写出的字节。所以 <c>WaveFormat</c> 这个
    ///   "声明"必须与**实际装进去的位型**一致，否则下游（NAudio 的 <c>AsioOut</c>）
    ///   会按声明去理解数据。
    ///
    ///   旧代码传的是 <c>new WaveFormat(rate, 32, ch)</c>（声明 **32bit PCM 整数**），
    ///   而音源是 <c>SampleToWaveProvider</c>（**float32**）。后果：
    ///     · NAudio 按"声明"选了**直通**转换器（PCM→PCM，不做任何转换）
    ///     · 于是 float 位型被**原封不动当 int32** 送给驱动
    ///     · 每个样本幅度被彻底改变，听感是**持续失真、发毛**（不是咔哒声）
    ///
    ///   实测证据（1kHz 正弦，幅度 0.25，96kHz，ASIO，AsioOut 实际读到的值）：
    ///     · 声明 PCM + 数据 float → 0.47284 / 0.47674 / 0.47875（应为 0.016/0.033/0.049）
    ///     · 声明与数据都是 int32 → 0.01635 / 0.03263 / 0.04877（完全正确）
    ///   验算：0.01635 的 float 位型 = 整数 1048765424，除以 2^31 = 0.4883，与实测吻合。
    ///
    ///   **现在中继层一律用 IEEE float**（<see cref="WaveFormat.CreateIeeeFloatWaveFormat"/>），
    ///   数据与声明一致，NAudio 会正确选择 Float→Int 转换再交给驱动。
    ///
    ///   教训：**"够不够"与"对不对"是两个独立维度。** 欠载计数器只能证明前者；
    ///   位型错了它一样是 0，所以永远查不出来。
    ///
    /// 【为什么不在音频回调线程上解码】
    ///   NAudio 的 <c>AsioOut</c> 在**音频回调线程**上同步调用 <c>IWaveProvider.Read()</c>。
    ///   若 provider 直接是解码器，FLAC 解码 + 重采样就跑在实时音频线程上 ——
    ///   一旦某次回调没按时填满缓冲，驱动就欠载（underrun），听感是**持续爆音**。
    ///   ASIO 的缓冲很浅（本机 800 帧 ≈ 16.7ms @48k），对供给延迟极度敏感；
    ///   WASAPI 之所以没暴露这个问题，只是因为它自带系统缓冲、容错更高。
    ///
    /// 【为什么换歌不清空缓冲】
    ///   清空会在切换瞬间产生静音（咔哒）；让旧数据自然播完、新数据接上更平滑。
    ///   只有采样率变化时才必须清空 —— 否则残留的旧采样率数据会被按新采样率播放，
    ///   表现为音调错乱 + 爆音。
    /// </summary>
    public sealed class AsioRingBuffer : IWaveProvider, IDisposable
    {
        private readonly WaveFormat _format;
        private readonly byte[] _ring;
        private readonly object _gate = new object();

        private int _readPos;
        private int _writePos;
        private int _count;

        /// <summary>当前音源。**只能由填充线程读取**（见类注释）。</summary>
        private IWaveProvider _source;
        // Separate from the callback lock. Retire a reader only once its last Read returns.
        private readonly object _sourceGate = new object();
        private long _sourceDelivered;
        public long SourceDelivered { get { lock (_gate) return _sourceDelivered; } }
        private readonly Thread _pump;
        private volatile bool _running;
        private readonly ManualResetEventSlim _dataAvailable = new ManualResetEventSlim(false);

        /// <summary>
        /// 欠载次数：音频回调**没有拿满**请求字节数的次数。
        ///
        /// 注意这里的判据是"没拿满"，不是"拿到 0"。
        /// 旧实现只在拿到 0 字节时才 +1，于是"每次只差一点、但一直在补静音"
        /// 这种**持续爆音**在界面上显示为"欠载 0 次"，把排查方向错误地引向了驱动/时钟。
        /// </summary>
        public long UnderrunCount;

        /// <summary>真正交付出去的音频字节数（诊断用）。</summary>
        public volatile float Gain = 1f;
        public long BytesDelivered;

        /// <summary>因供给不足而补进去的静音字节数（诊断用）。这是爆音的直接度量。</summary>
        public long BytesPadded;

        /// <summary>已填充总字节数（诊断用）。</summary>
        public long BytesPumped;

        /// <summary>因换歌被丢弃的残留字节数（诊断用）。非 0 说明发生过采样率切换。</summary>
        public long BytesDropped;

        /// <summary>填充线程连续读到 0 字节的次数。持续增长 = 音源已结束或已损坏。</summary>
        public long ZeroReads;

        /// <summary>音源读完时触发（供引擎推进到下一首）。</summary>
        public event EventHandler SourceEnded;

        /// <summary>
        /// 设置"音源读完"的处理委托（**单槽**，重复设置即覆盖）。
        ///
        /// 为什么用单槽而不是 event：中继层实例在采样率变化时会重建，
        /// 而订阅方（引擎）是同一个。用 event 容易在重建时叠加订阅导致重复续播，
        /// 单槽能保证"一个中继层只有一个续播处理"。
        /// </summary>
        public void SetEndHandler(Action handler)
        {
            _endHandler = handler;
        }

        private Action _endHandler;

        private bool _endNotified;
        private volatile bool _exhausted;
        public bool Exhausted => _exhausted;
        public Exception ReadError { get; private set; }
        internal Action BufferedToEnd;

        /// <summary>缓冲深度（秒）。2 秒足以吸收解码抖动与系统卡顿。</summary>
        private const double BufferSeconds = 2.0;

        /// <summary>单次搬运的块大小（秒）。0.1 秒 = 100ms。</summary>
        private const double ChunkSeconds = 0.1;

        /// <summary>
        /// 构造中继层。
        ///
        /// **格式固定为 IEEE float**，与音源（解码器 / 重采样器 / SampleToWaveProvider）
        /// 的输出位型一致。见类注释里"根因二"：中继层只做字节搬运，
        /// 声明必须与数据一致，否则 NAudio 会直通、把 float 位型当 int32 送给驱动。
        /// </summary>
        public AsioRingBuffer(int sampleRate, int channels)
            : this(WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels))
        {
        }

        public AsioRingBuffer(WaveFormat format)
        {
            _format = format ?? throw new ArgumentNullException(nameof(format));

            int bytes = (int)(format.AverageBytesPerSecond * BufferSeconds);
            bytes -= bytes % format.BlockAlign;
            if (bytes < format.AverageBytesPerSecond / 4) bytes = format.AverageBytesPerSecond / 4;
            _ring = new byte[bytes];

            _running = true;
            _pump = new Thread(PumpLoop)
            {
                IsBackground = true,
                Name = "AsioFill",
                Priority = ThreadPriority.AboveNormal,
            };
            _pump.Start();
        }

        public WaveFormat WaveFormat => _format;

        /// <summary>该中继层的采样率（= 驱动协商的采样率）。</summary>
        public int LockedRate => _format.SampleRate;

        /// <summary>缓冲里当前可读字节数。</summary>
        public int BufferedBytes { get { lock (_gate) return _count; } }

        /// <summary>
        /// 换音源。
        ///
        /// clearBuffer 的语义很关键：
        ///   · **同一采样率换歌** → false（不清空）。清空会在切换瞬间产生静音（咔哒）；
        ///     让旧数据自然播完、新数据接上更平滑。
        ///   · **采样率变了** → true（必须清空）。否则残留的旧采样率数据会被
        ///     按新采样率播放 —— 音调错乱 + 爆音。
        /// </summary>
        public void SetSource(IWaveProvider source, bool clearBuffer, byte[] prefix = null, int prefixLength = 0)
        {
            lock (_sourceGate)
            lock (_gate)
            {
                if (clearBuffer && _count > 0)
                {
                    BytesDropped += _count;
                    _count = 0;
                    _readPos = 0;
                    _writePos = 0;
                }
                if (prefixLength > 0)
                {
                    Buffer.BlockCopy(prefix, 0, _ring, 0, prefixLength);
                    _readPos = 0;
                    _writePos = prefixLength;
                    _count = prefixLength;
                    Interlocked.Add(ref BytesPumped, prefixLength);
                }
                _source = source;
                ReadError = null;
                _exhausted = false;
                _sourceDelivered = 0;
                _endNotified = false;
            }
            _dataAvailable.Set();
        }

        /// <summary>兼容旧签名：默认不清空（同采样率换歌的场景）。</summary>
        public void SetSource(IWaveProvider source) => SetSource(source, false);

        /// <summary>
        /// **丢弃缓冲里已有的数据，但不换音源。**
        ///
        /// 专用于 **seek（拖动进度条）**：
        ///   缓冲里有约 2 秒尚未播出的旧音频。用户拖到新位置后，
        ///   若不丢弃，输出会**继续把旧位置的数据播完**（最多 2 秒）才跳到新位置 ——
        ///   听感就是"拖了没反应、还按原先的位置播"，非常反直觉
        ///   （用户实际反馈过这个问题；WASAPI 因为缓冲浅所以不明显）。
        ///
        /// 与 <see cref="SetSource"/> 的区别：那个会同时换音源；
        /// 这里音源不变（同一个 reader 已 seek 到新位置），只是把**已缓冲的旧数据**扔掉。
        ///
        /// 注意：**换歌时不要用这个**。换歌有意保留旧数据以衔接平滑（见 SetSource 注释）。
        /// </summary>
        public void Flush()
        {
            lock (_gate)
            {
                if (_count > 0)
                {
                    BytesDropped += _count;
                    _count = 0;
                    _readPos = 0;
                    _writePos = 0;
                }
            }
            // 唤醒填充线程，让它立刻开始灌新位置的数据
            _dataAvailable.Set();
        }

        /// <summary>
        /// 预填缓冲：等到填充线程把缓冲填到至少 targetMs 毫秒，最多等 timeoutMs。
        ///
        /// **这个方法绝对不读音源。** 早期版本在这里直接读 <c>_source.Read()</c>，
        /// 与后台填充线程并发访问同一个解码器，把解码器读坏 → 填充线程死掉 →
        /// 缓冲抽干 → 持续爆音。详见类注释里的实测对比。
        ///
        /// 返回是否真的达到了目标水位。返回 false 说明填充线程供不上，
        /// 调用方（以及界面）应当据此告警，而不是静默继续。
        /// </summary>
        public bool Prime(int targetMs = 250, int timeoutMs = 1500)
        {
            int targetBytes = _format.AverageBytesPerSecond * targetMs / 1000;
            targetBytes -= targetBytes % _format.BlockAlign;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (_running)
            {
                if (BufferedBytes >= targetBytes || Exhausted) return ReadError == null;
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(5);
            }
            return false;
        }

        /// <summary>兼容旧签名。</summary>
        public bool Prime() => Prime(250, 1500);

        // ---------- 消费者：ASIO 音频线程调用 ----------

        public int Read(byte[] buffer, int offset, int count)
        {
            int got = ReadAvailable(buffer, offset, count);
            if (got < count)
            {
                Array.Clear(buffer, offset + got, count - got);
                if (!Exhausted) RecordUnderrun(count - got);
            }
            return count;
        }

        internal void RecordUnderrun(int bytes)
        {
            Interlocked.Increment(ref UnderrunCount);
            Interlocked.Add(ref BytesPadded, bytes);
        }

        internal int ReadAvailable(byte[] buffer, int offset, int count)
        {
            int got;
            lock (_gate)
            {
                got = Math.Min(count, _count);
                if (got > 0)
                {
                    got -= got % _format.BlockAlign;   // 只给整帧，避免半帧错位
                    int first = Math.Min(got, _ring.Length - _readPos);
                    Buffer.BlockCopy(_ring, _readPos, buffer, offset, first);
                    if (first < got)
                    {
                        Buffer.BlockCopy(_ring, 0, buffer, offset + first, got - first);
                    }
                    _readPos = (_readPos + got) % _ring.Length;
                    _count -= got;
                    _sourceDelivered += got;
                }
            }

            float gain = Gain;
            if (gain != 1f && _format.Encoding == WaveFormatEncoding.IeeeFloat)
            {
                var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, got));
                for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
            }
            Interlocked.Add(ref BytesDelivered, got);
            _dataAvailable.Set();
            return got;
        }

        // ---------- 生产者：**唯一**允许读音源的线程 ----------

        private void PumpLoop()
        {
            int tmpLen = Math.Max(_format.AverageBytesPerSecond / 10, 4096);
            tmpLen -= tmpLen % _format.BlockAlign;
            var tmp = new byte[tmpLen];



            while (_running)
            {
                IWaveProvider src;
                lock (_gate) src = _source;

                if (src == null)
                {
                    _dataAvailable.Wait(20);
                    _dataAvailable.Reset();
                    continue;
                }


                if (_exhausted)
                {
                    bool notify = false;
                    lock (_gate)
                    {
                        if (_source == src && _count == 0 && !_endNotified && ReadError == null)
                        { _endNotified = true; notify = true; }
                    }
                    if (notify)
                    {
                        SourceEnded?.Invoke(this, EventArgs.Empty);
                        _endHandler?.Invoke();
                    }
                    _dataAvailable.Wait(20);
                    _dataAvailable.Reset();
                    continue;
                }
                int free;
                lock (_gate) free = _ring.Length - _count;

                if (free < tmp.Length)
                {
                    // 缓冲快满了：等消费者取走一些再填
                    _dataAvailable.Wait(10);
                    _dataAvailable.Reset();
                    continue;
                }

                int want = Math.Min(tmp.Length, free);
                want -= want % _format.BlockAlign;

                int read;
                lock (_sourceGate)
                {
                    if (src != _source) continue;
                    try
                    {
                        read = src.Read(tmp, 0, want);
                        if (read < 0 || read > want || read % _format.BlockAlign != 0)
                            throw new System.IO.InvalidDataException("音源返回了不完整的音频帧");
                    }
                    catch (Exception ex) { ReadError = ex; read = 0; }
                }

                if (read > 0)
                {

                    lock (_gate)
                    {
                        if (src != _source) continue;
                        int first = Math.Min(read, _ring.Length - _writePos);
                        Buffer.BlockCopy(tmp, 0, _ring, _writePos, first);
                        if (first < read)
                        {
                            Buffer.BlockCopy(tmp, first, _ring, 0, read - first);
                        }
                        _writePos = (_writePos + read) % _ring.Length;
                        _count += read;
                    }
                    Interlocked.Add(ref BytesPumped, read);
                    continue;
                }

                // Only the producer calls the decoder. Distinguish a real EOF from a failed read.
                lock (_gate)
                {
                    if (_source != src) continue;
                    _exhausted = true;
                }
                Interlocked.Increment(ref ZeroReads);
                if (ReadError == null) BufferedToEnd?.Invoke();
            }
        }

        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _running = false;
            _dataAvailable.Set();
            if (Thread.CurrentThread != _pump) _pump.Join();
            _dataAvailable.Dispose();
        }
    }
}
