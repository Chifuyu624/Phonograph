// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Phonograph")]
[assembly: AssemblyProduct("Phonograph")]
[assembly: AssemblyCopyright("© 2026 Phonograph contributors")]

namespace Phonograph.Launcher
{
    internal static class Program
    {
        internal static string T(string zh, string en)
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;
        }

        // Quote a single Windows argv element (including embedded quotes and trailing backslashes).
        internal static string Quote(string arg)
        {
            var result=new StringBuilder("\"");
            int slashes=0;
            foreach(char c in arg)
            {
                if(c=='\\') { slashes++; continue; }
                if(c=='"') result.Append('\\',slashes*2+1);
                else result.Append('\\',slashes);
                result.Append(c);
                slashes=0;
            }
            return result.Append('\\',slashes*2).Append('"').ToString();
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                string root=AppDomain.CurrentDomain.BaseDirectory;
                string player=Path.Combine(root,"player","Phonograph.exe");
                if (!File.Exists(player)) throw new FileNotFoundException(T("请先完整解压文件夹。","Extract the complete application folder first."));
                string cache=args.Contains("--test-profile") ? Path.Combine(root,"player","test-profile","dotnet") :
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Phonograph","dotnet");
                var runtimes=new[]{"x86","x64"}.Select(a=>new RuntimeFiles(a,cache,Path.Combine(root,"offline"))).ToArray();
                foreach (var r in runtimes) r.Find();
                if (runtimes.Any(r=>r.Location==null))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var window=new SetupWindow(runtimes))
                        if (window.ShowDialog()!=DialogResult.OK) return 2;
                }
                var start=new ProcessStartInfo(player, String.Join(" ",args.Select(Quote))) {
                    UseShellExecute=false, WorkingDirectory=Environment.CurrentDirectory };
                foreach (var r in runtimes)
                    start.EnvironmentVariables["DOTNET_ROOT_"+r.Arch.ToUpperInvariant()]=r.Location;
                using (var child=Process.Start(start))
                {
                    if (child==null) throw new InvalidOperationException(T("无法启动播放器。","Unable to start the player."));
                    if (args.Any(a=>a.StartsWith("--screenshot=",StringComparison.Ordinal))) {
                        child.WaitForExit(); return child.ExitCode;
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message,"Phonograph",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    internal sealed class SetupWindow : Form
    {
        readonly RuntimeFiles[] runtimes;
        readonly Button start, cancel;
        readonly Label summary, detail;
        readonly ProgressBar bar;
        readonly Color accent=Color.FromArgb(210,30,75);
        readonly Color muted=Color.FromArgb(91,94,108);
        CancellationTokenSource pending;
        long total;
        static string T(string zh,string en) { return Program.T(zh,en); }

        internal SetupWindow(RuntimeFiles[] items)
        {
            runtimes=items;
            Text="Phonograph";
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScaleDimensions=new SizeF(96,96);
            ClientSize=new Size(514,326);
            Font=new Font("Segoe UI",10F);
            ForeColor=Color.FromArgb(32,33,43);
            BackColor=Color.White;
            StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;
            MinimizeBox=true;
            var logo=new PictureBox{Image=Icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom};
            Put(logo,26,26,34,34);
            Put(new Label{Text="Phonograph",Font=new Font("Segoe UI",14,FontStyle.Bold)},70,29,350,32);
            Put(new Label{Text=T("准备播放环境","Prepare the player"),Font=new Font("Segoe UI",16,FontStyle.Bold)},24,79,458,38);
            summary=new Label{ForeColor=muted};
            Put(summary,27,126,460,63);
            detail=new Label{ForeColor=muted,Font=new Font("Segoe UI",9)};
            Put(detail,27,194,460,26);
            bar=new ProgressBar{Visible=false,Maximum=1000};
            Put(bar,28,225,457,6);
            var more=new LinkLabel{Text=T("微软组件许可","Microsoft terms"),LinkColor=muted,LinkBehavior=LinkBehavior.HoverUnderline};
            more.LinkClicked+=delegate {
                try { Process.Start(new ProcessStartInfo("https://github.com/dotnet/core/blob/main/license-information-windows.md"){UseShellExecute=true}); }
                catch (Exception ex) { MessageBox.Show(this,ex.Message,Text); }
            };
            Put(more,27,268,155,25);
            start=new Button{FlatStyle=FlatStyle.Flat,BackColor=accent,ForeColor=Color.White};
            start.FlatAppearance.BorderSize=0;
            Put(start,329,258,157,41);
            cancel=new Button{Text=T("取消","Cancel"),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(241,242,246)};
            cancel.FlatAppearance.BorderSize=0;
            Put(cancel,218,258,101,41);
            cancel.Click+=delegate { Close(); };
            CancelButton=cancel;
            start.Click+=Prepare;
            FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if (pending!=null) {
                    e.Cancel=true; cancel.Enabled=false; pending.Cancel();
                    detail.Text=T("正在取消…","Cancelling…");
                }
            };
            Describe();
        }

        void Put(Control c,int x,int y,int width,int height)
        {
            c.SetBounds(x,y,width,height); Controls.Add(c);
        }

        void Describe()
        {
            total=runtimes.Sum(r=>r.DownloadBytes());
            string arch=String.Join(" + ",runtimes.Where(r=>r.Location==null).Select(r=>r.Arch));
            string size=(total/1048576.0).ToString("0.#")+" MiB";
            summary.Text=total>0 ?
                T("还需要 .NET 10 桌面运行时（"+arch+"）。将从微软下载 "+size+"，仅供当前用户使用。准备好后可以离线启动。",
                  "Download "+size+" of .NET 10 Desktop Runtime ("+arch+") from Microsoft for this user. No administrator access is needed. Future launches work offline.") :
                T("已找到本地 .NET 10 组件（"+arch+"）。验证并解压后即可播放，无需联网。",
                  "Local .NET 10 runtime archives found ("+arch+"). Verify and extract them without connecting to the internet.");
            detail.Text=(total>0?RuntimeFiles.Host:"Local ZIP")+"   ·   "+RuntimeFiles.VersionNumber+"   ·   SHA-512";
            start.Text=total>0?T("下载并启动","Download & launch").Replace(" & "," && "):T("验证并启动","Verify && launch");
            start.Enabled=true;cancel.Enabled=true;bar.Visible=false;
        }

        async void Prepare(object sender,EventArgs e)
        {
            start.Enabled=false; bar.Visible=true; bar.Value=0;
            var source=pending=new CancellationTokenSource();
            bool success=false;
            long bytes=0;
            IProgress<int> progress=new Progress<int>(value=>{
                if (pending!=source || source.IsCancellationRequested) return;
                bar.Value=value;
                detail.Text=value==1000 ? T("正在校验并解压…","Verifying and extracting…") :
                    T("正在下载… ","Downloading… ")+(value/10)+"%";
            });
            try
            {
                bool network=total>0;
                detail.Text=network ? T("正在连接微软…","Connecting to Microsoft…") : T("正在校验本地文件…","Verifying local files…");
                await Task.Run(delegate {
                    ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                    int shown=-1;
                    foreach (var r in runtimes)
                        r.Prepare(network,n=>{
                            bytes+=n;
                            int pct=(int)Math.Min(1000,1000*bytes/Math.Max(1,total));
                            if(pct!=shown) { progress.Report(pct);shown=pct; }
                        },source.Token);
                });
                success=true;
            }
            catch (Exception error)
            {
                if (!source.IsCancellationRequested) {
                    Describe();
                    MessageBox.Show(this,T("组件准备失败。请检查网络、离线文件或可用空间。","Check the connection, offline files and free space.")+
                        Environment.NewLine+error.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
            }
            finally
            {
                bool stopped=source.IsCancellationRequested;
                pending=null; source.Dispose();
                if(stopped || success) DialogResult=stopped?DialogResult.Cancel:DialogResult.OK;
            }
        }
    }
}
