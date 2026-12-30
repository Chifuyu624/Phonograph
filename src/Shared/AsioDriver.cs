// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Phonograph.NativeProbe
{
    internal interface IDevice
    {
        int Format(int selector, ref int mode);
        int Rate(double hz);
        int Clock(out double hz);
        int Channels(out int inputs, out int outputs);
        int OutputType(int index, out int type);
        int Sizes(out int min, out int max, out int preferred, out int step);
    }

    // The standalone probe builds only this half of the driver, without playback.
    // Preserve ASE_OK (ordinary methods) versus ASE_SUCCESS (ASIOFuture).
    internal sealed partial class Device : IDevice, IDisposable
    {
        internal const int Get = 0x23111983, Set = 0x23111961, Can = 0x23112004;
        internal const int Success = 0x3f4847a0;
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(ref Guid cls, IntPtr outer, uint context,
            ref Guid iid, out IntPtr instance);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int Init(IntPtr driver, IntPtr hwnd);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int GetChannels(IntPtr driver, out int inputs, out int outputs);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int GetSizes(IntPtr driver, out int min, out int max, out int preferred, out int step);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int CanRate(IntPtr driver, double hz);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int GetRate(IntPtr driver, out double hz);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int GetChannelInfo(IntPtr driver, IntPtr info);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int Future(IntPtr driver, int selector, IntPtr format);

        private IntPtr _driver;
        private T Method<T>(int slot) where T : class
        {
            // IASIO follows the three IUnknown slots in the Windows interface.
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(_driver), (3 + slot) * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        public static SortedDictionary<string, Guid> Drivers()
        {
            var drivers = new SortedDictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default))
            using (var asio = root.OpenSubKey(@"SOFTWARE\ASIO"))
            {
                if (asio != null)
                    foreach (string name in asio.GetSubKeyNames())
                    using (var k = asio.OpenSubKey(name))
                    {
                        Guid id;
                        if (k != null && Guid.TryParse(k.GetValue("CLSID") as string, out id) && id != Guid.Empty)
                            drivers[name] = id;
                    }
            }
            return drivers;
        }

        public Device(string name, IntPtr host)
        {
            Guid id;
            if (!Drivers().TryGetValue(name, out id)) throw new InvalidOperationException("找不到指定位数的 ASIO 驱动");
            Guid iid = id;
            int hr = CoCreateInstance(ref id, IntPtr.Zero, 1, ref iid, out _driver);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                if (_driver == IntPtr.Zero || Method<Init>(0)(_driver, host) == 0)
                    throw new InvalidOperationException("驱动初始化失败，请检查 USB 连接并关闭占用设备的软件");
            }
            catch { Dispose(); throw; }
        }

        public int Channels(out int inputs, out int outputs)
        { return Method<GetChannels>(6)(_driver, out inputs, out outputs); }
        public int Sizes(out int min, out int max, out int preferred, out int step)
        { return Method<GetSizes>(8)(_driver, out min, out max, out preferred, out step); }
        public int Rate(double hz) { return Method<CanRate>(9)(_driver, hz); }
        public int Clock(out double hz) { return Method<GetRate>(10)(_driver, out hz); }

        public int OutputType(int index, out int type)
        {
            // ASIOChannelInfo: channel, isInput, isActive, group, type, char name[32].
            IntPtr info = Marshal.AllocHGlobal(52);
            try
            {
                Marshal.Copy(new byte[52], 0, info, 52);
                Marshal.WriteInt32(info, index);
                Marshal.WriteInt32(info, 16, -1);
                int result = Method<GetChannelInfo>(15)(_driver, info);
                type = Marshal.ReadInt32(info, 16);
                return result;
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        public int Format(int selector, ref int mode)
        {
            // ASIOIoFormat is 512 bytes, not a pointer to a single integer.
            IntPtr block = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.Copy(new byte[512], 0, block, 512);
                Marshal.WriteInt32(block, mode);
                int result = Method<Future>(19)(_driver, selector, block);
                mode = Marshal.ReadInt32(block);
                return result;
            }
            finally { Marshal.FreeHGlobal(block); }
        }

        public void Dispose()
        {
            IntPtr instance = _driver;
            _driver = IntPtr.Zero;
            if (instance != IntPtr.Zero) Marshal.Release(instance);
        }
    }
}
