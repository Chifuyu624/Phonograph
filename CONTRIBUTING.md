# 参与 Phonograph · Contributing

第一次参与可以从一条翻译、一个可复现的问题或一项测试开始。提交前请阅读[构建指南](BUILDING.md)。

| 想做什么 | 从哪里开始 |
| --- | --- |
| 修改翻译 | `src/Localization/player.json`、`source.json`。键为简体中文，译文顺序为英语、繁体中文、日语、韩语。保留占位符 |
| 调整界面 | `src/Phonograph.App/wwwroot` 和 `src/Shared/WindowPalette.cs` |
| 排查播放或标签 | `src/Phonograph.Core/Audio`、`Library` 和 `src/Phonograph.LibraryTest` |
| 改进音源分析 | `src/Phonograph.SourceCheck`、`src/Phonograph.SourceCheck.Desktop` 和 `dev-source-check` |
| 调整听感推理 | `src/Phonograph.Analysis`。勿提交模型、私人数据或推理缓存 |
| 修改选歌请求 | `src/Phonograph.RequestTest`。用模拟服务验证，不需要付费账户 |

1. 从当前主分支创建自己的分支，尽量一次只解决一个问题。
2. 运行 `pwsh -File .\build.ps1 -Verify`。如果无法运行，说明原因及已做的验证。音频问题请注明操作系统、输出模式、设备和复现步骤。发生异常噪音请立即停止播放。
3. 提交 Pull Request，说明用户能看到的变化和验证方法。截图用虚构数据。请勿上传设备序列号、密钥、用户路径、完整日志、个人曲库、歌曲、歌词或未获许可的图片。
4. 请只提交有权按 [GPL-3.0-only](LICENSE) 授权的原创改动。引用第三方内容时请注明来源和适用许可，保留原有声明。

## English

Small fixes, translations and reproducible tests are welcome. Open a focused pull request explaining the change and how you tested it. The JSON translation arrays are ordered English, Traditional Chinese, Japanese and Korean. Keep all format placeholders. Use synthetic fixtures and redact private information. Only submit changes you are authorized to contribute under GPL-3.0-only. Identify any third-party content and its license.
