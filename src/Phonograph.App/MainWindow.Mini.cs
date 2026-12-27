// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Phonograph.App
{
    public partial class MainWindow
    {
        private bool _mini;
        private Rect _normalBounds;
        private WindowState _normalState;
        private Point? _miniPosition;

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public ScreenRect Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out ScreenRect rect);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

        private void RoundMiniWindow()
        {
            if (!_mini || WindowState == WindowState.Minimized) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) return;
            int diameter = (int)Math.Round(32 * System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
            // Clip the actual WebView child and native window, including hit testing.
            var region = CreateRoundRectRgn(0, 0, r.Right - r.Left + 1, r.Bottom - r.Top + 1, diameter, diameter);
            // The OS owns the region after a successful call.
            if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
        }

        protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_mini) Dispatcher.BeginInvoke(new Action(RoundMiniWindow));
        }

        private void HandleMini(string action, bool pinned)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (action == "open" && !_mini)
            {
                _normalState = WindowState;
                _normalBounds = RestoreBounds;
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                bool located = GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info);
                GetWindowRect(hwnd, out var original);
                _mini = true;
                WindowState = WindowState.Normal;
                MinWidth = MinHeight = 0;
                ResizeMode = ResizeMode.NoResize;
                WindowStyle = WindowStyle.None;
                Width = 416;
                Height = 150;
                Topmost = pinned;
                if (located)
                {
                    // Monitor bounds are physical pixels, including negative coordinates.
                    var work = info.Work;
                    var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                    int width = (int)Math.Ceiling(Width * dpi.DpiScaleX);
                    int height = (int)Math.Ceiling(Height * dpi.DpiScaleY);
                    int x = (int)(_miniPosition?.X ?? original.Right - width - 20);
                    int y = (int)(_miniPosition?.Y ?? original.Bottom - height - 20);
                    x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
                    y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
                    SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, 0x14);
                }
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(RoundMiniWindow));
            }
            else if (_mini && action == "restore")
            {
                if (GetWindowRect(hwnd, out var bounds)) _miniPosition = new Point(bounds.Left, bounds.Top);
                _mini = Topmost = false;
                SetWindowRgn(hwnd, IntPtr.Zero, true);
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                MinWidth = 720;
                MinHeight = 420;
                Left = _normalBounds.Left;
                Top = _normalBounds.Top;
                Width = _normalBounds.Width;
                Height = _normalBounds.Height;
                WindowState = _normalState;
            }
            else if (_mini && action == "pin") Topmost = pinned;
            else if (_mini && action == "minimize") WindowState = WindowState.Minimized;
            else if (_mini && action == "drag" && GetAsyncKeyState(1) < 0)
            {
                ReleaseCapture();
                SendMessage(hwnd, 0x00A1, new IntPtr(2), IntPtr.Zero); // WM_NCLBUTTONDOWN / HTCAPTION
            }
        }
    }
}
