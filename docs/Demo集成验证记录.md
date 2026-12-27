# Demo 窗口集成验证记录

## 2026-12-27 主题与项目改名回归

Windows 10.0.22621 x64，.NET SDK 11.0.100，Intel UHD Graphics 硬件 D3D11，WebView2 159.0.4402.78。

- 执行 `git submodule update --init --recursive`、`.\Verify-G4.cmd`，G1–G4 预检通过。锁定还原和 Release 构建零警告、零错误，G2 在 DPR 1.25 下的 13 组离线快照匹配。日志目录为 `artifacts/g1-2777-9498/`、`artifacts/g2-22470-281/`、`artifacts/g3-21841-12892/`、`artifacts/g4-25888-9801/`。
- 用 `dotnet tests/Shone.Html5.Checks/bin/Release/net11.0/Shone.Html5.Checks.dll` 分别运行 `--browser-shell` 和 `--g3-demo`，两项通过。检查覆盖系统主题切换、自定义样式及恢复、浅色和深色高对比度、显式网页颜色、默认文字和链接、首帧脚本与媒体查询。两页标题、段落和所测提示文字的对比度至少为 4.5∶1。
- `artifacts/browser-shell/` 中的 `demo-page2-{light,dark}.png`、`docnode-page-{light,dark}.png` 为软件渲染截图，使用系统字体。离线测试未下载 html2 远程 Logo，图中保留了加载失败时的替代文本。
- 直接运行 `samples/Shone.DemoBrowser/bin/Release/net11.0/Shone.DemoBrowser.exe` 的 `--smoke` 和 `--webview-smoke` 均返回 0，见 `desktop-smoke.log`、`webview-smoke.txt`。窗口必须能绘制，隐藏启动会导致指针测试超时。
- 额外运行 `tests/Shone.Html5View.Tests` 和 `tests/Shone.Html5View.AwAUI.Tests` 的 Release 程序，分别通过 876 项、30 项，失败 37 项、6 项。用改动前的 `a3a540d` 和同一 Jaunt.X 修订在隔离副本中重跑，失败编号及报错首行全部一致。对照结果见 `artifacts/browser-shell/baseline-comparison.log`。后续排查和修正见[兼容测试失败分析](Html5View兼容测试失败分析.md)。

以上检查不覆盖公网资源、实际屏显性能和长期稳定性。裁剪及 NativeAOT 结果见 [发布验证记录](Html5View%20NativeAOT验证记录.md)。

## 2026-12-24 初次窗口集成

2026-12-24 根据负责人本轮进入集成测试并修复 Demo 的明确指令，验证 ShoneBrowser 工具栏、文档显示区与宿主导航。只读参考 `D:\ShoneScript` 中浏览器界面的布局关系，未复制、引用其实现、二进制或测试资产。未修改 AwAUI 和 Jaunt.X 源码。

### 修复范围

- 导航按钮、可编辑地址栏、地址栏右侧的常用网站菜单、渲染引擎切换及两个 Demo 按钮统一置于横向工具栏，空间不足时换行。显示区独立占用剩余高度。
- 复现了工具栏下显示区的点击偏移。原实现在窗口布局坐标中减去绘制记录的 `LastContentBox`，保留层内该值可从零开始，与实际屏幕位置不一致。现使用逆变换后的布局坐标减去显示区的 `BoundingRect` 原点，再除以页面缩放比例。
- 桌面 smoke 改为由 AwAUI 的原始指针派发和命中测试点击页面及工具栏，经过 G3、DemoPage、G3 的文档切换与页面脚本更新。原检查直接调用 `HtmlDocument.Click`，未覆盖坐标换算。
- 常用网站默认保留 `about:blank` 与博客园。菜单使用现有 AwAUI 基础控件构建，无新增控件包或测试框架。
- 外部网络仍由宿主显式提供。Demo 仅在地址提交或网站选择时执行顶层 HTTP(S) GET，不启用凭据和 Cookie，限制 15 秒、2,000,000 字节和 5 次重定向。响应通过禁脚本入口加载，不开启外部子资源。状态栏报告加载及失败信息。
- 本地 Demo 继续通过可信入口启用 Jaunt 脚本。切换文档、渲染引擎或卸载时取消旧导航，迟到响应通过请求实例核对丢弃。

### 已执行检查

所有命令从仓库根目录执行。

```powershell
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --browser-shell
dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --g3-all
dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --g4-runtime
dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --g5-unit
dotnet run -c Release --no-build --project samples/Shone.DemoBrowser/Shone.DemoBrowser.csproj -- --smoke
```

以上均通过。构建过程中曾出现已有的 `HtmlDocument.SvgAnimation.cs(110,17)` CS8602 警告，未在本轮修改。最后一次增量方案构建为零警告、零错误。

`--browser-shell` 覆盖以下行为。

- 正例覆盖显示区鼠标事件、G2 和 G3 脚本更新、地址栏编辑与回车提交、菜单选择及 Escape 关闭。
- 反例覆盖菜单取消不换页、非法协议、带凭据地址、响应过大、HTTP 失败、不安全重定向和重定向循环，以及外部内联脚本不执行。
- 动态行为覆盖重复换页、从 WebView 返回 Demo、自适应换行、1.25 倍缩放、页面滚动、新请求替代旧请求、切回本地页取消请求及卸载后的迟到响应。
- 外部传输使用可控的 HttpMessageHandler 验证，不访问公共网站。

检查日志位于 `artifacts/browser-shell/verification.txt`。`wide.png`、`sites.png` 和 `narrow.png` 为软件后端及 TestTextEngine 的布局快照，文字以测试字形绘制，仅用于布局检查。

检查项目新增对仓库内 Win 项目的工程引用，沿用已批准且固定版本的 AwAUI 0.2.25，锁文件记录相应的现有传递依赖。未增加外部依赖类别。

### 尚未验证

本轮为 Demo 定向集成回归。未完成公共网站兼容性验证、系统 WebView2 实际初始化与同条件屏显对照、硬件 GPU draws 和断批统计、像素差分、整帧分配、尾延迟、长稳、裁剪和 NativeAOT。桌面 smoke 通过不等于这些项目通过。曾尝试抓取隐藏桌面窗口，未取得有效窗口截图，相关截图不作为验证证据。未运行完整 `Verify-G4.cmd`，不据此声明 G3/G4/G5 整版验收通过。
