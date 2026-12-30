// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Phonograph.NativeProbe
{
    internal sealed class Probe
    {
        internal const int Get = Device.Get, Set = Device.Set, Can = Device.Can;
        internal const int Success = Device.Success;
        private readonly IDevice _device;
        private readonly Action<string> _write;

        internal Probe(IDevice device, Action<string> write)
        { _device = device; _write = write; }

        private static string Code(int value)
        {
            switch (value)
            {
                case Success: return "ASE_SUCCESS";
                case 0: return "ASE_OK";
                case -1000: return "ASE_NotPresent";
                case -999: return "ASE_HWMalfunction";
                case -998: return "ASE_InvalidParameter";
                case -997: return "ASE_InvalidMode";
                case -996: return "ASE_SPNotAdvancing";
                case -995: return "ASE_NoClock";
                case -994: return "ASE_NoMemory";
                default: return value.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string SampleType(int type)
        {
            switch (type)
            {
                case 32: return "DSDInt8LSB1";
                case 33: return "DSDInt8MSB1";
                case 40: return "DSDInt8NER8";
                case 16: return "Int16LSB";
                case 17: return "Int24LSB";
                case 18: return "Int32LSB";
                case 19: return "Float32LSB";
                default: return "type " + type;
            }
        }

        private int Mode(int selector, int wanted)
        {
            int reply = wanted;
            int status = _device.Format(selector, ref reply);
            string verb = selector == Get ? "读取模式" : selector == Can ? "查询 DSD 模式" :
                wanted == 1 ? "切换 DSD" : "恢复 PCM";
            _write(verb + "    " + Code(status) + (status == Success ? "  /  " +
                (reply == 0 ? "PCM" : reply == 1 ? "DSD" : reply.ToString()) : ""));
            // Some drivers leave the parameter untouched and return zero for
            // unsupported selectors. A requested value alone is not evidence.
            // An absent CanDoIoFormat is inconclusive. Only a user-initiated
            // mode test may request Set, and it must then verify Get and layout.
            if (selector == Can && status == -1000 && reply == wanted) return -2;
            return status == Success && (reply == 0 || reply == 1) ? reply : -1;
        }

        private double Clock()
        {
            double hz;
            int status = _device.Clock(out hz);
            _write("时钟    " + (status == 0 ? hz.ToString("0.###", CultureInfo.InvariantCulture) + " Hz" : Code(status)));
            return status == 0 && hz > 0 && hz < 100000000 ? hz : 0;
        }

        private bool Rates(bool dsd)
        {
            var accepted = new List<string>();
            foreach (int n in dsd ? new[] {64,128,256,512,1024} : new[] {176400,352800,384000,705600,768000})
            {
                int rate = dsd ? 44100 * n : n;
                int status = _device.Rate(rate);
                string label = dsd ? "DSD" + n : (n / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " kHz";
                if (status == 0) accepted.Add(label);
                _write("  " + label + (dsd ? " (" + rate + " Hz)" : "") + "    " + Code(status));
            }
            _write((dsd ? "Native DSD" : "PCM") + " 查询通过    " +
                (accepted.Count == 0 ? "无" : string.Join(" / ", accepted)));
            return accepted.Count > 0;
        }

        private bool Layout(bool dsd)
        {
            int inputs, outputs;
            int rc = _device.Channels(out inputs, out outputs);
            if (rc != 0 || outputs < 2)
            {
                _write("无法确认双声道输出    " + Code(rc) + "  /  " + outputs);
                return false;
            }
            int left, right;
            int a = _device.OutputType(0, out left);
            int b = _device.OutputType(1, out right);
            _write("前两个输出通道    " + (a == 0 ? SampleType(left) : Code(a)) +
                "  /  " + (b == 0 ? SampleType(right) : Code(b)));
            if (a != 0 || b != 0 || left != right) return false;
            return dsd ? left == 32 || left == 33 : (left >= 0 && left <= 11 || left >= 16 && left <= 27);
        }

        internal int Run(bool verify)
        {
            int original = Mode(Get, -1);
            if (original == 0)
            {
                _write("\nPCM  /  载波采样率查询，不能据此确认 DoP");
                Rates(false);
            }
            double before = Clock();
            bool layout = Layout(original == 1);
            _write("\nNative DSD  /  驱动接口");
            int possible = Mode(Can, 1);
            if (possible == -2) _write("驱动未提供预查询结果，无法仅凭这项判断。");
            if (original == 1)
            {
                _write("驱动已处于 DSD 模式，保持原状。");
                return Rates(true) && layout ? 0 : 2;
            }
            if (!verify)
            {
                _write("仅查询，未切换模式。各档 Native 采样率需在 DSD 模式下查询。");
                return possible == 1 ? 0 : 2;
            }
            if (original != 0 || (possible != 1 && possible != -2) || before == 0 || !layout)
            {
                _write("无法确认初始 PCM 状态或 DSD 接口，已跳过模式切换。");
                return 2;
            }
            // Ensure the device still reports PCM immediately before switching.
            if (Mode(Get, -1) != 0) return 2;
            bool restored = false, valid = false;
            try
            {
                if (Mode(Set, 1) == 1 && Mode(Get, -1) == 1)
                {
                    Clock();
                    bool packed = Layout(true);
                    int min, max, preferred, step;
                    int status = _device.Sizes(out min, out max, out preferred, out step);
                    _write("缓冲区 min/max/preferred/step    " + (status == 0 ?
                        min + "/" + max + "/" + preferred + "/" + step : Code(status)));
                    bool rates = Rates(true);
                    if (!packed) _write("未确认双声道 1-bit 打包格式，不能据此启用直通。");
                    valid = packed && rates && status == 0 && min > 0 && preferred >= min && preferred <= max;
                }
                else _write("驱动没有确认切入 Native DSD，未查询 DSD 采样率。");
            }
            finally
            {
                // Even an unsuccessful Set may already have affected the driver.
                bool set = Mode(Set, 0) == 0;
                bool readBack = Mode(Get, -1) == 0;
                double after = Clock();
                bool pcm = Layout(false);
                restored = set && readBack && pcm && Math.Abs(after - before) < 0.5;
                _write(restored ? "已核对 PCM 模式与原始采样率。" :
                    "未能核对原始状态。请先保持耳放静音并重新连接设备，确认状态后再播放。");
            }
            return !restored ? 3 : valid ? 0 : 2;
        }
    }
}
