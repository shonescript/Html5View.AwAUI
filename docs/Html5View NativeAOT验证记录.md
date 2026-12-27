# Html5View NativeAOT 验证记录

## 2026-12-27 项目改名和主题回归

在同一台 Windows x64 主机上按下文的 SDK 库设置运行 `.\Verify-G3Release.cmd`。本次按已批准的还原图检查 13 个项目。仅 `Shone.Html5View` 直接引用 SharpH26X 0.5.0，SharpMP4Common 0.5.0 随它传递引入。桌面示例入口为 `samples/Shone.DemoBrowser/Shone.DemoBrowser.csproj`，发布检查按现有 `Movie/`、`SimdCodecs/` 子目录核对许可。

`artifacts/g3-release-20261227-094339-285f633e/` 中 1 次锁定还原、6 次发布和 50 次运行均返回 0。裁剪版和 NativeAOT 版均通过浏览器主题检查，复核了 341 个发布文件的 SHA-256。总脚本按约定返回 2，`STATUS.txt` 为 `INCOMPLETE`。仍缺外部屏显跟踪、完整 B1–B9 配对数据、进程内存和长稳记录。

完整预检副本的 `DemoPage1.cs` 中观测行样式类为 `row`，工作区随后恢复为 `entry row`。在最新源码上另行运行 `.\Verify-G3Release.cmd --smoke`，两版 Demo 均返回 0。证据位于 `artifacts/g3-release-20261227-094859-bbc3066b/`，已核对 363 个仓库输入文件和 118 个发布文件的哈希。

## 2026-12-26 验证记录

2026-12-26 在 Windows x64 上完成裁剪与 NativeAOT 发布和运行预检。两套产物均通过。完整 G3 发布验收仍缺外部屏显跟踪、B1–B9 全套配对数据、进程内存和长稳记录。

### 发布与运行

基线为 `88368a27d7c7` 加本轮验证入口调整。Jaunt.X 固定在 `61d274150c98`。本机使用 Windows 10.0.22621、.NET SDK 11.0.100、MSVC 14.52.37025、Intel UHD Graphics 和硬件 D3D11。

| win-x64 程序 | NativeAOT EXE 大小 | 裁剪版、NativeAOT 版各自的主脚本结果 |
| --- | ---: | --- |
| Shone.Html5View.Demo | 27.15 MiB | 1/1，窗口启动、跨文档点击、脚本更新和关闭 |
| Shone.Html5.Checks | 26.20 MiB | 10/10，G2、G3、浏览器外壳、G4 各项和生命周期 |
| Shone.Html5.GpuProbe | 26.63 MiB | 14/14，G3 十项和 G4 表格、Grid、文档流、嵌套 |

主脚本的 1 次锁定还原、6 次发布、50 次运行共 57 条子命令均返回 0。还原和发布日志未发现警告或错误。核对了 331 个发布文件的 SHA-256。三个原生 EXE 的 PE 头均为 x64，CLR 目录为空，未直接导入 CoreCLR、JIT、hostfxr 或 hostpolicy，各自发布目录内均无 DLL。系统媒体和 WebView2 对照功能仍使用本机组件。

### 补充检查

- 两版分别与独立的 Release WebView2 探针对照同一离线文档，DPR 1.25，各 13/13 组快照的页面状态、帧标记和采样像素匹配。两版 Demo 的 `--webview-smoke` 均通过，覆盖本机回环导航、空白页、菜单遮挡、重挂载和切回 Html5View。两版间的 4 对 G3 Demo 回读图和 3 对 WebView2 截图逐对 SHA-256 一致。
- 两版的无头输入、Canvas、GPU 和 `--js-to-html` 检查通过。10,000 个矩形的像素差为 0，连续 3,600 次空闲推进没有视口重绘。生命周期检查各完成 100 次循环，取消 100 个请求，滞留文档数为 0。
- 另在隔离副本中使用临时 NativeAOT 媒体探针，复用 Demo 和控件源码，替换程序入口。12 个图片样本的尺寸、RGBA 和格式识别正确，错误 MIME、截断数据和越界帧均被拒绝。媒体能力协商 8 个正反例通过。用模拟 HTTP 响应和真实 Win32 后端静音播放 MP4 与 fMP4，分辨率分别为 1280×720、640×360，播放时钟均推进。未核验公网媒体、视频像素、音频输出、声画同步及完整时长播放。

快照反映离屏回读结果。未据此评定实际屏显帧率、尾延迟、掉帧率或长期内存占用。本轮只覆盖 `win-x64`。

### 排障与复现

1. 旧发布脚本对所有项目一律排除 WebView。依照现有项目引用和 `BuildAudit`，仅允许裁剪版 Demo、Checks 携带对照所需的三个 AwAUI WebView 程序集。新增核心、控件和 GPU 探针还原图检查，以及 SimdCodecs 和 SharpH26X 许可文件检查。复核发布还原图，SharpH26X 与 SharpMP4Common 仅由 Demo 引入，未引入 SharpMP4。
2. 当前 DemoPage 已移除旧检查依赖的 `next` 和 `details`。窗口检查现在滚动到 `dyn-btn`，检查初始化计数为 1、指针点击后计数和冒泡均为 2，再切回 G3 页面复查。浏览器检查同步现有可信脚本、资源上限和 HTTP 错误正文处理，仍检查传输失败、取消和过期响应。未修改产品渲染、网络权限或验收门槛。
3. 本机首次原生链接因缺少 `advapi32.lib` 报 LNK1181。用 `dotnet nuget verify --all` 核验官方 `Microsoft.Windows.SDK.CPP.x64 10.0.26100.7705` 的 Microsoft 和 NuGet.org 签名，仅向本次构建进程提供 x64 链接库。项目未增加包引用，主工作树 11 个锁文件的哈希与运行前一致。

在有交互桌面、MSVC 和完整 Windows SDK 的机器上，从仓库根目录运行 `.\Verify-G3Release.cmd`。本机缺少 SDK 库时可在临时 PowerShell 会话中复用已核验的本地工具目录。

```powershell
$sdk = (Resolve-Path 'artifacts/aot-88368a2-my4ba21u/sdk/c').Path
$env:LIB = "$sdk\um\x64;$sdk\ucrt\x64;$env:LIB"
.\Verify-G3Release.cmd
```

无参数运行时，脚本在预检完成后写入 `STATUS.txt` 的 `INCOMPLETE` 并返回 2，保留完整 G3 验收要求。子命令失败时脚本返回 1，查看 `failure.log`。`--smoke` 仅发布并运行两版 Demo，成功时返回 0。

### 本机证据

- `artifacts/g3-release-20261226-191348-51e3e746/` 保存输入与发布清单 `environment.txt`、`STATUS.txt`、各命令日志及 `publish/` 下的六套产物。
- `artifacts/aot-88368a2-my4ba21u/` 保存 `commands.csv`、`native-pe.csv`、`snapshots.csv`、`sdk-verify.txt`、锁文件哈希、`g2-{aot,trim}/`、`webview-{aot,trim}/` 和 `play-aot.summary.txt`。这些目录为本机生成物。
