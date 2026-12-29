# Phonograph · Native DSD 检测 1.0

这是独立的 Windows 检测工具。它不会播放音乐、扫描曲库或上传数据，也不会安装驱动。检测时会打开选中的 ASIO 驱动。

1. 退出 Phonograph、foobar2000 等占用设备的程序。将耳放静音或断开耳机。
2. 先打开 **Phonograph.NativeProbe-x86.exe**。Phonograph 的播放进程使用 32 位 ASIO。若只有 64 位驱动或要做对照，另开 x64 版单独测试。
3. 选中实际 USB 解码器驱动。不要选 DSDTranscoder 或 foo_dsd_asio 等转接驱动。
4. 点击「验证 Native 模式」并确认。驱动会尝试临时切到 DSD，查询后尝试回到 PCM。请勿在检测时拔线或强制关闭。只想了解当前模式可以点「仅查询」。
5. 检查报告末尾的恢复结果。若未确认恢复，请先保持静音，关闭工具并重新连接设备，确认状态后再播放。
6. 如需反馈，点击「复制报告」或「保存报告」，附上解码器型号。发出前请检查驱动显示名。

## 怎么看结果

- 「Native DSD 查询通过」列的是驱动在 DSD 模式下对各档采样率的答复。两路均为 DSDInt8MSB1 或均为 DSDInt8LSB1，才符合当前 1-bit 传输验证条件。
- PCM 载波采样率通过不代表已经支持 DoP。仅读取 PCM 模式无法验证 Native DSD。
- ASE_NotPresent 表示该请求未获驱动支持。若只是预查询无法确认，以实际切换和读回为准。ASE_NoClock 表示当前时钟条件下无法使用该采样率。
- 检测不调用 ASIOStart、ASIOCreateBuffers 或 ASIOSetSampleRate，不能证明 DAC 实际锁定或播放成功。设备在切换模式时可能改变时钟。

## 源码与构建

压缩包内 source 为此工具的完整源文件，包括图标和清单。Windows 10/11 x64 上使用 .NET Framework 4.8 自带的编译器。无需联网或下载其他依赖。在 source 目录运行以下 PowerShell 命令。验证使用模拟驱动。

```powershell
.\dev-native-dsd\build.ps1 -Output .\bin -Verify
```

本工具按随附 GPLv3 和 WINDOWS-PERMISSION.txt 分发。接口参考 [Steinberg ASIO SDK](https://www.steinberg.net/developers/)，不含厂商 SDK 或设备驱动。
