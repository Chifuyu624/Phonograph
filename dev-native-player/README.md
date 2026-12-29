# Native DSD 本机试听验证版

本程序独立于日常播放器，不读取曲库、API 密钥或播放器设置。它只打开手动选中的本地双声道 DSF 或未压缩 DFF，最多预读 12 秒，不会修改文件。依赖 32 位 ASIO 驱动。没有安装或更新驱动的功能。

## 验证步骤

1. 退出其他播放器。将硬件音量调到最低，先摘下耳机。第一次验证请先断开耳机或将耳放静音。
2. 选择确实支持 Native DSD 的设备驱动。用飞傲 KA17 时选择 FiiO ASIO Driver。不要使用转接驱动。
3. 选择熟悉的 DSD64 或 DSD128 文件。可以在播放前拖动片段起点。
4. 先点「只验证，不播放」。此步骤临时切换设备模式、协商采样率、建立双缓冲并写入 DSD 静音，随后释放并核对 PCM。不会调用 ASIOStart。
5. 确认检查通过后，点「试听片段」。核对硬件面板是否显示对应的 DSD 档位。软件音量不参与。按 Esc 或「停止」结束，耳机保持摘下，确认正常后再谨慎调整硬件音量。
6. 可分开测试暂停、继续、结束后重新播放，以及更高档位。切换曲目或驱动前先停止。若听到异常噪声，立即停止。若程序提示恢复失败，保持静音，退出验证版，重新连接设备并确认状态。

请记录设备型号、驱动版本、文件类型、DSD 档位、面板显示和出错环节。请勿附上音乐文件、私人路径或完整日志。

## 开发范围

- 支持 DSD64/128/256/512，单比特每字节 8 个采样，传输位序取自驱动通道类型。拒绝无法确认的格式、不同位序的左右通道、DST 压缩和多声道。
- DSD 通道使用独立缓冲区，起止和暂停填充 DSD 静音。回调不访问文件、不调用界面。失败后停止，无 DoP 或 PCM 播放回退。驱动模式切换后尝试恢复原始 PCM 采样率。
- 这是独立原型，未启用自动切歌、设备记忆或自动回退。未使用播放器正式版的输出通路。
- 实验结果仅适用于当前设备和驱动组合。通过采样率查询、建立缓冲区或触发回调均无法单独证明解码器锁定。

## 本机构建

在 Windows x64 上使用 .NET 10 SDK，从仓库根目录运行以下命令。使用 --self-test 只测试模拟驱动，不初始化实际设备。

```powershell
dotnet publish dev-native-player -c Release -r win-x86 --self-contained true -o .work/native-lab
$lab = Resolve-Path .work/native-lab/Phonograph.NativeLab.exe
Start-Process -FilePath $lab -ArgumentList '--self-test .work/native-lab/test.txt' -Wait -WindowStyle Hidden
Get-Content .work/native-lab/test.txt
```

此自包含构建限本机验证。给其他人查询设备能力请使用 dev-native-dsd 中的独立检测工具。
