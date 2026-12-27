// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using Phonograph.Launcher;

static class Check
{
    static void Assert(bool ok,string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Reject<E>(RuntimeFiles r,CancellationToken token,string name) where E:Exception
    {
        try { r.Prepare(false,delegate {},token); }
        catch(E) { Assert(!Directory.Exists(r.Cache) && r.Location==null,name);return; }
        throw new Exception(name);
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            string work=Path.GetFullPath(args[0]);
            Directory.CreateDirectory(work);
            string empty=Directory.CreateDirectory(Path.Combine(work,Guid.NewGuid().ToString("N"))).FullName;
            var arches=new[]{"x86","x64"};
            var test=arches.Select(a=>new RuntimeFiles(a,empty,empty)).ToArray();
            Assert(test.Sum(r=>r.DownloadBytes())==146846513,"missing download size");
            Assert(Program.Quote("a b\\")=="\"a b\\\\\"" && Program.Quote("a\"b")=="\"a\\\"b\"","argument forwarding");
            Reject<FileNotFoundException>(test[0],CancellationToken.None,"no implicit network");
            Reject<OperationCanceledException>(test[0],new CancellationToken(true),"cancel");
            string bad=Path.Combine(empty,test[0].Parts[0].FileName);
            File.WriteAllText(bad,"not a zip");
            Reject<InvalidDataException>(test[0],CancellationToken.None,"corrupt ZIP");
            Assert(File.Exists(bad),"preserve user file");
            if(args.Length<2) return 0;
            if (args[1]=="--dialog")
            {
                Application.EnableVisualStyles();
                using(var form=new SetupWindow(arches.Select(a=>new RuntimeFiles(a,work,work)).ToArray()))
                {
                    form.Shown+=delegate {
                        using (var bmp=new Bitmap(form.Width,form.Height)) {
                            form.DrawToBitmap(bmp,new Rectangle(Point.Empty,form.Size));
                            bmp.Save(Path.Combine(work,"dialog.png"));
                        }
                        ((Button)form.CancelButton).PerformClick();
                    };
                    Assert(form.ShowDialog()!=DialogResult.OK,"dialog cancel");
                }
                return 0;
            }
            bool online=args[1]=="--download";
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            foreach (var arch in arches)
            {
                var r=new RuntimeFiles(arch,work,online?empty+"-absent":args[1]);
                long bytes=0;
                r.Prepare(online,n=>bytes+=n,CancellationToken.None);
                Assert(r.Usable(r.Cache) && r.DownloadBytes()==0,arch+" ready, received "+bytes);
                var next=new RuntimeFiles(arch,work,empty);
                next.Prepare(false,delegate {throw new Exception("Unexpected download");},CancellationToken.None);
                Assert(next.Location==r.Cache,arch+" reuse");
                var other=new RuntimeFiles(arch=="x86"?"x64":"x86",work,empty);
                Assert(!other.Usable(r.Cache),arch+" reject other architecture");
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
