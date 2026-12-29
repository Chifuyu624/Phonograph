# Third-party components

Phonograph's own code is licensed under [GPL-3.0-only](LICENSE). That grant covers the project code the contributors can license. Third-party materials retain their own terms. No affiliation or endorsement is intended.

| Component | Use and origin |
| --- | --- |
| [NAudio 2.2.1](https://www.nuget.org/packages/NAudio/2.2.1) | MIT. Windows audio including NAudio.Asio. No device driver or Steinberg SDK distribution is included in this tree. |
| [NLayer 3.1.1](https://www.nuget.org/packages/NLayer/3.1.1) | Managed MP3 decoder. Include the [MIT license and attribution](build/NLayer-LICENSE.txt). |
| [libFLAC 1.5.0](https://xiph.org/flac/license.html) | The build uses two unmodified Xiph libraries from the [official archive](src/Phonograph.Core/libFLAC/README.txt). Preserve [COPYING.Xiph](src/Phonograph.Core/libFLAC/COPYING.Xiph) with them. |
| [WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40) | Retain the SDK license and NOTICE for its components. The WebView2 browser runtime is separate. |
| [.NET for Windows](https://github.com/dotnet/core/blob/main/license-information-windows.md) | MIT and third-party notices, with Windows-specific exceptions. See the [component index](build/Windows-components.txt), [Windows SDK terms](https://learn.microsoft.com/en-us/legal/windows-sdk/license), [REDIST list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref) and [C#/WinRT notice](build/CsWinRT-LICENSE.txt). |
| [ONNX Runtime](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.22.1) | Optional worker. Retain the original MIT licenses and third-party notices for native and managed components and System.Numerics.Tensors. |
| [MTG models](src/Phonograph.Analysis/models/README.md) | Optional data files, not included or relicensed. The worker uses its own preprocessing code. No Essentia binary is bundled. |

ASIO® is a registered trademark of Steinberg Media Technologies GmbH. See [Steinberg's open-source licensing option](https://www.steinberg.net/developers/asiosdk-open/). The code uses the installed driver via NAudio. No right to use a third party's logo or claim certification is granted here.

The app can query [LRCLIB](https://lrclib.net/developers/terms), [MusicBrainz](https://musicbrainz.org/doc/MusicBrainz_API) and [Cover Art Archive](https://coverartarchive.org/). Song files, lyrics and artwork returned by services are not included. Respect service limits and content rights.

## Redistribution

For matching source locations and exact component versions see [SOURCES.md](SOURCES.md). Windows archives include notices in player/licenses and each libFLAC directory. The optional worker has its own licenses directory. For the separate data files in the full edition see player/analysis/models/README.md and LICENSE.txt. Source-tree links below and in the table above are relative to the project source archive.

The build script creates a local development directory. Before distributing binaries, review all components in that specific build, applicable exceptions and third-party terms. Provide the matching complete corresponding source, including build scripts, in a way allowed by GPLv3 §6. Include applicable license texts and notices and preserve recipients' rights. See the [limited Windows permission](WINDOWS-PERMISSION.txt) under GPLv3 §7. It grants no permission to redistribute third-party files.

The [C#/WinRT](https://github.com/microsoft/CsWinRT) 2.3.1 generator and embedded runtime are MIT licensed. Windows SDK metadata is a build input. The generated media projection is built locally. The launcher build uses framework-dependent app hosts and excludes the Microsoft .NET and Windows Desktop runtimes and SDK projections. Do not package any runtime cache, user profile or offline dependency folder.
