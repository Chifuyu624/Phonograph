// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Phonograph.NativeProbe
{
    internal static class Tests
    {
        private sealed class Mock : IDevice
        {
            public int Mode, Changes, Restores, DsdQueries;
            public int Can = Probe.Success, Get = Probe.Success, Set = Probe.Success;
            public int Type = 33, Max = 256;
            public bool Lie, FailRestore, FailClock, FailQuery, RejectCan, WrongRight, InvalidBuffer;

            public int Format(int selector, ref int value)
            {
                if (selector == Probe.Get) { value = Mode; return Get; }
                if (selector == Probe.Can)
                {
                    if (RejectCan) value = -1;
                    return Can;
                }
                if (selector != Probe.Set) throw new Exception();
                if (value == 0)
                {
                    Restores++;
                    if (FailRestore) return -997;
                    Mode = 0;
                    return Probe.Success;
                }
                Changes++;
                if (!Lie) Mode = 1;
                return Set;
            }
            public int Rate(double hz)
            {
                if (Mode == 0) return hz > 768000 ? -995 : 0;
                DsdQueries++;
                if (FailQuery) throw new IOException("Simulated failure");
                if (hz != 44100 * (32 << DsdQueries)) throw new Exception("Unexpected rate");
                return hz <= Max * 44100 ? 0 : -995;
            }
            public int Clock(out double hz)
            {
                hz = Mode == 1 ? 2822400 : FailClock && Restores > 0 ? 48000 : 44100;
                return 0;
            }
            public int Channels(out int inputs, out int outputs) { inputs = 0; outputs = 2; return 0; }
            public int OutputType(int index, out int type)
            {
                type = Mode == 0 ? 18 : WrongRight && index == 1 ? 18 : Type;
                return 0;
            }
            public int Sizes(out int min, out int max, out int preferred, out int step)
            { min = 64; max = 4096; preferred = InvalidBuffer ? 0 : 512; step = -1; return 0; }
        }

        private static int count;
        static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception(test);
            count++;
        }

        private static string Run(Mock m, bool verify, int result, int attempts)
        {
            var lines = new List<string>();
            int status = new Probe(m, lines.Add).Run(verify);
            string report = string.Join("\n", lines);
            Check(status == result, "Status " + status + " instead of " + result + "\n" + report);
            Check(m.Changes == attempts && m.Restores == attempts, "Switch or restore count");
            return report;
        }

        [STAThread]
        public static void Main(string[] args)
        {
            var a = new Mock();
            Run(a, false, 0, 0);
            Check(a.DsdQueries == 0, "PCM queries cannot prove DSD");
            var b = new Mock();
            var output = Run(b, true, 0, 1);
            Check(output.Contains("Native DSD 查询通过    DSD64 / DSD128 / DSD256\n") &&
                b.DsdQueries == 5 && b.Mode == 0, "256 ceiling");
            Check(Run(new Mock { Type = 32, Max = 1024 }, true, 0, 1).Contains(" / DSD1024"), "1024");
            Run(new Mock { Mode = 1 }, true, 0, 0);
            Run(new Mock { Can = -1000 }, false, 2, 0);
            Run(new Mock { Can = -1000 }, true, 0, 1);
            Run(new Mock { Can = -1000, Set = -1000, Lie = true }, true, 2, 1);
            Run(new Mock { Can = -1000, RejectCan = true }, true, 2, 0);
            Run(new Mock { Can = -997 }, true, 2, 0);
            Run(new Mock { Get = 0 }, true, 2, 0);
            Run(new Mock { Can = 0 }, true, 2, 0);
            Run(new Mock { Set = 0 }, true, 2, 1);
            Run(new Mock { Set = -997 }, true, 2, 1);
            var liar = new Mock { Lie = true };
            Run(liar, true, 2, 1);
            Check(liar.DsdQueries == 0, "Require mode readback");
            Run(new Mock { Type = 40 }, true, 2, 1);
            Run(new Mock { Type = 18 }, true, 2, 1);
            Run(new Mock { WrongRight = true }, true, 2, 1);
            Run(new Mock { InvalidBuffer = true }, true, 2, 1);
            Run(new Mock { Max = 0 }, true, 2, 1);
            Run(new Mock { FailRestore = true }, true, 3, 1);
            Run(new Mock { FailClock = true }, true, 3, 1);
            var failure = new Mock { FailQuery = true };
            try { Run(failure, true, 0, 1); throw new Exception("Missing failure"); }
            catch (IOException) { Check(failure.Restores == 1 && failure.Mode == 0, "Exception during query"); }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new ProbeWindow { Opacity = 0, ShowInTaskbar = false })
            {
                form.Show();
                Application.DoEvents();
                foreach (Control control in form.Controls)
                    Check(form.ClientRectangle.Contains(control.Bounds), "Control outside window: " + control.Text);
                if (args.Length > 0)
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(args[0]);
                }
                form.Close();
            }
            Console.WriteLine("PASS " + count + " Native DSD checks (" + (IntPtr.Size * 8) + "-bit). No driver opened.");
        }
    }
}
