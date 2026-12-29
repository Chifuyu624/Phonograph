// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Phonograph.NativeProbe
{
    internal sealed class ProbeWindow : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        private readonly ComboBox drivers = new ComboBox();
        private readonly TextBox report = new TextBox();
        private readonly Label status = new Label();
        private readonly Button inspect, verify, copy, save;
        private readonly Color muted = Color.FromArgb(170, 177, 194);
        private readonly Color panel = Color.FromArgb(35, 39, 49);
        private readonly Color red = Color.FromArgb(227, 46, 82);
        private bool busy;

        public ProbeWindow()
        {
            Text = Program.Title;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = Color.FromArgb(20, 22, 29);
            ForeColor = Color.White;
            ClientSize = new Size(664, 598);
            MinimumSize = new Size(640, 510);
            var title = new Label { Text = "Native DSD 检测", Font = new Font(Font.FontFamily, 18, FontStyle.Bold),
                AutoSize = true, Location = new Point(22, 18) };
            var chip = new Label { Text = IntPtr.Size == 4 ? "ASIO  /  32 位" : "ASIO  /  64 位",
                ForeColor = muted, AutoSize = true, Location = new Point(532, 29),
                Anchor = AnchorStyles.Right | AnchorStyles.Top };
            var subtitle = new Label { Text = "请先退出播放器，选择实际连接的解码器驱动。检测过程不会播放音频。",
                ForeColor = muted, AutoSize = true, Location = new Point(25, 64) };
            drivers.SetBounds(26, 100, 334, 32);
            drivers.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            drivers.DropDownStyle = ComboBoxStyle.DropDownList;
            drivers.FlatStyle = FlatStyle.Flat;
            drivers.BackColor = panel;
            drivers.ForeColor = Color.White;
            drivers.DrawMode = DrawMode.OwnerDrawFixed;
            drivers.ItemHeight = 24;
            drivers.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                Color color = (e.State & DrawItemState.Selected) != 0 ? Color.FromArgb(51,57,71) : panel;
                using (var brush = new SolidBrush(color)) e.Graphics.FillRectangle(brush, e.Bounds);
                string label = e.Index < 0 ? "选择 ASIO 驱动" : (string)drivers.Items[e.Index];
                TextRenderer.DrawText(e.Graphics, label, drivers.Font, e.Bounds, e.Index < 0 ? muted : Color.White,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            drivers.IntegralHeight = false;
            drivers.DropDownHeight = 210;
            Controls.AddRange(new Control[] {title, chip, subtitle, drivers});
            inspect = MakeButton("仅查询", 374, 96, 102, false);
            verify = MakeButton("验证 Native 模式", 486, 96, 152, true);
            status.SetBounds(24, 149, 616, 34);
            status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            status.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(status);
            var body = new Panel { BackColor = panel, Padding = new Padding(15) };
            body.SetBounds(26, 193, 612, 324);
            body.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right;
            report.Multiline = true;
            report.ReadOnly = true;
            report.BackColor = panel;
            report.ForeColor = Color.FromArgb(222, 226, 238);
            report.BorderStyle = BorderStyle.None;
            report.ScrollBars = ScrollBars.Vertical;
            report.Dock = DockStyle.Fill;
            body.Controls.Add(report);
            Controls.Add(body);
            copy = MakeButton("复制报告", 396, 536, 114, false);
            save = MakeButton("保存报告", 524, 536, 114, false);
            save.Anchor = copy.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            var privacy = new Label { Text = "仅保存在本机，不自动上传", AutoSize = true,
                Location = new Point(24, 546), ForeColor = muted, Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            Controls.Add(privacy);
            inspect.Click += async delegate { await Run(false); };
            verify.Click += async delegate { await Run(true); };
            copy.Click += delegate
            {
                try { Clipboard.SetText(report.Text); copy.Text = "已复制"; }
                catch { MessageBox.Show(this, "剪贴板不可用，请保存报告。"); }
            };
            save.Click += delegate
            {
                using (var dialog = new SaveFileDialog { FileName = "Phonograph-Native-DSD-" +
                    (IntPtr.Size == 4 ? "x86" : "x64") + ".txt", Filter = "文本文件|*.txt" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        try { File.WriteAllText(dialog.FileName, report.Text, Encoding.UTF8); }
                        catch (Exception e) { MessageBox.Show(this, e.Message); }
                }
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            foreach (string driver in Device.Drivers().Keys) drivers.Items.Add(driver);
            drivers.SelectedIndexChanged += delegate { ResetView(); };
            if (drivers.Items.Count == 1) drivers.SelectedIndex = 0;
            ResetView();
        }

        private Button MakeButton(string label, int x, int y, int width, bool primary)
        {
            var b = new Button { Text = label, BackColor = primary ? red : panel, ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            b.FlatAppearance.BorderSize = 0;
            b.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (b.Enabled) return;
                e.Graphics.Clear(panel);
                TextRenderer.DrawText(e.Graphics, b.Text, b.Font, b.ClientRectangle, muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            };
            b.SetBounds(x, y, width, 37);
            Controls.Add(b);
            return b;
        }

        private void ResetView()
        {
            bool ready = drivers.SelectedIndex >= 0;
            inspect.Enabled = verify.Enabled = ready;
            copy.Enabled = save.Enabled = false;
            status.Text = drivers.Items.Count == 0 ? "未找到匹配的 ASIO 驱动，请检查安装和驱动位数。" :
                ready ? "已选择驱动，等待检测" : "请先选择 ASIO 驱动";
            status.ForeColor = ForeColor;
            report.Text = "仅查询\r\n读取当前格式和驱动支持的接口，保持当前模式。\r\n\r\n" +
                "验证 Native 模式\r\n尝试临时切换到 DSD，查询 DSD64 至 DSD1024，再核对原模式。\r\n" +
                "检测前请断开耳机或将耳放静音。设备切换模式时可能重新锁定。\r\n\r\n" +
                "报告中的音频规格由驱动提供。实际播放还需单独验证。";
        }

        private async Task Run(bool change)
        {
            if (busy || drivers.SelectedItem == null) return;
            string name = (string)drivers.SelectedItem;
            if (change && MessageBox.Show(this, name + "\r\n\r\n请确认已退出其他播放器，并已断开耳机或将耳放静音。\r\n" +
                "工具会请求切换到 DSD，然后尝试恢复原模式。检测期间请勿拔线。\r\n\r\n现在开始验证吗？",
                Program.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            busy = true;
            copy.Text = "复制报告";
            inspect.Enabled = verify.Enabled = drivers.Enabled = copy.Enabled = save.Enabled = false;
            status.Text = "检测中，请保持设备连接…";
            status.ForeColor = muted;
            report.Clear();
            try
            {
                using (var worker = new Process())
                {
                    // The worker only opens names from the registered ASIO list.
                    if (name.Contains("\"")) throw new InvalidOperationException();
                    worker.StartInfo = new ProcessStartInfo(Application.ExecutablePath,
                        (change ? "--verify " : "--inspect ") + "\"" + name + "\"") {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                        StandardOutputEncoding = new UTF8Encoding(false)
                    };
                    worker.Start();
                    string text = await worker.StandardOutput.ReadToEndAsync();
                    await Task.Run(() => worker.WaitForExit());
                    int code = worker.ExitCode;
                    if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException();
                    report.Text = text.Replace("\r\n","\n").Replace("\n","\r\n");
                    status.ForeColor = code == 0 ? Color.FromArgb(91, 220, 179) : Color.FromArgb(255, 191, 125);
                    status.Text = code == 0 ? change ? "已确认 Native 接口，实际播放待验证" : "查询完成，未切换模式" :
                        code == 2 ? change ? "未能确认 Native DSD，请查看驱动报告" : "预查询未确认 Native 能力，可另行验证模式" :
                        code == 3 ? "请保持静音，重新连接设备并核对模式" :
                        "检测中断，请核对设备状态后再播放";
                }
            }
            catch
            {
                status.Text = "检测未完成，请保持静音并检查驱动状态";
                report.Text = "请确认驱动可用且未被占用，重新连接设备后再试。";
            }
            finally
            {
                busy = false;
                inspect.Enabled = verify.Enabled = drivers.Enabled = copy.Enabled = save.Enabled = true;
            }
        }
    }
}
