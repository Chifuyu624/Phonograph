# Phonograph v0.1.0-rc.1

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
