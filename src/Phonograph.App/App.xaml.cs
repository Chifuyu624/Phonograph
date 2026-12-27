// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Phonograph.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // 任何未处理异常都要能看到，否则界面白屏时无从下手
            DispatcherUnhandledException += OnDispatcherException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainException;

            base.OnStartup(e);
        }

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogFatal(e.Exception);
            MessageBox.Show(
                "发生未处理的错误：\n\n" + e.Exception.Message
                + "\n\n详细信息已写入：\n" + StartupLog.LogPath,
                "Phonograph 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }

        private void OnDomainException(object sender, UnhandledExceptionEventArgs e)
        {
            LogFatal(e.ExceptionObject as Exception);
        }

        private static void LogFatal(Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 未处理异常");
                sb.AppendLine(ex != null ? ex.ToString() : "(无异常对象)");
                sb.AppendLine();
                StartupLog.Append(sb.ToString());
            }
            catch { }
        }
    }

    /// <summary>
    /// 简单的启动日志。
    /// 用途：界面若因为 WebView2 或资源问题白屏，用户可以把这份日志发出来定位，
    /// 不需要调试器。位置：%LOCALAPPDATA%\Phonograph\startup.log
    /// </summary>
    public static class StartupLog
    {
        public static string LogPath
        {
            get
            {
                string dir = Array.Exists(Environment.GetCommandLineArgs(), a => a == "--test-profile")
                    ? System.IO.Path.Combine(AppContext.BaseDirectory, "test-profile")
                    : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phonograph");
                try { System.IO.Directory.CreateDirectory(dir); } catch { }
                return System.IO.Path.Combine(dir, "startup.log");
            }
        }

        public static void Write(string message)
        {
            Append("[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + message + Environment.NewLine);
        }

        public static void Append(string text)
        {
            try
            {
                System.IO.File.AppendAllText(LogPath, text, Encoding.UTF8);
            }
            catch { }
        }
    }
}
