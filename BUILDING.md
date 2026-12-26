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

## 测试与贡献

`-Verify` 在 x86 和 x64 下运行曲库、格式、定位、队列和 DSD 数值测试，另有请求服务与 JavaScript 测试。测试使用模拟响应和合成信号，不打开播放设备。仓库内四份 FLAC 是[由数值序列生成的定位夹具](src/Phonograph.LibraryTest/Fixtures/generate.cjs)。

要单独验证音源分析，按[样本生成说明](dev-source-check/fixtures/README.md)准备 Python 依赖后运行下面两条命令。替换示例中的构建目录。

```powershell
python -B dev-source-check/fixtures/generate.py
pwsh -File dev-source-check/verify.ps1 -Exe .\.work\build-EXAMPLE\Phonograph\sourcecheck\Phonograph.SourceCheck.exe
```

测试向量含高频信号和故意损坏的样本，请勿播放或导入日常曲库。设备兼容性和实际听感需要另外验证。

## English

For a local build, extract the source archive into a short, writable path on Windows x64 and run `Build-Phonograph.cmd`. Windows PowerShell 5.1 or PowerShell 7 works. Allow around 4 GB of free space. The script can fetch a pinned local SDK from Microsoft and restore dependencies from NuGet and Xiph. It opens the completed `Phonograph` directory. Keep it together and launch `Phonograph.exe`. Build upgrades in a fresh folder. Respect local script execution policies.

Use x64 Windows 10 or 11, x64 .NET 10 SDK, PowerShell 7 and WebView2 Runtime. Install Node.js 22+ for tests. Run `pwsh -NoProfile -File .\build.ps1 -Verify` from the repository root. Omit `-Verify` to build without tests. The first build restores NuGet packages and verifies the official FLAC archive before extracting the Win32 and Win64 libraries. The script prints the executable path at the end.

Start the executable with `--test-profile --empty-profile` for a separate profile. The player uses x86 drivers. Source analysis runs in a separate x64 process. For optional mood analysis, supply `-ModelDirectory` with the thirteen [verified files](src/Phonograph.Analysis/models.sha256) in one external directory. Weights are excluded by default. For offline builds use a populated NuGet cache and `-Offline -FlacArchive PATH`. Forks should set `-ProjectUrl` to their own GitHub project URL.

Local build outputs are for development. Review [third-party terms](THIRD_PARTY.md) and [GPLv3](LICENSE) obligations before distributing binaries.
