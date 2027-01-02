Phonograph · Windows x64 · v0.1.0

解压整个文件夹。双击顶层 Phonograph.exe 启动，保留 player 子目录。
普通启动会沿用当前用户的曲库和设置。测试空曲库请用 Test-Phonograph.cmd。
升级后要加入 .mp3 或 .dff，请在设置中重新扫描音乐文件夹。DST 压缩 DFF 暂不支持播放。
请先退出旧版并解压到新目录。需要 .NET Framework 4.8 和 WebView2 Runtime。
如果提示缺少 WebView2，点击下载并运行安装程序，装好后播放器将自动继续启动。
完整版的听感分析另需 Visual C++ x64 运行库。出现提示时请安装后重试。

ASIO 直通需要 32 位驱动，支持双声道 Native DSD64–512、DoP DSD64–256。
请先摘下耳机并调低硬件音量，再启用「优先位完美播放」，软件音量保持 100%。
在「音频输出 → DSD 播放」中选择模式。自动模式按各自上限依次尝试 Native、DoP 和 PCM。
首次设置请分别确认驱动和设备的 Native 与 DoP 上限。听到异常噪声请立即停止播放。

启动器先检查 .NET 10 桌面运行时。播放器需要 x86，音源分析需要 x64。
已有合适版本时直接使用。缺少组件时会先询问，再从微软下载到当前用户目录。
也可自行将对应版本的官方 ZIP 放入顶层 offline 文件夹。详见配套源码 BUILDING.md。
不要转发本机运行时缓存、测试资料或 offline 文件夹。

After upgrading, rescan your music folders to add .mp3 or .dff files. DST playback is not supported.
Extract the full folder and open the top-level Phonograph.exe. Close previous
versions first. Regular launches reuse your library and settings. To test with
an isolated profile, use Test-Phonograph.cmd. Requires .NET Framework 4.8 and
WebView2 Runtime. The launcher checks for .NET 10 Desktop Runtime (x86 and
x64), asks before downloading missing files from Microsoft and accepts local
ZIPs under offline. See BUILDING.md in the matching source for details.

GPLv3 only. See LICENSE, WINDOWS-PERMISSION.txt, THIRD_PARTY.md and
player/licenses. Source locations and build details are in SOURCES.md.
If prompted, run the Microsoft WebView2 installer to continue startup.
The optional mood worker uses the Microsoft Visual C++ x64 runtime.
Runtime components obtained separately are subject to their own licenses.
