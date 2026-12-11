# 巡检照片修复 · InspectionPhotoRepair

供桥梁检测人员离线检查 JPEG 照片。原片只读，恢复副本保留文件名，可逐张对照、批量打包，并单独保存检测清单。

## 使用

从 [Releases](https://github.com/zjkl19/InspectionPhotoRepair/releases) 下载 Windows x64 便携包，解压后运行 `InspectionPhotoRepair.exe`。需要 Windows 10/11 x64 和 .NET Framework 4.7.2 或更高版本。

1. 拖入 JPG、JPEG、文件夹、ZIP 或 RAR。RAR 通过系统 `tar.exe` 读取，不支持时先解压再选择文件夹。
2. 对照原片和修复结果。相机预览可能降低分辨率；局部恢复可能去掉照片边缘，必要时选择“保留全宽”。
3. 默认只勾选已恢复项。导出 ZIP 时会回读核验；CSV 清单保存在 ZIP 旁边，包含本地路径，请勿随包外发。

程序不补画缺失内容。用于检测报告前须人工确认照片编号、病害位置、范围及清晰度。完整限制见[使用说明](使用说明.txt)。

## 构建与验证

使用 Windows、.NET 10 SDK、.NET Framework 4.7.2 目标包和 PowerShell 7。在仓库根目录执行：

```powershell
dotnet build .\tests\Regression.csproj -c Release
& .\tests\bin\Release\net472\Regression.exe --startup
pwsh -File .\tools\Package.ps1
```

启动测试在后台加载主窗口和关于窗口，核对版本、版权及 EXE 属性。打包脚本在 `artifacts` 下生成并校验便携包，不覆盖已有版本。

完整照片回归依赖未入库的本地样本。顺序为：三张损坏原片的目录、另一张损坏原片、第一组的 RAR、45 张照片 ZIP、47 张正常示例照片的目录。不要提交现场照片、消息附件、报告、路径清单或测试截图。

## 版权

© 2026 福建省建筑科学研究院有限责任公司、福建省建筑工程质量检测中心有限公司  ·  作者：林迪南

内部使用，保留所有权利。第三方图标遵循 [Lucide 许可](Assets/Lucide-LICENSE.txt)。
