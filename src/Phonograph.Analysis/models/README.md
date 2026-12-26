# 本地听感模型

模型来自 [Essentia Models](https://essentia.upf.edu/models.html)，由 Music Technology Group, Universitat Pompeu Fabra 发布。元数据列出的作者为 Pablo Alonso。此源码仓库只提供来源说明和[文件校验清单](../models.sha256)。按[构建指南](../../../BUILDING.md)提供本地文件后，构建会将校验过的权重、元数据和许可复制到本地工作进程目录。

| 模型 | 用途 |
| --- | --- |
| discogs-effnet-bsdynamic-1 | 同一段音乐的声音特征与 400 种风格的候选分数 |
| mood_relaxed-discogs-effnet-1 | 放松 |
| mood_aggressive-discogs-effnet-1 | 激烈 |
| mood_happy-discogs-effnet-1 | 欢快 |
| mood_sad-discogs-effnet-1 | 伤感 |
| mtg_jamendo_moodtheme-discogs-effnet-1 | 取 positive 一项表示积极 |

播放器独立实现频谱预处理，用 ONNX Runtime 在 CPU 上执行推理。听感取全曲窗口的平均值，风格显示平均分最高的三个不同候选。关于重采样、窗口和模型输入的实现见 MelReader.cs。替换模型、标签或改变特征算法时要同时更新 ListeningAnalysis.cs 的缓存版本。

## 来源与使用范围

© Universitat Pompeu Fabra. Music Technology Group (MTG). 模型作者 Pablo Alonso。

请选择与上表同名的六个 ONNX 权重及对应的 JSON 原件。原论文引用及数据集说明保留在 JSON 中。来源如下。

- [Discogs-EffNet](https://essentia.upf.edu/models/feature-extractors/discogs-effnet/)
- [Relaxed](https://essentia.upf.edu/models/classification-heads/mood_relaxed/) · [Aggressive](https://essentia.upf.edu/models/classification-heads/mood_aggressive/) · [Happy](https://essentia.upf.edu/models/classification-heads/mood_happy/) · [Sad](https://essentia.upf.edu/models/classification-heads/mood_sad/)
- [MTG-Jamendo MoodTheme](https://essentia.upf.edu/models/classification-heads/mtg_jamendo_moodtheme/)

如按非商业许可使用模型，请保留原件、署名、元数据、来源与许可。该条件仅针对相应模型资料。播放器代码采用 GPL-3.0-only。UPF 及模型作者未参与本播放器的发布或背书。

[MTG 于 2026 年 10 月 10 日修订了模型许可说明](https://github.com/MTG/essentia/commit/c6a28b0b7e540019a3676bd3322c8b94b06e66b1)，将 ND 更正为 SA。[UPF 许可页](https://essentia.upf.edu/licensing_information.html)和[模型目录说明](https://essentia.upf.edu/models/README.md)列出 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)。

[下载目录的许可文件](https://essentia.upf.edu/models/LICENSE)仍有 [CC BY-NC-ND 4.0](https://creativecommons.org/licenses/by-nc-nd/4.0/) 字样。请将完整原件保存为 LICENSE.txt。当前校验清单对应原始未修改的模型，按两种文本均允许的非商业原样分享条件准备。改编或商业用途需另行核实。
