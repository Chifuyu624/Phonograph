// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Runtime.InteropServices;
using System;

namespace Phonograph.NativeProbe;

// Only linked by the lab and test harness. Calls ASIO callbacks through the
// real C ABI with guarded, non-interleaved buffers for both channels.
internal unsafe class NativeTestHost : IHost
{
    private readonly Action<bool,string> Check;
    internal NativeTestHost(Action<bool,string> check) => Check = check;
    public int Mode, Type = 33, Hz = 44100, Starts, Stops, Frees;
    public bool Reject { get; set; }
    public bool RejectRestore { get; set; }
    public bool Lie { get; set; }
    public bool BadType { get; set; }
    public bool BadClock { get; set; }
    public bool BadBuffer { get; set; }
    // BRAVO-HD: SET 0 changes the mode, but the channel type and clock stay at
    // the DSD values until the original PCM rate is restored with SetHz.
    public bool DelayPcmTypeUntilRate { get; set; }
    public bool Released { get; set; }
    public bool FailStart { get; set; }
    public int Samples { get; init; } = 32768;
    private bool _pcmTypePending;
    private int Bytes => Samples / 8;
    private delegate* unmanaged[Cdecl]<int,int,void> _callback;
    private delegate* unmanaged[Cdecl]<int,int,IntPtr,IntPtr,int> _notify;
    internal void Callback(int index,int direct) => _callback(index,direct);
    internal int Notify(int selector,int value,IntPtr data,IntPtr opt) => _notify(selector,value,data,opt);
    private readonly IntPtr[] _memory = new IntPtr[4];
    public Span<byte> Data(int i) => new((void*)(_memory[i] + 1), Bytes);
    public int Format(int selector, ref int mode)
    {
        if (selector == Device.Get) mode = Mode;
        if (selector == Device.Set)
        {
            if ((mode == 1 && Reject) || (mode == 0 && RejectRestore)) return -1000;
            Mode = Lie ? 0 : mode;
            if (DelayPcmTypeUntilRate)
            {
                if (Mode == 1) { Hz = 2822400; _pcmTypePending = false; }
                else _pcmTypePending = true;
            }
            else
            {
                Hz = Mode == 1 ? 2822400 : 48000;
                _pcmTypePending = false;
            }
        }
        return Device.Success;
    }
    public int Rate(double hz) => hz <= 22579200 ? 0 : -995;
    public int Clock(out double hz) { hz = Hz; return 0; }
    public int SetHz(double hz)
    {
        if (!BadClock || Mode == 0) Hz = (int)hz;
        if (Mode == 0) _pcmTypePending = false;
        return 0;
    }
    public int Channels(out int inputs, out int outputs) { inputs=0; outputs=2; return 0; }
    public int OutputType(int index, out int type)
    {
        bool pcm = Mode == 0 && !(DelayPcmTypeUntilRate && _pcmTypePending);
        type = pcm || (index == 1 && BadType) ? 18 : Type;
        return 0;
    }
    public int Sizes(out int min, out int max, out int size, out int step)
    { min=512;max=262144;size=BadBuffer?5123:Samples;step=-1;return 0; }
    public int Create(IntPtr memory, int samples, IntPtr callbacks)
    {
        var buffers=(NativeSession.Buffer*)memory;
        Check(samples == Samples && buffers[1].Channel==1 && Mode==1, "layout");
        for (int i=0; i<4; i++)
        {
            _memory[i]=Marshal.AllocHGlobal(Bytes+2);
            new Span<byte>((void*)_memory[i],Bytes+2).Fill(0xdb);
            if ((i&1)==0) buffers[i/2].First=_memory[i]+1;
            else buffers[i/2].Second=_memory[i]+1;
        }
        // Use real x86 function-pointer calls. Converting a managed thunk
        // back into a delegate would hide a calling convention mismatch.
        _callback=(delegate* unmanaged[Cdecl]<int,int,void>)(void*)Marshal.ReadIntPtr(callbacks);
        _notify=(delegate* unmanaged[Cdecl]<int,int,IntPtr,IntPtr,int>)(void*)Marshal.ReadIntPtr(callbacks,2*IntPtr.Size);
        Check(Notify(2,0,IntPtr.Zero,IntPtr.Zero)==2,"ASIO engine version callback");
        Check(Notify(1,7,IntPtr.Zero,IntPtr.Zero)==0,"no time info requested");
        var changed=(delegate* unmanaged[Cdecl]<double,void>)(void*)Marshal.ReadIntPtr(callbacks,IntPtr.Size);
        changed(Hz);
        var timed=(delegate* unmanaged[Cdecl]<IntPtr,int,int,IntPtr>)(void*)Marshal.ReadIntPtr(callbacks,3*IntPtr.Size);
        Check(timed(IntPtr.Zero,0,0)==IntPtr.Zero,"ASIO time callback");
        return 0;
    }
    public int StartAudio() { Starts++; return FailStart ? -997 : 0; }
    public int StopAudio() { Stops++; return 0; }
    public int ReleaseBuffers()
    {
        foreach (IntPtr p in _memory)
        {
            Check(Marshal.ReadByte(p)==0xdb && Marshal.ReadByte(p,Bytes+1)==0xdb,"buffer guard");
            Marshal.FreeHGlobal(p);
        }
        Frees++;
        return 0;
    }
    public void Dispose() { Released=true; }
}
