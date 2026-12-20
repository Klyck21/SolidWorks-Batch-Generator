# SOLIDWORKS 标准件批量生成器

把一个可编辑的零件母模型和一张 CSV 规格表放在一起，按行改尺寸、重建，输出可以单独使用的 `.SLDPRT` 文件。适合批量制作圆环、垫圈、法兰、紧固件等系列零件。

**[下载 Windows x64 版](https://github.com/Klyck21/SolidWorks-Batch-Generator/releases/latest)**　·　[三行示例表](examples/DemoRing.csv)　·　[MIT 许可证](LICENSE)

这是一个通过 SOLIDWORKS COM 接口工作的独立 Windows 桌面程序。已在 SOLIDWORKS 2020 x64 上实测。需要本机已安装并可正常运行 SOLIDWORKS，以及 .NET Framework 4.8。首次使用请选择可写的本地文件夹。

![用一个圆环母件生成三种规格的实测队列](docs/queue.png)

## 第一次跑通三个零件

1. 在 [Releases](https://github.com/Klyck21/SolidWorks-Batch-Generator/releases/latest) 的 **Assets** 中下载文件名含 `win-x64` 的 ZIP，完整解压。打开 SOLIDWORKS，确认可以新建零件。
2. 双击解压目录的 `Start-Generator.cmd`。启动脚本会从本机 SOLIDWORKS 安装目录找到两份 Interop DLL，复制到程序旁边后打开生成器。发布包不包含 SOLIDWORKS 或其 DLL。
3. 双击 `examples\CreateDemo.cmd`，用本机 .NET Framework 编译随包提供的小示例，按 CSV 首行新建圆环母件 `examples\DemoRing.SLDPRT`。已有同名文件时会停止，避免覆盖。示例尺寸只用于演示。
4. 在生成器主窗口点 **高速批量生成** → **选择并扫描**，选择 `examples`。把输出根目录设为一个新的空文件夹，点 **开始高速生成**。
5. 在输出目录的 `DemoRing` 子目录中打开三个零件，检查外径、内径和厚度。用相同输入及相同输出目录再运行一次，应显示跳过 3 件。

```csv
ConfigName,OuterD,InnerD,Thickness
DemoRing_20x10x2,20,10,2
DemoRing_30x16x3,30,16,3
DemoRing_40x22x4,40,22,4
```

如果脚本没有找到本机依赖，或电脑装了多个 SOLIDWORKS 版本，在解压目录打开命令提示符，传入你实际使用的安装目录。

```bat
Start-Generator.cmd -SolidWorksInteropDir "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS"
```

## 换成自己的母件

先在主窗口打开一个母件，点 **抓取尺寸**，核对驱动尺寸短名和单位。高速队列按相同目录、相同文件名配对，可以一次扫描多层目录。

```text
母件库/
├─ 圆环/
│  ├─ Ring.SLDPRT
│  └─ Ring.csv
└─ 法兰/
   ├─ Flange.SLDPRT
   └─ Flange.csv
```

| 项目 | 高速队列的约定 |
| --- | --- |
| 母件 | 自包含、无外部引用的单实体零件。运行前关闭同名母件。不同结构分开建模。 |
| CSV | UTF-8、英文逗号分隔，首行为表头。每行列数一致，不留空值。 |
| 文件名 | 每行提供一个 `ConfigName`，应是有效且唯一的 Windows 文件名。程序会补上 `.SLDPRT`。 |
| 驱动列 | 只写需要修改的尺寸短名，例如 `OuterD`。不区分大小写，每列须唯一匹配。方程式结果和说明文字不要放进导入表。 |
| 单位 | 长度用毫米，角度用度，数量用整数。小数使用英文句点。 |
| 输出 | 保留输入目录层级，再按母件名建子目录。日志在输出根目录的 `_logs` 中。 |

也可以从已准备好本机依赖的程序目录运行命令行队列。请用两个不同的目录。

```bat
SolidWorksTemplateBatchGenerator.exe --queue "D:\Parts\Masters" "D:\Parts\Output"
```

## 高速模式做了什么

- **复用母件**　每个母件使用一份独立临时副本，缓存驱动尺寸对象，同一母件的多行规格顺序生成。母件原文件不被改写。
- **减少界面刷新**　根据当前 SOLIDWORKS 会话减少图形和特征树更新。
- **逐件检查**　写入尺寸后重建，检查方程式状态、特征错误、驱动值回读及单实体条件。保存到临时目录，检查通过后移到正式目录。
- **暂停与重试**　可在当前行完成后暂停或取消。可选失败后重新打开副本再试。输出盘可用空间小于 2 GiB 时暂停。连续 3 个规格重试后仍失败会停止队列。

### 续跑前请确认数据版本

高速队列按**输出路径**判断是否已有文件。已有同路径文件大于 4,096 字节时会跳过，过小的文件会触发检查。它不会打开旧件判断几何是否正确，也不会自动识别跨标准等效件。

如果改了尺寸表、方程式或母件，请换一个版本目录重新出件。建议先检查最小、最大和结构分界处的规格，再跑全表。模型重建成功无法证明源表录入、工程选型或制造尺寸正确。

## 从源码构建

安装支持 SDK 风格项目的 .NET SDK、.NET Framework 4.8 Developer Pack，并准备本机 SOLIDWORKS 安装目录下的 `SolidWorks.Interop.sldworks.dll` 与 `SolidWorks.Interop.swconst.dll`。在仓库根目录用 PowerShell 执行下列命令，将路径替换成实际 DLL 所在目录。

```powershell
.\build.ps1 -SolidWorksInteropDir "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS"
```

默认产物在 `build\SolidWorksTemplateBatchGenerator`。若要调整队列逻辑，可从 [FastQueue.cs](src/SolidWorksTemplateBatchGenerator/FastQueue.cs) 和 [FastPart.cs](src/SolidWorksTemplateBatchGenerator/FastPart.cs) 开始读。

## 许可证和反馈

本仓库原创代码与示例采用 [MIT 许可证](LICENSE)。SOLIDWORKS 及其组件由用户自行安装。仓库不含标准原文、企业母模型和内部规格库。

如遇问题，欢迎通过 [Issues](https://github.com/Klyck21/SolidWorks-Batch-Generator/issues) 提供 SOLIDWORKS 版本、复现步骤和脱敏后的报错信息。请勿上传企业模型、内部路径或客户数据。
