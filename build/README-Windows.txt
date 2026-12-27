Phonograph · Windows x64 · 本地验证版

解压整个文件夹。双击顶层 Phonograph.exe 启动，保留 player 子目录。
普通启动会沿用当前用户的曲库和设置。测试空曲库请用 Test-Phonograph.cmd。
请先退出旧版。需要 Windows 自带的 .NET Framework 4.8 和 WebView2 Runtime。

启动器先检查 .NET 10 桌面运行时。播放器需要 x86，音源分析需要 x64。
已有合适版本时直接使用。缺少组件时会先询问，再从微软下载到当前用户目录。
也可自行将对应版本的官方 ZIP 放入顶层 offline 文件夹。详见配套源码 BUILDING.md。
不要转发本机运行时缓存、测试资料或 offline 文件夹。

Extract the full folder and open the top-level Phonograph.exe. Close previous
versions first. Regular launches reuse your library and settings. To test with
an isolated profile, use Test-Phonograph.cmd. Requires .NET Framework 4.8 and
WebView2 Runtime. The launcher checks for .NET 10 Desktop Runtime (x86 and
x64), asks before downloading missing files from Microsoft and accepts local
ZIPs under offline. See BUILDING.md in the matching source for details.

GPLv3 only. See LICENSE, WINDOWS-PERMISSION.txt, THIRD_PARTY.md and
player/licenses. This local validation build is paired with its source.
Runtime components obtained separately are subject to their own licenses.
