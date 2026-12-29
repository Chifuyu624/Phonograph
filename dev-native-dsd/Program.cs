// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Phonograph.NativeProbe
{
    internal static class Program
    {
        internal const string Title = "Phonograph  ·  Native DSD 检测";
        internal const string Version = "1.0";
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 0)
            {
                Application.Run(new ProbeWindow());
                return 0;
            }
            if (args.Length != 2 || (args[0] != "--inspect" && args[0] != "--verify")) return 1;
            bool verify = args[0] == "--verify";
            string name = args[1];
            using (var report = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
            using (var mutex = new Mutex(false, @"Local\Phonograph.NativeDsdProbe"))
            {
                report.AutoFlush = true;
                // A closed report window or broken pipe must never prevent restoration.
                Action<string> log = text => { try { report.WriteLine(text); } catch (IOException) {} };
                bool locked = false;
                try
                {
                    try { locked = mutex.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
                    if (!locked) { log("另一个检测正在运行。"); return 1; }
                    if (Process.GetProcessesByName("Phonograph").Length > 0)
                    { log("请先完全退出 Phonograph 再检测。"); return 1; }
                    if (!Device.Drivers().ContainsKey(name)) { log("请指定已安装的 ASIO 驱动。"); return 1; }
                    log(Title + "  " + Version + "  /  ASIO " + (IntPtr.Size == 4 ? "x86" : "x64"));
                    log("驱动    " + name);
                    log(verify ? "临时切换验证，不创建音频缓冲区。" : "仅读取驱动能力，不切换模式。");
                    using (var host = new Form())
                    using (var driver = new Device(name, host.Handle))
                    {
                        int result = new Probe(driver, log).Run(verify);
                        log("\n以上为驱动报告，未播放音频，未验证 DAC 锁定。");
                        return result;
                    }
                }
                catch (Exception e)
                {
                    log("检测中断    " + e.GetType().Name + "  0x" + e.HResult.ToString("X8"));
                    if (e is InvalidOperationException) log(e.Message);
                    return 1;
                }
                finally { if (locked) mutex.ReleaseMutex(); }
            }
        }
    }
}
