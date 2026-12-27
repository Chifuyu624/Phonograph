// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Media;

namespace Phonograph.WindowsMedia;

[SupportedOSPlatform("windows10.0.17763")]
internal static class WindowControls
{
    // ISystemMediaTransportControlsInterop::GetForWindow is the only method
    // after IUnknown and IInspectable. It binds SMTC to an existing desktop HWND.
    private static readonly Guid InteropId = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");

    internal static unsafe SystemMediaTransportControls GetForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) throw new ArgumentException("Missing window handle.", nameof(hwnd));
        using var factory = WinRT.ActivationFactory.Get("Windows.Media.SystemMediaTransportControls", InteropId);
        var iid = ABI.Windows.Media.ISystemMediaTransportControlsMethods.IID;
        IntPtr instance = IntPtr.Zero;
        try
        {
            var vtable = *(IntPtr**)factory.ThisPtr;
            var getForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[6];
            Marshal.ThrowExceptionForHR(getForWindow(factory.ThisPtr, hwnd, &iid, &instance));
            return SystemMediaTransportControls.FromAbi(instance) ??
                throw new InvalidOperationException("No Windows media session.");
        }
        finally
        {
            // FromAbi retains its own reference. Release the reference from GetForWindow.
            if (instance != IntPtr.Zero) Marshal.Release(instance);
        }
    }
}
