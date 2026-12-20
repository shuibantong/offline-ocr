# 离线OCR（OfflineOCR）

纯本地、完全离线的中文 OCR + 版面理解工具，包含 **Windows 桌面端**（C# / WinForms / .NET Framework 4.8，Win7 SP1 x64 可运行）与 **Android 原生 App**（Kotlin）。

所有识别与版面推理都在本机 CPU 上完成，不联网、不上传图片或文字，也不依赖任何 WebView / Electron 套壳。适用于不想让文档数据传到互联网的人群。

## 下载（v1.0）

- Windows（Win7 SP1 / 10 / 11 x64）：[OfflineOCR-1.0-win7-x64.zip](https://github.com/shuibantong/offline-ocr/releases/download/v1.0/OfflineOCR-1.0-win7-x64.zip)
  解压后运行 `离线OCR.exe`，请保留 `models\`、`x64\` 目录
- Android（7.0+）：[OfflineOCR-1.0-debug.apk](https://github.com/shuibantong/offline-ocr/releases/download/v1.0/OfflineOCR-1.0-debug.apk)
  debug 签名，安装时需允许「未知来源」
- 全部版本：[Releases](https://github.com/shuibantong/offline-ocr/releases)

## 截图

> 截图中的示例文档为虚构内容，不含任何真实单位与个人信息。

**Windows 端**

| 主界面（左侧原文预览 / 右侧结构分析） | 识别历史（查看、复制、导出 Word、删除、清空） |
| --- | --- |
| ![Windows 主界面](docs/screenshots/pc-main.png) | ![Windows 识别历史](docs/screenshots/pc-history.png) |

**Android 端**

| 主界面 | 识别结果 |
| --- | --- |
| ![Android 主界面](docs/screenshots/android-main.png) | ![Android 识别结果](docs/screenshots/android-result.png) |

| 发送到电脑（状态可见、可选历史/剪贴板） | 识别历史 |
| --- | --- |
| ![Android 发送窗口](docs/screenshots/android-send.png) | ![Android 识别历史](docs/screenshots/android-history.png) |

## 功能

- **离线 OCR**：PP-OCRv6（ONNX Runtime，CPU 推理），支持中英文混排
- **版面理解**：CDLA 版面模型 → 区域分类 → 多栏阅读顺序重排 → 标题分级 → 表格 / 插图抽取
- **多页 PDF**：安卓端用系统 `PdfRenderer` 逐页渲染识别（单次上限 20 页，超限弹窗确认；PC 端支持整份 PDF）
- **导出**：Word（`.docx`，含插图）/ Markdown / JSON
- **识别历史**：双端都有历史列表，可查看全文、复制、导出 Word、删除单条、清空
- **局域网互传**：双端 TCP 直连 + 配对令牌，文字与文件互传，安卓端发送窗口可见连接 / 发送状态，支持从识别历史或剪贴板取内容
- **平台**：Windows 7 SP1 / 10 / 11（x64）；Android 7.0+（minSdk 24）

## 目录结构

```
models/                     PC 端使用的 ONNX 模型（PP-OCRv6 检测/识别、CDLA 版面）
assets/                     图标等静态资源
src/pc/OfflineOCR/          Windows 桌面端（WinForms）
  Core/                     OCR、版面分析、阅读顺序、导出（docx/md/json）、互传协议
  UI/                       主窗体、识别历史、互传聊天等界面
src/android/app/            Android 原生工程（Kotlin）
  src/main/java/com/offlineocr/
    core/                   OcrDocument 模型、版面检测、阅读顺序、导出、历史存储
    ocr/                    ONNX 推理与识别管线（PDF 逐页在 OcrPipeline/PdfSource）
    net/                    局域网互传（NetLink、协议、聊天存储）
    ui/                     主界面、结果页、发送窗口、识别历史
  src/main/assets/models/   安卓端内置模型
tools/                      辅助脚本
```

## 构建

### Windows 桌面端

需要 .NET SDK（可构建 `net48`）与 .NET Framework 4.8 目标包：

```powershell
dotnet build src\pc\OfflineOCR\OfflineOCR.csproj -c Release
```

产物：`src\pc\OfflineOCR\bin\Release\net48\win-x64\离线OCR.exe`，运行目录需包含 `models\`（构建时会自动复制）与 `x64\pdfium.dll`。

### Android 端

需要 JDK 17、Android SDK 与 Gradle 8.13：

```bash
gradle assembleDebug
```

> 注意：AGP 不接受含中文的工程路径，构建前请把 `src/android` 复制到纯英文路径（例如 `C:\ao\android`）再执行。

## 模型与第三方组件

- `models/ppocrv6-small`、`models/ppocrv6-tiny`：来自 PaddleOCR 的 PP-OCRv6 检测 / 识别模型（Apache-2.0）
- `models/layout/layout_cdla.onnx`：CDLA 版面分析模型（Apache-2.0）
- PDF 渲染：Windows 端使用 PDFium（`x64/pdfium.dll`）；Android 端使用系统 `android.graphics.pdf.PdfRenderer`

模型与第三方组件的许可遵循其原始项目（Apache-2.0），与本源码的 MIT 许可相互独立。

## 开发说明

本项目的需求梳理、方案设计、编码实现、联调与测试，均借助 AI 编程助手 **TraeCode** 完成；代码、README 与截图由 AI 生成，并逐项在 Windows 与 Android 真机 / 模拟器上实测后定稿。项目以 MIT 协议开源，供学习与二次开发参考。

## 许可

本源码采用 [MIT](LICENSE) 许可。
