# Shone.Html5View 项目规则

适用范围：本独立仓库。2026-12-22 项目负责人批准 `docs/Html5View开发方案.md` v0.3，**G1、G2、G3 已验收通过，项目负责人明确授权实施 G4：扩展主要特性**。G5 尚未获批；按 §7、§8 验证，未达标停扩面。不得自行批准阶段、依赖范围、性能门槛、安全模式或架构主路径变更；先修订方案、获得明确批准。

## 边界

- 只在本仓库开发。ShoneScript、ShoneHtml 仅供行为研究，禁止复制、改名移植、链接编译、引用项目或二进制、引入测试资产及修改参考仓库。不得照搬外部项目的构建约定或代理规则。
- 控件全名 `Shone.Html5View`（命名空间 `Shone`）；示例 `Shone.Html5View.Demo.exe`；其余所有自有类型，包括定制 Canvas、示例、测试、工具，一律用 `Shone.Html5`，不派生子命名空间。依赖保持原命名。
- .NET SDK/BCL 及其平台工具之外，只允许 AwAUI 和 Sdcb.SimdCodecs 系列 NuGet、`https://github.com/shonescript/Jaunt.X` 的 `external/Jaunt.X` Git 子模块及方案 §2.2 已批准的 Acornima 1.9.1、Roslyn 生成器构建链和相应传递依赖。锁定版本、复核还原图和发布清单。禁止本地 DLL、隐藏传递包、额外测试框架和其他 JS 引擎。子模块变更独立验证及提交，不擅自推送。
- 唯一源码例外：按 §4.7 从只读的 `D:\AwAUI\src\AwAUI.Canvas2D` 复制指定六个源文件，在本项目定制，记录来源提交和 MIT 许可，发布携带声明；不引用该 NuGet 包或原工程。其余 AwAUI、SimdCodecs 源码目录始终只读。WebView 只用于独立对照进程，禁止产品或示例依赖浏览器内核。

Canvas2D 来源：`D:\AwAUI` 提交 `b1b76f4f038c5f11fefbbfb2c3bd939cbf821c68`，`src/AwAUI.Canvas2D/` 下的 Canvas2D.cs、Canvas2DContext.cs、Canvas2DPath.cs、Canvas2DTypes.cs、Canvas2DStyleParser.cs、Canvas2DCommandBridge.cs。副本位于 `src/Shone.Html5View/Canvas2D/`，内置 LICENSE。G1 已改为内部命令段、限额、顺序回放和连续实色矩形合批；不自动同步上游。

## G1 验证入口（从仓库根目录执行）

- 首次检出用 `git submodule update --init --recursive`。SDK 由 global.json 固定。`dotnet restore Html5View.slnx --locked-mode` 后执行 `dotnet build Html5View.slnx -c Release --no-restore`，不要从子模块目录选择 SDK。
- Windows x64 硬件 GPU 与系统 WebView2 环境运行 `Verify-G1.cmd`：审核依赖与命名、发布示例、验证 Jaunt 任务和 Canvas 像素、运行无头交互、D3D11 及独立 WebView 正常与故障对照。结果在本次 `artifacts/g1-*`；失败或缺指标不能按通过处理。对照窗口自动退出。
- 单独运行：`dotnet run -c Release --project samples/Shone.Html5View.Demo`，`dotnet run -c Release --project tests/Shone.Html5.Checks`，`dotnet run -c Release --project tools/Shone.Html5.GpuProbe -- --raw`，`dotnet run -c Release --project tools/Shone.Html5.WebViewProbe -- --inject-faults`。测试为 BCL 执行器，不以空的 dotnet test 结果代替。

## G2 验证入口（正确性预检，不代表最终验收）

- 运行 `Verify-G2.cmd`：先跑 G1，再依次启动 BCL 无头检查、原生 D3D11 窗口及独立 WebView2 探针。以 `tests/Shared/G2Fixture.cs` 生成同一份 HTML 和脚本；校验输入摘要、DPR、关键像素、帧号、几何、点击及文本结果。`artifacts/g2-*/` 中保留 `checks.log`、`native.jsonl`、`webview.jsonl` 和指向 G1 GPU 明细的 `g1.log`。
- 单项诊断：`dotnet run -c Release --project tests/Shone.Html5.Checks -- --g2`，两个 Probe 也支持 `--g2`；已有报告可用 `dotnet run -c Release --project tests/Shone.Html5.Checks -- --compare-g2 <目录>` 重验。示例默认加载内置可信 HTML；`--g1` 仍可运行原校准页。`tests/G2Click.json` 供 AwAUI CLI 在自建的 `--allow-input` 调试会话内回放。
- 页面只在所属线程修改；`Html` 和 `HtmlDocument.Parse` 不授予执行权，仅 `ParseTrusted` 运行明确受信的内联脚本。外部传入的文档由调用方在卸载后释放，单文档单视口。严禁把页面测量、AwAUI 帧回调、截图时刻替代方案 §7.2 的真实屏显采样。G2 已获负责人验收，未实测的性能项仍须补测。

## G3 文档与语义切片验证入口

- `Verify-G3.cmd` 在本机 Windows 运行 G1/G2 回归，再对同一份 `tests/Shared/G3Fixture.cs` 运行无头 Jaunt 与独立 WebView2；同时输出纯解析微基准。见 `artifacts/g3-*/` 的 `g2.log`、`checks.log`、`webview.log` 和 `parse.log`。单项分别用检查器或 WebViewProbe 的 `--g3`，解析诊断用检查器的 `--bench-parse`。
- NativeAOT 冒烟在隔离副本发布 `tests/Shone.Html5.Checks -c Release -r win-x64 -p:PublishAot=true`，运行产物的 `--g2` 和 `--g3`，不把 RID 专用诊断还原写回仓库锁文件。本脚本是首批正确性预检，不代表 G3 发布验收或屏显性能达标。

## G4 表格、Grid、文档流与 CSS nesting 切片验证入口

- `Verify-G4.cmd` 在 Windows x64 先执行 G1–G3，再依次运行检查器、D3D11 GPU 探针和独立 WebView2 探针的 `--g4`（表格）和 `--g4-grid`（CSS Grid），最后运行检查器 `--bench-table`、`--bench-grid`。结果在 `artifacts/g4-*/`，Grid 明细为 `grid-checks.log`、`grid-gpu.log`、`grid-webview.log` 和 `grid-bench.log`。三端共用 `tests/Shared/G4Fixture.cs`、`G4DomFixture.cs` 和 `G4GridFixture.cs`。隔离 NativeAOT 检查器运行 `--g2`、`--g3`、`--g4` 和 `--g4-grid`。
- 文档流：`Verify-G4.cmd` 在 Grid 后运行三端 `--g4-flow` 和检查器 `--bench-flow`，见 `flow-checks.log`、`flow-gpu.log`、`flow-webview.log`、`flow-bench.log`；共享页 `tests/Shared/G4FlowFixture.cs`。隔离 NativeAOT 检查器也运行 `--g4-flow`。覆盖浮动让行、分栏片段和栏隙命中、包含块切换、滚动吸附及增量/全量差分。诊断固定 400×200、4 千/4 万项，预热 30 轮后采样 200 轮；支持范围和未验证项见 `docs/Html5View开发方案.md` G4 第三批。
- CSS Nesting Level 1 有界切片：`--g4-nesting` 在检查器、硬件 D3D11 和独立 WebView2 运行，共用 `tests/Shared/G4NestingFixture.cs`；`--bench-nesting` 比较嵌套与等价扁平样式的解析+布局。仅支持一个简单父选择器、一层嵌套、声明串、选择器列表、隐式后代及显式 `&` 后代/子组合符；不支持递归嵌套、父选择器列表、伪元素或条件 at-rule。验证日志 `nesting-checks.log`、`nesting-gpu.log`、`nesting-webview.log`、`nesting-bench.log`。NativeAOT 检查器需加跑 `--g4-nesting`；截图/离屏指标不代表真实屏显性能，也不构成 G4 验收。
- WebView2 对照需核实实际 CSS 视口和 DPR。若原生实测 DPR 1.25、WebView2 默认 1.5 导致 1067×750，Git Bash 可仅对本次命令执行 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--force-device-scale-factor=1.25" cmd.exe //d //c Verify-G4.cmd`。不要照搬到其他 DPR，不能改采样坐标或缩小验收视口。
- Grid 修改需同时验证动态轨道、增量与全量几何/像素、视觉顺序和实际命中。性能诊断固定 400×200 CSS px、4 千/4 万项、跨千行覆盖项、预热 30 轮后采样 200 轮；不可仅用规则放置耗时替代完整页面滚动录制。
- 长跨行滚动必须覆盖起始行已离屏的绘制、命中和访问量；不允许退回按全表高度扩大视口。CPU 滚动录制、离屏 GPU、WebView2 截图均不是屏显性能结论。

## 不得突破的实现约束

- Jaunt.X 从建项起必需，单一动态路径，不设静态版开关、通用脚本抽象或第二套 DOM。不逐节点建控件或预建 JS 包装；不得每帧重解析、全量重排、上传整页位图、写响应式组件状态驱动高频刷新、空闲轮询或阻塞 UI 等待 I/O。
- GPU 绘制保持原有顺序，兼容图元合批，利用本地定制 Canvas2D 和 AwAUI.Graphics；禁止全局按纹理/颜色排序、以录制指令数冒充实际 GPU draws、以软件整页上传冒充 GPU 加速。不得牺牲内容、事件或同步几何正确性换性能。
- 默认不授权外部内容、脚本、文件与网络；可信进程内不是沙箱。阶段探针只运行自制受控基准；外部内容不得隐式执行脚本。约束资源、队列、任务、缓存，异步结果验证代次，卸载释放。保持裁剪/AOT 兼容，不用反射探测或运行时发码。
- 每项行为有正反和动态测试。提交热点改动需报告影响范围、分配、尾延迟、断批原因、实际 draws、像素差分及同条件 WebView 呈现证据。无实测写未验证；构建成功、rAF 或离屏帧数不是屏幕性能。G1 只建立测量能力，按 §7–8 验证，未达标不得扩面。
