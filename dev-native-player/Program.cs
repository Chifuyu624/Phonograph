// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Phonograph.Audio.Dsd;

namespace Phonograph.NativeProbe;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0)
        {
            if (args.Length == 2 && args[0] == "--self-test")
                return LabTests.Run(args[1]);
            return 1;
        }
        using var mutex = new Mutex(true, @"Local\Phonograph.NativeDsdLab", out bool first);
        if (!first) { MessageBox.Show("已有一个验证窗口。"); return 1; }
        Application.Run(new Lab());
        return 0;
    }
}

internal sealed class Lab : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }

    private readonly ComboBox _driver = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _file, _state, _format, _offset, _time;
    private readonly TrackBar _position = new() { Minimum = 0, Maximum = 0, TickStyle = TickStyle.None };
    private readonly Button _select, _pause, _stop, _play, _check;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60 };
    private string _path;
    private DsfHeader _header;
    private NativeSession _session;
    private Mutex _lease;
    private int _last;
    private long _lastChange;
    private bool _blocked, _busy;

    private static readonly Color Fg = Color.FromArgb(247,248,251);
    private static readonly Color Sub = Color.FromArgb(174,181,197);
    private static readonly Color Rose = Color.FromArgb(226,43,79);
    private static readonly Color PanelColor = Color.FromArgb(40,45,57);
    private static readonly Color Warning = Color.FromArgb(255,199,139);
    private static readonly Color Good = Color.FromArgb(110,227,181);

    internal Lab()
    {
        Text = "Phonograph  ·  Native DSD 验证";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        ClientSize = new Size(654, 482);
        BackColor = Color.FromArgb(20,22,29);
        ForeColor = Fg;
        Font = new Font("Microsoft YaHei UI",10);
        Caption("Native DSD", 25,16,350,40,Fg,20,true);
        Caption("ASIO  x86    /    本机验证版",353,22,272,30,Sub,10,false,true);
        Caption("请先退出播放器。直通绕过软件音量，开始前请将耳放静音并摘下耳机。",27,64,605,26,Warning);

        Caption("设备",28,110,68,30,Sub);
        _driver.SetBounds(108,110,516,32);
        _driver.FlatStyle = FlatStyle.Flat;
        _driver.DrawMode = DrawMode.OwnerDrawFixed;
        _driver.ItemHeight = 25;
        _driver.BackColor = PanelColor;
        _driver.DrawItem += (_, e) =>
        {
            Color bg = (e.State & DrawItemState.Selected) != 0 ? Color.FromArgb(55,61,77) : PanelColor;
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b,e.Bounds);
            string label = e.Index < 0 ? "选择 ASIO 驱动" : (string)_driver.Items[e.Index];
            TextRenderer.DrawText(e.Graphics,label,_driver.Font,e.Bounds,Fg,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        };
        Controls.Add(_driver);
        foreach (var n in Device.Drivers().Keys) _driver.Items.Add(n);
        _driver.SelectedItem = "FiiO ASIO Driver";
        _driver.SelectedIndexChanged += (_,_) => { ShowStatus("等待验证", Sub); EnableControls(); };
        _select = ActionButton("选曲", 28,159,68);
        _select.Click += (_,_) => Choose();
        _file = Caption("选择双声道 DSF 或未压缩 DFF",108,157,514,25,Fg,11,true);
        _format = Caption("支持 DSD64、128、256、512",108,183,514,24,Sub);
        _offset = Caption("片段起点    0:00",27,225,298,25,Sub);
        _time = Caption("最多 12 秒", 346,225,279,25,Sub,10,false,true);
        _position.SetBounds(21,253,610,40);
        _position.ValueChanged += (_,_) => UpdatePosition();
        Controls.Add(_position);
        _state = Caption("选择歌曲后可先检查驱动与缓冲区。",28,306,599,58,Sub,10);
        _check = ActionButton("只验证，不播放",28,387,157);
        _play = ActionButton("试听片段",254,387,145,true);
        _pause = ActionButton("暂停",411,387,99);
        _stop = ActionButton("停止",522,387,103);
        Caption("仅测试 Native DSD，失败时停止。按 Esc 随时停止。",28,438,596,26,Sub,9);
        _check.Click += (_,_) => Begin(false);
        _play.Click += (_,_) => Begin(true);
        _pause.Click += (_,_) =>
        {
            if (_session == null) return;
            _session.Stream.Paused = !_session.Stream.Paused;
            _pause.Text = _session.Stream.Paused ? "继续" : "暂停";
            _lastChange = Environment.TickCount64;
        };
        _stop.Click += (_,_) => End("已停止",Sub);
        KeyPreview = true;
        KeyDown += (_,e) => { if (e.KeyCode == Keys.Escape && _session != null) End("已停止",Sub); };
        FormClosing += (_,e) =>
        {
            if (_busy) { e.Cancel = true; return; }
            if (_session != null) End("已停止",Sub);
        };
        _timer.Tick += (_,_) => TickPlayback();
        EnableControls();
    }

    private Label Caption(string text, int x, int y, int w, int h, Color color, int size=10, bool bold=false, bool right=false)
    {
        Label label = new() { Text=text, AutoEllipsis=true, UseMnemonic=false,
            ForeColor=color, Font=new Font(Font.FontFamily,size,bold ? FontStyle.Bold : FontStyle.Regular),
            TextAlign=right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft };
        label.SetBounds(x,y,w,h);
        Controls.Add(label);
        return label;
    }

    private Button ActionButton(string text, int x, int y, int w, bool primary=false)
    {
        Button b = new() { Text=text, FlatStyle=FlatStyle.Flat, Cursor=Cursors.Hand, ForeColor=Fg,
            BackColor=primary ? Rose : PanelColor };
        b.FlatAppearance.BorderSize=0;
        b.SetBounds(x,y,w,39);
        b.Paint += (_,e) =>
        {
            if (b.Enabled) return;
            e.Graphics.Clear(PanelColor);
            TextRenderer.DrawText(e.Graphics,b.Text,b.Font,b.ClientRectangle,Sub,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        };
        Controls.Add(b);
        return b;
    }

    private void EnableControls()
    {
        bool idle = _session == null && !_busy && !_blocked;
        _driver.Enabled = _select.Enabled = idle;
        _position.Enabled = idle && _header != null;
        _play.Enabled = _check.Enabled = idle && _header != null && _driver.SelectedIndex >= 0;
        _pause.Enabled = _stop.Enabled = _session != null && !_busy;
    }
    private void ShowStatus(string text, Color color) { _state.Text = text; _state.ForeColor = color; }
    private void UpdatePosition()
    {
        int s = _position.Value;
        _offset.Text = $"片段起点    {s / 60}:{s % 60:00}";
        if (_header != null) _time.Text = $"片段长度    {Math.Min(Clip.Seconds,_header.DurationSeconds-s):0.0} 秒";
    }
    private void Choose()
    {
        using var dlg = new OpenFileDialog { Filter="DSD 音乐|*.dsf;*.dff", Multiselect=false };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var h = Clip.Inspect(dlg.FileName);
            _header=h;
            _path=dlg.FileName;
            _file.Text = Path.GetFileName(_path);
            _format.Text = $"DSD{h.SampleRate / 44100}  ·  {h.SampleRate / 1000000d:0.####} MHz  ·  双声道";
            _position.Maximum = (int)Math.Clamp(Math.Ceiling(h.DurationSeconds)-1,0,86400);
            _position.Value=0;
            UpdatePosition();
            ShowStatus("先选取片段，再点击「只验证，不播放」检查驱动。",Sub);
        }
        catch (Exception ex)
        {
            _header=null;
            _path=null;
            _file.Text="请重新选择歌曲";
            _format.Text="";
            _time.Text="";
            _position.Maximum=0;
            ShowStatus(ex.Message,Warning);
        }
        EnableControls();
    }

    private void Begin(bool play)
    {
        if (_busy || _blocked || _session != null || _header == null || _driver.SelectedItem is not string driver) return;
        if (Process.GetProcessesByName("Phonograph").Length > 0)
        { ShowStatus("请先完全退出 Phonograph。",Warning); return; }
        string action = play ? "将以原始电平输出最多 12 秒。请先将硬件音量调至最低，摘下耳机，确认设备面板锁定 DSD 后再谨慎试听。" :
            "将临时切换模式、设置设备采样率并创建缓冲区，不会启动音频流。请先断开耳机或将耳放静音。";
        if (MessageBox.Show(this,$"{driver}\nDSD{_header.SampleRate / 44100}  ·  {Path.GetFileName(_path)}\n\n{action}\n\n确认设备支持该档 Native DSD 并继续？",
            Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _busy=true;
        EnableControls();
        try
        {
            _lease = new Mutex(false,@"Local\Phonograph.NativeDsdProbe");
            bool acquired;
            try { acquired=_lease.WaitOne(0); } catch(AbandonedMutexException) { acquired=true; }
            if (!acquired) { _lease.Dispose(); _lease=null; throw new InvalidOperationException("驱动正在检测，请稍后重试。"); }
            Clip clip;
            using (var file = File.OpenRead(_path)) clip = new Clip(file,_position.Value);
            if (clip.Rate != _header.SampleRate) throw new InvalidDataException("文件已变更，请重新选曲。");
            _session = new NativeSession(new Device(driver, Handle));
            _session.Prepare(clip);
            string details=$"DSD{clip.Rate / 44100}  ·  {(_session.SampleType==33?"MSB":"LSB")}  ·  {_session.Samples} samples";
            if (!play) { End(details + "\n缓冲区已验证，未启动音频流。",Good); return; }
            _session.Start();
            _last = 0;
            _lastChange = Environment.TickCount64;
            _timer.Start();
            ShowStatus("Native DSD  ·  " + details + "\n请核对解码器面板。若听到异常噪声，立即停止。",Good);
        }
        catch(Exception ex) { End(ex.Message,Warning); }
        finally { _busy=false; EnableControls(); }
    }
    private void TickPlayback()
    {
        if (_session == null) return;
        if (_session.Fault) { End("设备状态改变，已中止。",Warning); return; }
        var stream = _session.Stream;
        if (stream.Finished) { End("片段播放结束",Good); return; }
        int pos = stream.Offset;
        if (stream.Paused || pos != _last) _lastChange = Environment.TickCount64;
        if (Environment.TickCount64 - _lastChange > 3000) { End("驱动未继续请求数据，已停止。",Warning); return; }
        _last = pos;
        _time.Text = (stream.Paused?"已暂停":"已送出") + $"    {8d*pos/_session.Rate:0.0} 秒";
    }
    private void End(string message, Color color)
    {
        _timer.Stop();
        var session=_session;
        _session=null;
        if (session != null)
        {
            try { _blocked=!session.Close(); } catch { _blocked=true; }
        }
        if (_lease != null && !_blocked) { _lease.ReleaseMutex(); _lease.Dispose(); _lease=null; }
        _pause.Text="暂停";
        UpdatePosition();
        if (_blocked) ShowStatus("无法确认设备已恢复，请保持静音，退出验证版并重新连接设备。",Warning);
        else ShowStatus(message + (session == null ? "" : "  驱动已释放。"),color);
        EnableControls();
    }
}
