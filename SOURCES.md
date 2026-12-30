# Phonograph v0.1.0-rc.5-local · 源码与构建 / Source and build inputs

[发布和下载 / Releases](https://github.com/Chifuyu624/Phonograph/releases) · [项目源码 / Repository](https://github.com/Chifuyu624/Phonograph)

两个 Windows 包共用同一份项目源码。请在同一版本的附件中取 `Phonograph-0.1.0-rc.5-local-source.zip`，其中包含启动器、界面、音频引擎、工作进程和构建、验证脚本。对应的 SHA-256 在同页的 `SHA256SUMS.txt`。以下上游链接提供相应版本的第三方源码。若链接失效，请通过[项目问题页](https://github.com/Chifuyu624/Phonograph/issues)联系维护者。

Both Windows packages use the same project source. Use the **source.zip** attached alongside the Windows archives for this release, including the launcher, player, workers, build scripts and tests. Check SHA256SUMS.txt. The links below identify third-party sources. Please report any missing sources via the project issue tracker.

## 本机构建 / Rebuild

在解压的源码根目录使用 Windows x64、.NET SDK 10.0.405、系统 .NET Framework 4.8 编译器与 PowerShell 7。下列命令分别生成基础版和完整版。完整说明见源码包内的 BUILDING.md。模型文件目录需单独准备。

From the extracted source root on Windows x64 use .NET SDK 10.0.405, the .NET Framework 4.8 compiler and PowerShell 7. First command for the standard package, second for the optional model package. See BUILDING.md in the source for dependencies and offline builds.

```powershell
pwsh -NoProfile -File .\build.ps1 -WindowsPackage
pwsh -NoProfile -File .\build.ps1 -WindowsPackage -ModelDirectory C:\Models
```

## 依赖源码 / Upstream source

| Component | Source and build material |
| --- | --- |
| NAudio 2.2.1, including Asio, Core, Midi, Wasapi, WinForms and WinMM | [NAudio v2.2.1](https://github.com/naudio/NAudio/tree/b5d5ff83fd378f046398891fe5cd99426ce44732) |
| NLayer 3.1.1 | [NLayer source](https://github.com/naudio/NLayer/tree/491a8517a7406caf39fc28c4410eff21b9e6ab78) · [NuGet](https://www.nuget.org/packages/NLayer/3.1.1) |
| libFLAC 1.5.0, x86 and x64 | [Xiph source archive](https://downloads.xiph.org/releases/flac/flac-1.5.0.tar.xz) · [source tree](https://github.com/xiph/flac/tree/1507800de4b70e21be71f38caa0d9079d0bc6e45) · [original Windows libraries](https://downloads.xiph.org/releases/flac/flac-1.5.0-win.zip) |
| Microsoft.Windows.CsWinRT 2.3.1 | [Exact source inputs in the NuGet package](https://api.nuget.org/v3-flatcontainer/microsoft.windows.cswinrt/2.3.1/microsoft.windows.cswinrt.2.3.1.nupkg) · [generator project](https://github.com/microsoft/CsWinRT). Open the package as ZIP. See embedded/ for C# source and build/ for generation targets. The project in src/Phonograph.WindowsMedia supplies projection settings using Windows SDK metadata 10.0.17763.57 at build time. |
| .NET 10.0.16 Windows app hosts | [dotnet/dotnet v10.0.16](https://github.com/dotnet/dotnet/tree/70751fcf866e05a69b085a8d9e233b5da81aef80) · [Windows licensing](https://github.com/dotnet/core/blob/main/license-information-windows.md). Runtime ZIPs are retrieved separately. |
| Microsoft.Web.WebView2 1.0.2903.40 | [Windows SDK bindings and loader](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40). See WINDOWS-PERMISSION.txt and the SDK license and NOTICE. The browser runtime is external. |
| ONNX Runtime and Managed 1.22.1, optional | [Microsoft ONNX Runtime v1.22.1](https://github.com/microsoft/onnxruntime/tree/89746dc19a0a1ae59ebf4b16df9acab8f99f3925) · [submodules](https://github.com/microsoft/onnxruntime/blob/89746dc19a0a1ae59ebf4b16df9acab8f99f3925/.gitmodules) |
| System.Numerics.Tensors 9.0.0, optional | [dotnet/runtime v9.0.0](https://github.com/dotnet/runtime/tree/9d5a6a9aa463d6d10b0b0ba6d5982cc82f363dc3/src/libraries/System.Numerics.Tensors) |

## 许可范围 / Scope

项目代码适用 GPLv3，有限附加许可见 WINDOWS-PERMISSION.txt。各依赖保留原有许可。完整版的六个模型由 Pablo Alonso 和 UPF 音乐技术研究组提供，按非商业、原样使用条件单独附带。模型许可不改变播放器源码许可。基础版不含模型。

The code is under GPLv3 only with the limited permission in WINDOWS-PERMISSION.txt. Dependency licenses remain in force. The full archive also contains six unmodified models by Pablo Alonso, distributed by MTG at Universitat Pompeu Fabra. These models are for non-commercial use only. See [UPF licensing](https://essentia.upf.edu/licensing_information.html), player/analysis/models/README.md, LICENSE.txt and the original JSON metadata. The standard archive has no models.

Windows ZIPs include notices under player/licenses, each libFLAC directory and, where applicable, player/analysis/licenses. Original dependency versions are listed in player/licenses/components.txt. For source builds see THIRD_PARTY.md and src/Phonograph.Analysis/models.sha256.
