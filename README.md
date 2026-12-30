# Phonograph

[简体中文](README.md) · [English](README.en.md)

一款免费的 Windows 本地音乐播放器。把自己的音乐文件夹加进来，按专辑、艺术家和歌单听歌。接上独立解码器后，可以在播放栏切换 WASAPI 共享、WASAPI 独占和 ASIO，兼容设备还可选择 ASIO Native DSD 或 DoP 直通。

**[下载与版本说明](https://github.com/Chifuyu624/Phonograph/releases)** · [第一次运行](#第一次运行) · [常见问题](#常见问题) · [反馈问题](https://github.com/Chifuyu624/Phonograph/issues/new/choose)

Windows 10 / 11 x64 · 五种界面语言 · [GPLv3](LICENSE) · [构建指南](BUILDING.md) · [参与开发](CONTRIBUTING.md) · [第三方声明](THIRD_PARTY.md)

![Phonograph 首页，左侧是资料库和自建歌单，右侧是专辑推荐与最近播放](docs/library.png)

*界面截图使用虚构的曲库与播放记录。*

## 下载哪个文件

打开 [Releases](https://github.com/Chifuyu624/Phonograph/releases)，展开对应版本的 **Assets**。可用文件以该版本的附件为准。rc.1 仅提供源码。

| 文件名结尾 | 适合谁 |
| --- | --- |
| **`-windows.zip`** | 日常听歌。包含播放、曲库、歌单、音源分析、手动听感和按条件选歌。 |
| **`-windows-full.zip`** | 希望自动分析听感和风格的个人用户。额外附带六个[仅供非商业使用的模型](src/Phonograph.Analysis/models/README.md)，推理在本地 CPU 完成。 |
| `-source.zip` | 想自行编译或修改代码的用户。另见[依赖源码与版本](SOURCES.md)。 |

## 日常听歌

- **听 MP3 老歌**　读取 ID3 标签、内嵌封面和歌词，支持固定和可变码率。升级后会在后台补读旧曲库里的 MP3。音源分析可查看解码频谱，跳过升频和位深判断。
- **播放 DSD**　支持 DSF 和未压缩 DFF。升级后请重新扫描音乐文件夹以收录 DFF。DST 压缩文件目前只能入库。双声道 ASIO Native 支持 DSD64 到 DSD512。DoP 支持 DSD64、128、256，分别需要 176.4、352.8、705.6 kHz 的载波。实际可用规格取决于驱动和设备。
- **选择直通方式**　开启「优先位完美播放」，选择指定的 ASIO 驱动后，在「DSD 播放」中选 Native、DoP 或自动。自动模式按各自上限先试 Native，再试 DoP。指定的 WASAPI 独占设备可选 DoP。直通需要 100% 软件音量，不满足条件时转为 PCM，原因见输出面板。驱动未能从 DSD 恢复到 PCM 时，播放器会停止输出。
- **整理收藏**　批量补充艺术家、合并不同写法的专辑和艺术家、设置封面。修改保存在本机，保留原有音乐文件。
- **安排下一首**　右键插入下一首或追加到队尾，拖动调整顺序，在队列中查看播放历史。
- **看歌词**　点击播放栏封面进入沉浸播放。可以导入自己的 LRC 或 TXT，手动调整同步时间。
- **从收藏里选歌**　试试输入「来 15 首四星以上的歌，跳过最近 7 天听过的」。本地解析无需账号。开启本机听感分析后，还能按放松、欢快等感受筛选，结果可以手动修正。

## 比较同一首歌的两个版本

手头有一份 CD 抓轨和一份高采样率文件？按住 Ctrl 选中两首，右键打开「音源分析」。在同一张图上叠加频谱，放大感兴趣的频段。对于可对齐的版本，还可以查看两段波形的相似程度。也可以从「设置 → 资料库」开始全库分析，再逐首查看「需要复核」的原因。

![测试用的 DSD128 信号在 21.5 kHz 附近出现明显衰减](docs/source-analysis.png)

*图中的信号由测试程序生成。* 录音设备、母带滤波、不同版本的后期处理都可能影响频谱。单个截止频率不能证明升频，超声区的噪声也不能证明原生 DSD。分析在本机进行，保留原始文件。导出报告可能包含文件名和歌曲信息，分享前请检查。

## 从源码开始

在 Windows 10 或 11 x64 上，先解压全部文件，再双击 [Build-Phonograph.cmd](Build-Phonograph.cmd)。首次构建需要联网。缺少 .NET 10 SDK 时，脚本会从微软下载约 290 MiB，校验后解压到项目里的 `.work`，无需全局安装。完成后打开 `Phonograph` 目录里的 `Phonograph.exe`。

音源分析随默认构建提供，自动听感分析需单独准备模型。详见[构建指南](BUILDING.md)和[版本说明](CHANGELOG.md)。

## 第一次运行

1. 完整解压 Windows 包，双击**最外层的 Phonograph.exe**。启动器需要 .NET Framework 4.8，首次缺少两套 .NET 10 桌面运行时时，会询问是否从微软下载约 140 MiB。也可[离线准备](BUILDING.md#windows-启动器验证版)。缺少 WebView2 时，点击下载并运行安装程序，播放器会自动继续启动。
2. 在欢迎页或「设置 → 外观 → 界面语言」选择简体中文、English、繁體中文、日本語或 한국어。较早的试用包没有语言选择和音源分析。
3. 点击「添加音乐文件夹」。建议先用一个小目录试播。默认使用 WASAPI 共享，软件音量 25%，DSD 默认转为 PCM。
4. 如果需要独占输出，点击底栏的输出方式。主程序是 32 位，ASIO 需要能供 32 位应用使用的驱动。首次直通前请先调低硬件音量、摘下耳机，按设备和驱动实际支持的规格设置上限。直通时用硬件控制音量。

<details>
<summary>查看第一次打开时的界面</summary>

![首次打开，点击添加音乐文件夹](docs/welcome.png)

</details>

## 常见问题

**已经有 .NET，为什么还提示下载？** 播放器使用 x86，音源分析和可选的听感分析使用 x64。需要对应架构的 Desktop Runtime 10.0.16 或更高的 10.0 正式补丁版本。启动器会复用检测到的系统安装和已准备的本机缓存。

**更新后曲库还在吗？** 先退出旧版，再解压到新目录。正常启动会沿用当前 Windows 用户的曲库和设置。想用独立资料测试，双击 `Test-Phonograph.cmd`。请勿把运行过的目录重新打包分享。

**听感分析无法启动？** 基础版可手动标记。完整版如提示缺少 Visual C++ x64，点击提示下方的下载按钮，运行微软安装程序后点「重试」。播放器可以继续使用。

**遇到 Windows 的发布者提示？** 本项目目前未给可执行文件签名。请从项目的 Releases 下载，与同一版本的 `SHA256SUMS.txt` 核对。若有疑问先暂停运行。

## 联网与隐私

准备好运行环境后，本地播放、曲库管理和本机听感分析无需在线服务。软件包不包含音乐、第三方歌词或专辑封面。

- 自动查找歌词和封面默认关闭。手动查找或开启相应功能后，客户端按需向 [LRCLIB](https://lrclib.net/) 或 [MusicBrainz](https://musicbrainz.org/) 提交歌名、艺术家、专辑等查询字段或记录编号。封面来自 [Cover Art Archive](https://coverartarchive.org/) 及其图片托管服务。
- 手选在线歌词默认记住版本和校时。即使关闭自动查找，之后仍可能按编号联网读取。可用「恢复本地」解除关联。手动保存的封面留在本机。
- 匹配时不会上传音频、文件路径、整个曲库或播放历史。第三方服务会接收连接所需的网络信息。作品权利归各自权利人，请在获得许可或法律允许的范围内使用。
- 模型解析单独配置。点击「发送解析」后，输入的文字和规则说明会发给你选择的服务商，可能产生费用。请勿在请求中填写私人资料。

## 反馈与联系

欢迎用您的语言在 [Issues](https://github.com/Chifuyu624/Phonograph/issues/new/choose) 反馈问题。播放异常请注明版本、输出方式、设备、文件格式和复现步骤。遇到爆音请先停止播放，无需反复尝试。

发现翻译有歧义或文字被截断，欢迎[反馈界面翻译](https://github.com/Chifuyu624/Phonograph/issues/new?template=translation.md)，写下所在页面、界面语言和原文即可。

服务方可提供服务名称、客户端版本、请求时间与时区、状态码。内容权利或署名问题请提供公开链接或记录编号及希望处理的事项，需要私下沟通时可先请求非公开联系渠道。

**Issues 公开可见。** 请勿提交密钥、验证码、完整日志、个人文件路径、音频、歌词、未经授权的图片或私人权属材料。

本机听感分析可使用 Pablo Alonso 和 Universitat Pompeu Fabra 音乐技术研究组发布的 [Essentia Models](https://essentia.upf.edu/models.html)。仓库不含这些权重，适用许可见[模型说明](src/Phonograph.Analysis/models/README.md)。

## 许可

Windows 构建适用 [GPLv3 第 7 条下的有限附加许可](WINDOWS-PERMISSION.txt)，范围仅限所列微软组件与有权授予许可的项目代码。[本地验证方式](BUILDING.md#windows-启动器验证版)。

Phonograph 的项目代码可按 [GNU GPL 第三版](LICENSE)使用、修改及再分发，不附带任何担保。第三方库、可选模型及商标适用各自的条款。源码许可不追溯更改历史试用包的授权状态。

ASIO is a registered trademark of Steinberg Media Technologies GmbH.
