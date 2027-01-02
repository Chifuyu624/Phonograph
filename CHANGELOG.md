# Phonograph v0.1.0

首个正式版。相比公开的 rc.2，本版新增 MP3、未压缩 DFF、ASIO Native DSD 和频谱时间对齐，改进 DSF 尾帧处理、DoP 回退提示和 Native DSD 切回 PCM 的兼容性。

升级时请退出旧版，将新包完整解压到新目录。在设置中重新扫描音乐文件夹即可加入 MP3 和 DFF。已有 DoP 设置不会自动启用 Native DSD。

First stable release. Since rc.2, Phonograph adds MP3, uncompressed DFF, ASIO Native DSD and time-aligned spectrum comparison. This release improves DSF tail handling, DoP fallback messages and PCM recovery after Native DSD. Extract to a new folder and rescan to pick up MP3 and DFF files.

## Phonograph v0.1.0-rc.6-local

- **音源频谱对齐**　比较两个版本时，可在共享时间轴上手动输入偏移或使用波形对齐，频谱与分段热图按重叠片段取样；支持还原，并随离线 HTML 报告保存。
- **Native DSD 恢复**　修复在部分 ASIO 驱动（例如 BRAVO-HD）上播放 Native DSD 后切回 PCM 时误报“未确认驱动已恢复 PCM”的问题。现在会先退出 DSD 模式并恢复原 PCM 采样率，再重新校验通道类型和时钟；恢复失败时仍会停止输出并提示重连设备。

Source comparison now aligns two spectra on a shared timeline, using a manual millisecond offset or a measured waveform match. Averages and segment heatmaps use paired samples from the overlap; reset restores each full track, and exported HTML reports keep the alignment offline.

Fixed PCM recovery after Native DSD playback on drivers that keep reporting DSD channel type and clock until the original PCM rate is restored. Failed recovery still stops output and asks to reconnect the device.

## Phonograph v0.1.0-rc.5-local

- **ASIO Native DSD**　支持双声道 DSF、未压缩 DFF 的 DSD64、128、256 和 512。支持暂停、跳转和队列续播。同一驱动同一采样率的 Native 曲目切换时保留会话。
- **自动选择**　在「音频输出 → DSD 播放」分别确认 Native 和 DoP 上限。自动模式按 Native → DoP → PCM 顺序选择可用路径。输出面板显示实际格式和回退原因。默认仍为 PCM，已有 DoP 配置不会自动启用 Native。
- **兼容性**　主程序需要 32 位 ASIO 驱动。直通需要优先位完美和 100% 软件音量。先调低硬件音量，确认设备支持。驱动请求重置、停止响应或无法确认已恢复 PCM 时停止播放。

ASIO Native DSD now streams stereo DSF and uncompressed DFF at DSD64–512. Auto tries Native, DoP and PCM in order, using separately confirmed limits. Existing DoP preferences stay intact. Check the output panel for the active format and fallback reasons.

## Phonograph v0.1.0-rc.4-local

- **DFF**　重新扫描曲库即可导入。未压缩 DFF 支持播放、进度定位、音源分析和听感分析。可读取 DIIN 和 ID3 标签。DST 压缩的 DFF 可以入库，暂不支持播放。
- **DSD 直通诊断**　转为 PCM 时，打开播放栏的输出面板查看所需的 DoP 载波和实际回退原因。区分自选上限、ASIO 驱动拒绝采样率和查询失败。仅在设备明确支持对应的 DoP 规格时选择该档。

Rescan music folders to import DFF. Uncompressed DFF supports PCM playback, seeking, DoP, source analysis and local mood analysis. DST-compressed files are indexed only. The output panel now explains DoP fallback, including the required carrier rate, configured limit and ASIO rate checks.

## Phonograph v0.1.0-rc.3-local

- **MP3**　补读 ID3 标签、内嵌封面和歌词，显示码率。改进可变码率文件的进度定位，单声道录音通过左右声道播放。音源分析仅展示解码频谱。
- **DSF 直通**　修复部分双声道 DSF 因每声道采样数不能被 8 整除而回退到 PCM 的问题。保留全部有效采样，仅在输出的最后一帧补齐 DSD 静音。设备仍需支持对应的 DoP 载波。

MP3 playback now supports ID3 metadata, embedded artwork and lyrics, VBR seeking and dual-channel playback of mono tracks. DoP retains partial bytes at the end of stereo DSF recordings and pads the final frame with DSD silence. The original files stay untouched.

## Phonograph v0.1.0-rc.2

Windows 10 / 11 x64 · Windows 预发布版

- **开箱使用**　解压后打开顶层 Phonograph.exe。启动器复用本机 x86 和 x64 的 .NET 10 桌面运行时。只有用户确认后才会从微软下载缺失部分，支持[离线 ZIP](BUILDING.md#windows-启动器验证版)。
- **缺少组件时**　缺 WebView2 可从启动页直接获取微软安装程序，装好后自动进入播放器。完整版缺少 Visual C++ x64 时会在听感设置中提示，不记为歌曲分析失败。普通播放与手动标记仍可用。
- **测试和更新**　先退出旧版并解压到新目录。普通启动沿用当前用户的曲库和设置。Test-Phonograph.cmd 将试用资料与日志放在独立目录中。
- **许可与依赖**　改用构建时生成的媒体控制接口。附上[有限的 Windows 组件许可](WINDOWS-PERMISSION.txt)、[依赖源码位置](SOURCES.md)与第三方声明。

The Windows launcher now reuses installed .NET 10 desktop runtimes and asks before fetching missing files. Offline ZIP files are supported. Missing WebView2 and Visual C++ x64 dependencies have separate recovery instructions. Use Test-Phonograph.cmd for a separate profile. See [source locations](SOURCES.md), [Windows permission](WINDOWS-PERMISSION.txt) and [third-party notices](THIRD_PARTY.md).

## Phonograph v0.1.0-rc.1

首个开源候选版 · First open-source release candidate

## 中文

这一版面向 Windows 10 / 11 x64。源码采用 [GPL-3.0-only](LICENSE)。原有的专辑、艺术家、歌单、收藏和星级评分都可以继续使用。

- **本地播放**　WASAPI 共享、WASAPI 独占和 ASIO。设备和驱动支持时可使用 DoP 播放 DSD。主播放器使用 32 位 ASIO 驱动。
- **音源分析**　在单曲菜单里查看频谱，或选中两首歌比较不同版本。频谱中的截止点只提供复核线索。
- **选歌与听感**　可使用本地条件、手动听感和选配的模型服务。源码包不附带自动听感模型。需要自动听感分析时，请按[构建指南](BUILDING.md)指定本地模型目录。
- **安装与反馈**　增加 Windows 本机构建入口，在「设置 → 高级 → 关于 Phonograph」显示版本号。程序目录附有第三方组件清单和许可声明。

**首次使用**　完整解压，在可写目录双击 `Build-Phonograph.cmd`。首次构建需要网络，结束后打开 `Phonograph\Phonograph.exe`。请保留整个程序目录。

**升级提示**　关闭旧版再打开新版。正常启动会使用本机现有的 Phonograph 设置、曲库和歌单。需要分开试用时请按[构建指南](BUILDING.md)使用独立资料目录。不要把测试资料和个人日志提交到公开仓库。

## English

This Windows x64 candidate includes WASAPI and ASIO playback, DoP on compatible devices, local library and playlist management, manual mood labels and the source analyzer. The player needs an x86 ASIO driver. Frequency cutoffs are clues for review, not proof of upsampling.

Extract all files and run `Build-Phonograph.cmd` with an internet connection. Open `Phonograph\Phonograph.exe` when ready. Keep the application folder intact. Optional mood models are external to this source archive. See [BUILDING.md](BUILDING.md) for model setup and isolated test profiles.

Close older builds before starting. Normal launches reuse existing local data. Settings → Advanced → About Phonograph shows the build version. The output includes a component inventory and third-party notices.
