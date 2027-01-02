// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;

namespace Phonograph.NativeProbe;

internal interface IHost : IDevice, IDisposable
{
    int SetHz(double hz);
    int Create(IntPtr buffers, int samples, IntPtr callbacks);
    int StartAudio();
    int StopAudio();
    int ReleaseBuffers();
}

internal sealed partial class Device : IHost
{
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate int Simple(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate int Allocate(IntPtr self, IntPtr infos, int channels, int samples, IntPtr callbacks);
    public int SetHz(double hz) => Method<CanRate>(11)(_driver, hz);
    public int Create(IntPtr infos, int samples, IntPtr callbacks) =>
        Method<Allocate>(16)(_driver, infos, 2, samples, callbacks);
    public int StartAudio() => Method<Simple>(4)(_driver);
    public int StopAudio() => Method<Simple>(5)(_driver);
    public int ReleaseBuffers() => Method<Simple>(17)(_driver);
}

internal interface INativeFeed
{
    void Fill(Span<byte> left, Span<byte> right);
    void Mute();
}

// Shared by the local trial and player. The only route to ASIOStart requires
// an exact driver readback and two independent, prefilled DSD buffers.
internal sealed unsafe partial class NativeSession
{
    [StructLayout(LayoutKind.Sequential, Pack=4)]
    internal struct Buffer
    {
        internal int IsInput, Channel;
        internal IntPtr First, Second;
    }
    // IASIO methods use thiscall, but all four ASIOCallbacks use the C ABI.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Switch(int index, int direct);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ClockChanged(double hz);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Message(int selector, int value, IntPtr data, IntPtr opt);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr TimeSwitch(IntPtr info, int index, int direct);

    private readonly IHost _device;
    private readonly Switch _write;
    private readonly Message _message;
    private readonly ClockChanged _clock;
    private readonly TimeSwitch _time;
    private Buffer* _buffers;
    private IntPtr* _callbacks;
    private int _bytes, _inCallback, _running;
    private double _original;
    private bool _switchAttempt, _allocated, _started, _closed;
    private volatile bool _fault;
    public bool Fault => _fault;
    private volatile INativeFeed _feed;
    public int SampleType { get; private set; }
    public int Rate { get; private set; }
    public int Samples => _bytes * 8;
    public bool SafeToReuse { get; private set; }
    public string FailureReason { get; private set; }
    private bool _foreignDsd;
    private GCHandle _keepAlive;

    public NativeSession(IHost device)
    {
        _device = device;
        _write = Write;
        _message = OnMessage;
        _time = (info, index, direct) => { Write(index, direct); return IntPtr.Zero; };
        _clock = hz => { if (Math.Abs(hz - Rate) > .5) Faulted(); };
    }

    private void Faulted()
    {
        _fault = true;
        _feed?.Mute();
    }

    private int OnMessage(int selector, int value, IntPtr data, IntPtr opt)
    {
        if (selector == 1) return value is 2 or 3 or 4 or 5 ? 1 : 0;
        if (selector == 2) return 2;
        if (selector is 3 or 4 or 5) { Faulted(); return 1; }
        return 0;
    }

    private void Write(int index, int direct)
    {
        if ((uint)index > 1) { Faulted(); return; }
        if (Volatile.Read(ref _running) == 0) return;
        if (Interlocked.Exchange(ref _inCallback, 1) != 0) { Faulted(); return; }
        try
        {
            Span<byte> l = new((void*)(index == 0 ? _buffers[0].First : _buffers[0].Second), _bytes);
            Span<byte> r = new((void*)(index == 0 ? _buffers[1].First : _buffers[1].Second), _bytes);
            var feed = _feed;
            if (_fault) feed.Mute();
            feed.Fill(l, r);
        }
        catch { Faulted(); }
        finally { Volatile.Write(ref _inCallback, 0); }
    }

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    private bool Format(int cmd, int mode)
    {
        int result = cmd == Device.Get ? -1 : mode;
        return _device.Format(cmd, ref result) == Device.Success && result == mode;
    }

    private int Type()
    {
        Require(_device.Channels(out _, out int outputs) == 0 && outputs >= 2, "无法确认两个输出通道。");
        int a = _device.OutputType(0, out int left);
        int b = _device.OutputType(1, out int right);
        Require(a == 0 && b == 0 && left == right, "左右输出格式不一致。");
        return left;
    }

    internal void Prepare(int rate, Func<int, INativeFeed> makeFeed)
    {
        Require(!_closed && !_switchAttempt, "请新建验证会话。");
        Require(rate is 2822400 or 5644800 or 11289600 or 22579200, "不支持的 Native DSD 采样率。");
        Rate = rate;
        FailureReason = "驱动未确认 Native DSD 接口";
        int initial = -1;
        bool known = _device.Format(Device.Get, ref initial) == Device.Success;
        _foreignDsd = known && initial != 0;
        Require(known && initial == 0 && Type() is 16 or 17 or 18 or 19 &&
            _device.Clock(out _original) == 0 && _original is >= 8000 and <= 1536000,
            "无法确认原始 PCM 状态。");
        Require(Format(Device.Can, 1), "驱动没有明确确认 Native DSD 接口，未尝试播放。");
        _switchAttempt = true;
        Require(Format(Device.Set, 1) && Format(Device.Get, 1), "驱动没有切换至 DSD。");
        FailureReason = "驱动未接受 Native DSD 采样率";
        Require(_device.Rate(Rate) == 0, "驱动不支持这首歌所需的 Native DSD 采样率。");
        if (_device.Clock(out double hz) != 0 || hz != Rate)
            Require(_device.SetHz(Rate) == 0, "驱动拒绝切换采样率。");
        Require(Format(Device.Get, 1) && _device.Clock(out hz) == 0 && hz == Rate,
            "DSD 模式或采样率读回不匹配。");
        FailureReason = null;
        SampleType = Type();
        Require(SampleType is 32 or 33, "驱动未确认 1-bit DSD 位序。");
        Require(_device.Sizes(out int min, out int max, out int size, out _) == 0 &&
            min > 0 && size >= min && size <= max && size is >= 64 and <= 1048576 && size % 16 == 0,
            "驱动未返回有效的 DSD 缓冲区大小。");
        _bytes = size / 8;
        _feed = makeFeed(SampleType) ?? throw new InvalidOperationException();
        _buffers = (Buffer*)NativeMemory.AllocZeroed(2, (nuint)sizeof(Buffer));
        _buffers[1].Channel = 1;
        _callbacks = (IntPtr*)NativeMemory.AllocZeroed(4, (nuint)IntPtr.Size);
        _callbacks[0] = Marshal.GetFunctionPointerForDelegate(_write);
        _callbacks[1] = Marshal.GetFunctionPointerForDelegate(_clock);
        _callbacks[2] = Marshal.GetFunctionPointerForDelegate(_message);
        _callbacks[3] = Marshal.GetFunctionPointerForDelegate(_time);
        _keepAlive = GCHandle.Alloc(this);
        Require(_device.Create((IntPtr)_buffers, size, (IntPtr)_callbacks) == 0, "创建 ASIO 缓冲区失败。");
        _allocated = true;
        Require(_buffers[0].Channel == 0 && _buffers[1].Channel == 1 &&
            _buffers[0].IsInput == 0 && _buffers[1].IsInput == 0, "驱动改变了通道映射。");
        var pointers = new[] {_buffers[0].First, _buffers[0].Second, _buffers[1].First, _buffers[1].Second};
        Require(!pointers.Contains(IntPtr.Zero) && pointers.Distinct().Count() == 4, "无法确认 ASIO 双缓冲区。");
        Confirm();
        foreach (var p in pointers) new Span<byte>((void*)p, _bytes).Fill(SampleType == 32 ? (byte)0x96 : (byte)0x69);
    }

    internal void ReplaceFeed(INativeFeed next)
    {
        Require(_started && !_closed && !_fault && next != null, "Native DSD 会话不可用。");
        _feed.Mute();
        _feed = next;
    }

    private void Confirm()
    {
        Require(!_fault && _allocated && Format(Device.Get, 1) && Type() == SampleType &&
            _device.Clock(out double read) == 0 && read == Rate && !_fault,
            "驱动格式改变或要求重置，本次验证已终止。");
    }

    internal void Start()
    {
        Require(!_closed && !_started, "验证会话不可重复使用。");
        Confirm();
        Volatile.Write(ref _running, 1);
        int rc = _device.StartAudio();
        _started = rc == 0;
        Require(_started, "ASIO 启动失败。");
    }

    internal bool Close()
    {
        if (_closed) return SafeToReuse;
        _closed = true;
        _feed?.Mute();
        // Keep callback memory rooted on failed stop. Block further use of
        // the driver until process exit if it will not relinquish its buffers.
        if (_started && _device.StopAudio() != 0) return false;
        Volatile.Write(ref _running, 0);
        if (!SpinWait.SpinUntil(() => Volatile.Read(ref _inCallback) == 0, 1000)) return false;
        if (_allocated && _device.ReleaseBuffers() != 0) return false;
        try
        {
            if (_switchAttempt)
            {
                bool setOk = Format(Device.Set, 0);
                bool ok = Format(Device.Get, 0);
                double hz = 0;

                // BRAVO-HD only leaves DSD mode after SET 0; its channel type and
                // clock still report the DSD values until the original PCM rate
                // is restored. Restore the rate first, then verify PCM readback.
                if (ok && _device.Clock(out hz) == 0 && hz != _original)
                    Require(_device.SetHz(_original) == 0, "PCM 时钟恢复失败。");

                if (ok)
                {
                    int type = Type();
                    ok = (uint)(type - 16) <= 3u && _device.Clock(out hz) == 0 && hz == _original;
                }

                Require(ok, "PCM 恢复失败。");
                Require(setOk && _device.Clock(out hz) == 0 && hz == _original, "无法确认恢复后的时钟。");
            }
        }
        finally
        {
            _device.Dispose();
            NativeMemory.Free(_buffers);
            NativeMemory.Free(_callbacks);
            if (_keepAlive.IsAllocated) _keepAlive.Free();
        }
        return SafeToReuse = !_foreignDsd;
    }
}
