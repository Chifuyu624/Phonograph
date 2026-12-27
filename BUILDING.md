# 构建 Phonograph · Building on Windows

## 快速开始

1. 在 Windows 10 或 11 x64 上把源码完整解压到可写的短路径，例如 `D:\Apps\Phono`。请勿在压缩包内运行。首次构建建议预留 4 GB 空间。
2. 双击 `Build-Phonograph.cmd`。可使用系统自带的 64 位 Windows PowerShell 5.1 或 PowerShell 7。脚本优先使用现有的 .NET 10 SDK，如有需要，会下载微软官方 x64 SDK 10.0.405 到 `.work`，并与[微软发布清单](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json)的 SHA-512 校验值比对。还需访问 NuGet 和 Xiph 下载依赖。无需管理员权限。
3. 构建成功后会打开 `Phonograph` 目录。请保留整个目录，双击其中的 `Phonograph.exe`。以后直接启动播放器即可。默认包含音源分析和手动听感，自动听感分析需要另备模型。

如果已有同名输出目录，脚本会停止，防止覆盖。更新请用新目录。若系统限制脚本执行，请遵循电脑的安全策略，或在允许构建的环境中使用下方命令。下载失败请检查网络，校验失败请核对官方原件。不要跳过校验。构建阶段不扫描曲库，也不会自动播放音乐。

## 开发与验证

使用 Windows 10 或 11 x64、[.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0)、[PowerShell 7 x64](https://github.com/PowerShell/PowerShell) 和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。测试另需 [Node.js 22 或更新版本](https://nodejs.org/)。在仓库根目录运行以下命令。

```powershell
pwsh -NoProfile -File .\build.ps1 -Verify
```

只需编译时去掉 `-Verify`。首次构建使用 NuGet 并下载 Xiph 发布的 FLAC 1.5.0 Windows 压缩包。脚本先校验 SHA-256，再提取两份对应架构的 DLL。每次使用单独的 `.work/build-*/Phonograph` 输出目录，最后一行是可执行文件路径。

- 播放器采用 x86，ASIO 驱动需支持 32 位客户端。音源分析窗口采用 x64。
- 程序通常读取当前 Windows 用户的 Phonograph 资料。已有日常版时，先关闭它，用 `Phonograph.exe --test-profile --empty-profile` 启动开发版，使用构建目录内的独立资料。请勿把测试目录加入 Git。
- 默认包含播放、资料库、歌单、手动听感、五种语言和音源分析。自动听感分析需要可选模型。无需配置在线服务或 API 密钥即可构建。
- 自行维护分支时，传入 `-ProjectUrl https://github.com/OWNER/REPO`，把客户端联系信息改成自己的项目主页。
- 离线构建需要已还原的 NuGet 缓存及原始 [FLAC 压缩包](src/Phonograph.Core/libFLAC/README.txt)。使用 `-Offline -FlacArchive C:\deps\flac-1.5.0-win.zip`。仅在离线模式下关闭本次还原的在线漏洞审计。

## 可选的本地听感分析

按[模型说明](src/Phonograph.Analysis/models/README.md)核对许可，从各自来源获取[清单](src/Phonograph.Analysis/models.sha256)中列出的六个 ONNX、六个同名 JSON 和 [LICENSE](https://essentia.upf.edu/models/LICENSE) 原件。将最后一份保存为 `LICENSE.txt`，全部放到仓库之外的同一目录。已有合法副本也可直接指定其目录。

```powershell
pwsh -NoProfile -File .\build.ps1 -Verify -ModelDirectory C:\deps\phonograph-models
```

脚本只复制清单内校验通过的文件。原件变动时先复核来源、许可与兼容性。仅带模型构建运行实际推理测试。默认模式不下载模型，也不生成听感工作进程。

## Windows 启动器验证版

rc.2 的两个 Windows ZIP 由本节命令生成。[源码索引](SOURCES.md)列出依赖版本和来源。启动器包不含第三方安装程序。缺少 [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) 时，按启动页提示在浏览器下载并运行安装程序。完整版的 ONNX Runtime 使用 [Visual C++ x64](https://aka.ms/vc14/vc_redist.x64.exe)，缺少时听感设置中会显示入口。两者都需要使用者自行确认安装。

在 x64 Windows 下使用 `pwsh -NoProfile -File .\build.ps1 -WindowsPackage -Verify`。可按上文指定模型目录。使用系统 .NET Framework 4.8 的 C# 编译器生成启动器。开发机的 NuGet 缓存请使用英文短路径。如果源码放在中文路径，双击构建会优先改用当前用户的 `%LOCALAPPDATA%\Phonograph\BuildCache\packages`。普通双击构建仍用于自己在本机生成自包含播放器。

保留整个输出文件夹，打开顶层 `Phonograph.exe`。请先退出旧版。用 `Test-Phonograph.cmd` 测试时会把测试资料、日志和运行时放在 `player\test-profile` 内。常规启动使用当前用户的数据。两种模式都需要另行安装的 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。

启动器检查 x86 和 x64 两套 .NET 10 桌面运行时。已有 10.0.16 或更高的 10.0 正式补丁版本时优先使用系统安装。缺少时会先显示下载量和来源，确认后直接从微软下载，并对照[官方 SHA-512](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) 校验。常规缓存位于 `%LOCALAPPDATA%\Phonograph\dotnet\10.0.16`。无需管理员权限，不修改系统 PATH。私有缓存不会随系统自动更新，建议优先使用微软维护的系统安装。升级时一并复核锁定版本、网址、长度和哈希。

离线准备时，将缺少架构的两个微软原始 ZIP 放到启动器同级的 `offline` 目录。不要提前解压或改名。

| 架构 | 基础运行时 | 桌面组件 |
| --- | --- | --- |
| x86 | [dotnet-runtime-10.0.16-win-x86.zip](https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x86.zip) | [windowsdesktop-runtime-10.0.16-win-x86.zip](https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x86.zip) |
| x64 | [dotnet-runtime-10.0.16-win-x64.zip](https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x64.zip) | [windowsdesktop-runtime-10.0.16-win-x64.zip](https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.zip) |

运行 `dev-windows-package/verify.ps1` 默认仅离线测试。可加 `-ArchiveDirectory PATH` 测试四个原始 ZIP，或单独加 `-Download` 在临时目录从微软实际下载约 140 MiB。`-Dialog` 检查窗口取消。不要把 offline、已运行的目录或任何运行时缓存打入分发包。发布时复核[组件许可](THIRD_PARTY.md)，并同时提供与构建对应的源码。

## 测试与贡献

`-Verify` 在 x86 和 x64 下运行曲库、格式、定位、队列和 DSD 数值测试，另有请求服务与 JavaScript 测试。测试使用模拟响应和合成信号，不打开播放设备。仓库内四份 FLAC 是[由数值序列生成的定位夹具](src/Phonograph.LibraryTest/Fixtures/generate.cjs)。

要单独验证音源分析，按[样本生成说明](dev-source-check/fixtures/README.md)准备 Python 依赖后运行下面两条命令。替换示例中的构建目录。

```powershell
python -B dev-source-check/fixtures/generate.py
pwsh -File dev-source-check/verify.ps1 -Exe .\.work\build-EXAMPLE\Phonograph\sourcecheck\Phonograph.SourceCheck.exe
```

测试向量含高频信号和故意损坏的样本，请勿播放或导入日常曲库。设备兼容性和实际听感需要另外验证。

## English

Use `pwsh -NoProfile -File .\build.ps1 -WindowsPackage -Verify` for the local launcher variant. Use a short ASCII NuGet cache path. The .NET Framework 4.8 launcher checks for x86 and x64 .NET Desktop 10.0.16 or newer stable 10.0 patches and asks before downloading missing parts from Microsoft. The table above lists the exact files for an optional local `offline` folder. Prefer serviced system installations. Keep private caches, downloaded archives and test profiles out of distributions.

For a local build, extract the source archive into a short, writable path on Windows x64 and run `Build-Phonograph.cmd`. Windows PowerShell 5.1 or PowerShell 7 works. Allow around 4 GB of free space. The script can fetch a pinned local SDK from Microsoft and restore dependencies from NuGet and Xiph. It opens the completed `Phonograph` directory. Keep it together and launch `Phonograph.exe`. Build upgrades in a fresh folder. Respect local script execution policies.

Use x64 Windows 10 or 11, x64 .NET 10 SDK, PowerShell 7 and WebView2 Runtime. Install Node.js 22+ for tests. Run `pwsh -NoProfile -File .\build.ps1 -Verify` from the repository root. Omit `-Verify` to build without tests. The first build restores NuGet packages and verifies the official FLAC archive before extracting the Win32 and Win64 libraries. The script prints the executable path at the end.

Start the executable with `--test-profile --empty-profile` for a separate profile. The player uses x86 drivers. Source analysis runs in a separate x64 process. For optional mood analysis, supply `-ModelDirectory` with the thirteen [verified files](src/Phonograph.Analysis/models.sha256) in one external directory. Weights are excluded by default. For offline builds use a populated NuGet cache and `-Offline -FlacArchive PATH`. Forks should set `-ProjectUrl` to their own GitHub project URL.

Local build outputs are for development. Review [third-party terms](THIRD_PARTY.md) and [GPLv3](LICENSE) obligations before distributing binaries.
