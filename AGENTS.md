# Shone.Html5View 项目规则

适用范围：本独立仓库。2026-12-22 项目负责人批准 `docs/Html5View开发方案.md` v0.3，**仅允许实施 G1：独立建项与测量**。完成或验证 G1 不自动授权 G2。不得自行批准阶段、依赖范围、性能门槛、安全模式或架构主路径变更；先修订方案、获得明确批准。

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

## 不得突破的实现约束

- Jaunt.X 从建项起必需，单一动态路径，不设静态版开关、通用脚本抽象或第二套 DOM。不逐节点建控件或预建 JS 包装；不得每帧重解析、全量重排、上传整页位图、写响应式组件状态驱动高频刷新、空闲轮询或阻塞 UI 等待 I/O。
- GPU 绘制保持原有顺序，兼容图元合批，利用本地定制 Canvas2D 和 AwAUI.Graphics；禁止全局按纹理/颜色排序、以录制指令数冒充实际 GPU draws、以软件整页上传冒充 GPU 加速。不得牺牲内容、事件或同步几何正确性换性能。
- 默认不授权外部内容、脚本、文件与网络；可信进程内不是沙箱。G1 只运行自制受控基准。约束资源、队列、任务、缓存，异步结果验证代次，卸载释放。保持裁剪/AOT 兼容，不用反射探测或运行时发码。
- 每项行为有正反和动态测试。提交热点改动需报告影响范围、分配、尾延迟、断批原因、实际 draws、像素差分及同条件 WebView 呈现证据。无实测写未验证；构建成功、rAF 或离屏帧数不是屏幕性能。G1 只建立测量能力，按 §7–8 验证，未达标不得扩面。
