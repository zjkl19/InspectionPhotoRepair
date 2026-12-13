# 巡检照片修复 · InspectionPhotoRepair

适用于检测报告中打不开、出现灰块或彩条、只显示上半幅的 JPEG 照片。原片只读，检测与修复在本机完成。恢复副本保留文件名，可逐张对照、批量打包，并单独保存检测清单。

## 能修复哪些损坏？

| 常见表现 | 可尝试的恢复方式 | 局限 |
| --- | --- | --- |
| 拍摄或复制后文件打不开，提示文件尾不完整 | 逐块验证通过且只缺 JPEG 结束标记时，补齐标记 | 保留原分辨率，但不能找回被截掉的像素 |
| 能看缩略图，大图却灰屏、有彩条，或报告软件解码报错 | 从同一文件中提取相机保存的完整大预览 | 需要特定的双图 MPF 索引和有效预览，清晰度可能降低 |
| 上部清晰，下部花屏或中断 | 仅提取首个损坏位置之前连续可读的完整区域 | 可能丢失底部和两侧；勾选“保留全宽”可减少裁边 |

**不能修复**拍摄时的失焦、抖动、曝光问题，不能凭空补回缺失画面。零字节文件、关键头信息损坏、有效数据不足时，应重取相机原片。程序不修复压缩包本身，不支持把其他格式改名为 JPG 来恢复。

常见 8 位顺序基线 JPEG 可逐块检查。渐进式和带重启标记的 JPEG 只检查结构及系统解码，显示“正常”不代表所有细节都完好。用于报告前需人工复核病害位置、范围及清晰度。

## 使用

从 [最新正式版](https://github.com/zjkl19/InspectionPhotoRepair/releases/latest) 下载 Windows x64 便携包，解压后运行 `InspectionPhotoRepair.exe`。需要 Windows 10/11 x64 和 .NET Framework 4.7.2 或更高版本。

1. 拖入 JPG、JPEG、文件夹、ZIP 或 RAR。RAR 通过系统 `tar.exe` 读取，不支持时先解压再选择文件夹。
2. 对照原片和修复结果。相机预览可能降低分辨率；局部恢复可能去掉照片边缘，必要时选择“保留全宽”。
3. 默认只勾选已恢复项。导出 ZIP 时会回读核验；CSV 清单保存在 ZIP 旁边，包含本地路径，请勿随包外发。

详细限制和操作步骤见[使用说明](使用说明.txt)。

## 更新与隐私

从 v1.1.0 起，默认在启动后向 [GitHub 最新正式版接口](https://api.github.com/repos/zjkl19/InspectionPhotoRepair/releases/latest) 发起一次匿名查询。仅在有新版时提示，不会自动下载或运行安装程序。访问 GitHub 需要联网，不发送照片、路径、文件名或检测清单。断网不影响照片处理。

首页或“关于与更新”可取消“启动时自动检查更新”。选择按 Windows 用户保存在 `%LOCALAPPDATA%\InspectionPhotoRepair\auto-check.txt`，跨版本生效。关闭后仍可手动检查。旧版本首次升级需自行下载新包。

## 构建与验证

使用 Windows、.NET 10 SDK、.NET Framework 4.7.2 目标包和 PowerShell 7。在仓库根目录执行：

```powershell
dotnet build .\tests\Regression.csproj -c Release
& .\tests\bin\Release\net472\Regression.exe --startup
& .\tests\bin\Release\net472\Regression.exe --updates
pwsh -File .\tools\Package.ps1
```

启动测试在后台加载主窗口和关于窗口，核对版本、版权及 EXE 属性。更新测试使用模拟响应，不需要联网。打包脚本在 `artifacts` 下生成并校验便携包，不覆盖已有版本。

完整照片回归依赖未入库的本地样本。顺序为：三张损坏原片的目录、另一张损坏原片、第一组的 RAR、45 张照片 ZIP、47 张正常示例照片的目录。不要提交现场照片、消息附件、报告、路径清单或测试截图。

## 版权

© 2026 福建省建筑科学研究院有限责任公司、福建省建筑工程质量检测中心有限公司  ·  作者：林迪南

自 v1.1.0 起，本项目采用 [MIT 许可证](LICENSE)。允许使用、修改、分发及商用，分发时须按许可保留版权和许可声明。第三方图标遵循 [Lucide 许可](Assets/Lucide-LICENSE.txt)。
