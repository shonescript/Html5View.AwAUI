# Html5View 与 ShoneHtml 功能差距补全方案

**对照日期：2026-12-24 · 依据开发方案 v0.6**

## 1. 目标与判读规则

依据[开发方案](Html5View开发方案.md) v0.6，当前先集中补全 Html5View 与 ShoneHtml 的功能差距，再逐项建立兼容断言。集中补全阶段不新增或运行测试；阶段性门槛是解决方案 Release 编译通过。编译通过不代表行为兼容、测试对等或差距清零。

[测试覆盖核对](Html5View测试覆盖核对.md)记录了 660 个追踪方法：123 通过、33 部分、504 待落实；参考参数展开为 1,141 项。CSV 中 Pending 表示等价断言尚未建立或完成，**不是实现缺失的直接证据**。本方案按领域合并问题，具体实现前仍须回到对应编号、参考测试行为描述与 Html5View 源码核实。

证据分类：

- **已定位差异**：当前实现路径与参考行为描述有可指出的不同，需评估后补齐。
- **已有基础、待核验**：相应机制已存在，但不能证明边界行为完整；后续须核对等价断言。
- **授权/平台约束**：参考能力若依赖其他引擎、开放网络或平台设施，不因此扩大 Html5View 权限或依赖；记录不适用原因及可观察行为。

ShoneScript/ShoneHtml 只读参考。本文只记行为线索和源码位置，不复制其代码、测试、fixture、二进制、生成物或架构。

## 2. 当前实现基线

| 子系统 | Html5View 已有基础（本仓） | ShoneHtml 对照线索（只读） |
| --- | --- | --- |
| DOM/parser | `src/Shone.Html5.Core/DomTree.cs`、`HtmlParser.cs`：自有节点池、预算、HTML 解析及暂停/恢复等路径；另有 Shadow、表单、选区、样式表分文件。 | `D:/ShoneScript/src/ShoneHtml/HtmlDomImplementation.cs` 与 `HtmlDomParserTests.cs`：DOMImplementation、HTML/XML/XHTML、导入/接管节点及解析边界。 |
| 脚本与任务 | `PageScript*.cs`、`PageTasks.cs`、`TrustedJauntSession.cs`：Jaunt 单引擎、分区 API 绑定、受限任务/计时和文档事件路径。 | `HtmlTaskQueue.cs`、`HtmlScheduling.cs`：owner-thread 调度、让出、公平性、RAF 快照和取消。 |
| 样式与布局 | `CssCascade*.cs`、`CssValues.cs`、`LayoutTree*.cs`、`Grid*.cs`：层叠、响应式、Flex/Grid/table/float/position 和增量绘制等已有实现。 | `HtmlStyles*.cs`、`HtmlLayout*.cs`：参考测试将 CSSOM、资源样式、布局几何、绘制次序和 AwAUI surface 行为分开覆盖。 |
| 渲染与媒体 | `src/Shone.Html5View/Html5View.cs`、`HtmlDocument.Images.cs`、`HtmlDocument.Embedded.cs`、`Canvas2D/`、`SvgImage.cs`：控件帧循环、tile 绘制、Canvas/SVG、受宿主控制的图像/媒体主路径。 | `ShoneHtml.AwAUI/HtmlAwAUILayoutSurface*.cs`、`HtmlAwAUIControlHost.cs`、`HtmlMediaHost.cs`：控件原生交互、绘制效果、媒体 overlay 与清理路径。 |

以上是源码静态存在性，不是行为完整性或本次运行验证结果。当前架构、安全与依赖硬约束见根目录 `AGENTS.md` 和开发方案“架构原则”。

## 3. 建议工作包与顺序

### WP0 — 建立差距账本与证据闭环

**目的：** 避免把尚无断言误当缺功能，也避免已有检查重复建设。

- 以 `docs/Html5View测试逐项追踪.csv` 的 H/A 编号为唯一需求索引，附参考文件/案例、Html5View 对应文件、状态和需核实的问题。
- 每个条目分类为：已有且覆盖、实现存在待核验、部分实现、可确认缺口、受约束不适用。不得只凭 Pending 归类为缺口。
- 将同一底层语义会影响多条用例的工作合并，注明依赖和影响面；保留安全拒绝、平台限制及引擎限制的独立记录。
- **阶段产物/完成判据：** 所有追踪条目可归类并有源码定位或明确的待调查原因；不删除、不弱化原追踪项。

### WP1 — DOM、parser、文档与命名属性

**涉及线索：** H-0139–H-0148，及关联文档/iframe/属性条目。

**对照：** Html5View `DomTree.cs`、`DomTree.DocumentNodes.cs`、`DomTree.Detached.cs`、`DomTree.Shadow.cs`、`HtmlParser.cs`；参考 `HtmlDomImplementation.cs`、`HtmlDomNamedProperties.cs`、`HtmlDomParserTests.cs`。参考行为覆盖 named properties、文档/表单名字解析、子文档隔离/替换、DOMImplementation，以及 HTML/XML/XHTML、SVG 片段、命名空间/大小写、错误与解析预算。

**建议补齐方向：** 先核查节点身份、归属/导入/接管、实时集合及命名属性的冲突/优先级；再明确不同文档模式的 parser 行为、失败原子性和预算耗尽结果。iframe 子文档需核对独立视口/生命周期、替换与卸载后迟到任务；不得另建 DOM 镜像。

**依赖/风险：** 这是 JS DOM API、样式作用域及 iframe 行为的基础。parser 和树模型的全局变更风险高，需保持节点身份、写入即时可见、所有权线程与资源预算。

### WP2 — CSS 值、层叠、CSSOM 与受控样式资源

**涉及线索：** H-0149–H-0158、H-0279–H-0280、H-0377–H-0399，以及媒体查询、字体、动态样式相关项。

**对照：** Html5View `CssCascade.cs`、`CssCascade.Pseudo.cs`、`CssCascade.Responsive.cs`、`CssValues.cs`、`CssColors.cs`、`DomTree.StyleSheets.cs`、`PageScript.Sheets.cs`；参考 `HtmlStyles.cs`、`HtmlStyles.Effects.cs`、`HtmlStyles.Fonts.cs`、`HtmlStyles.ImageSet.cs`、`HtmlPage.StyleLinks.cs`、`HtmlShadowDom.cs`。

**已定位/待核差异：**

- `currentColor` 直接颜色已有解析路径，但嵌套颜色混合、最终文字色对边框/装饰/阴影的传递需核对（H-0279–0280）。
- Shadow tree 已有独立样式/树作用域；需重点核对宿主规则与 shadow 内规则的组合及重要性反转，不把“有 Shadow DOM”当作样式隔离/宿主级联全部对等（H-0377 等）。
- 样式表 API 已有规则操作；需核对外链样式的最终 URL、动态添加/移除/导航取消及旧文档回调隔离（H-0149–0158）。当前 `PageScript.Sheets.cs` 中样式表 href/收集行为与完整外链样式资源链路需重点复核。
- 字体加载、image-set/背景资源、SVG 资源、CSS 内容转义、supports/计算值和媒体条件需要分别对照；不要将解析、加载、绘制和重测量混成单个“CSS 支持”结论。

**建议实现边界：** 复用现有层叠与缓存；资源必须走宿主批准的请求合同、代际和有界预算。字体完成后只触发必要的测量/布局失效。默认外部访问拒绝策略不变。

### WP3 — 脚本、Web API、事件与异步生命周期

**涉及线索：** Web API、语言/模块、DOM callback、事件、streams、fetch/XHR、观察器、任务与 deadline 类 H 项；重点包括 H-0286–H-0289。

**对照：** Html5View `PageScript*.cs`、`PageTasks.cs`、`PageChannels.cs`、`TrustedJauntSession.cs`；参考 `HtmlScheduling.cs`、`HtmlTaskQueue.cs`、`HtmlWebApis.cs`、`HtmlFetch.cs`、`HtmlStreams.cs`、`HtmlOwnerTaskTests.cs`、`HtmlScriptDeadlineTests.cs`。

**建议补齐方向：**

1. 先逐类核对 API 对象/原型/接收者、错误类型、异常传播、可观察集合及参数边界；区分 Jaunt 能力与 Html5View 投影代码。
2. 统一梳理脚本调用、事件 listener 快照、微任务 checkpoint、timer/RAF、observer、资源完成回调的先后关系；确认长任务让出、队列满、异常后继续和 owner-thread 约束。
3. 所有异步链路检查取消、导航替换、卸载、迟到回调及资源额度归还；动态变化须验证，不仅检查最终 DOM。
4. 模块/语言特性按单一 Jaunt.X 引擎能力分类；其它 JS 引擎分支标为约束排除，不实现引擎切换兼容层。

**风险：** 调度语义会串联动画、网络、观察器与 UI 帧；修复顺序错误可能造成回调重入、死等、重复交付或卸载后更新。

### WP4 — 布局、几何、滚动与绘制顺序

**涉及线索：** H-0170–H-0184、H-0305–H-0316、H-0365、H-0410，以及 Grid/Flex/position/paint-order 与 computed geometry 项。

**对照：** Html5View `LayoutTree.Flex.cs`、`Grid*.cs`、`LayoutTree.Floats.cs`、`LayoutTree.Fragments.cs`、`LayoutTree.Position.cs`、`LayoutTree.Tables.cs`、`LayoutTree.Paint.cs`、`LayoutTree.Computed.cs`；参考 `HtmlLayout*.cs`、`HtmlFloatContextTests.cs`、`HtmlResponsiveStickyTests.cs`、`HtmlTableLayoutTests.cs`、`HtmlPaintOrderTests.cs`、`HtmlFlexIntrinsicTests.cs`。

**已定位差异与核查重点：**

- **Float 上下文（H-0177–0184）：** Html5View 已有 float 排斥，但片段路径目前存在局部排斥集及简单块限制的实现线索；核查跨普通块传递、清除、裁剪/BFC 隔离和高度/命中一致性。
- **Sticky（H-0365）：** 当前 `LayoutTree.Position.cs` 的 sticky shift 线索偏垂直，绘制消费也以 Y 为主；补齐前验证左右、上下独立钳制、auto inset 保持流内及滚动端口变化。
- **折叠表格边框（H-0410）：** 表格已有跨度和 collapse 间距处理；对照跨行组、边线冲突/内部线消除，以及绘制与命中是否使用同一几何。
- **绘制顺序（H-0305–0310）：** 已有局部画序/z-index；核对层叠上下文、负/零层、定位后代、滚动裁剪和命中顺序，避免全局重排破坏保序 GPU 合批。
- **Intrinsic Flex/Grid（H-0170–0176 等）：** 已有测量和轨道分配基础；核查包装层、fit-content、字体变化和重复布局是否错误复用/全量失效。

**验收方向：** 基于已有布局树和共享片段几何修正，不为参考单测写独立分支；绘制、命中、选区和滚动共用几何/裁剪/层叠结果。

### WP5 — 变换、动画、WAAPI、滤镜与遮罩

**涉及线索：** H-0027–H-0041、H-0281–H-0284、H-0380–H-0385、H-0413–H-0427，及 AwAUI 动效/效果项。

**对照：** Html5View `CssAnimation.cs`、`LayoutTree.Transitions.cs`、`LayoutTree.Paint.cs`、`PageScript.Animation.cs`、`CssValues.cs`；参考 `HtmlStyles.Animations.cs`、`HtmlStyles.StartingStyle.cs`、`HtmlAnimationTimeline.cs`、`CssTransform.cs`、`HtmlTransformAnimationTests.cs`。

**已定位差异与建议：**

- 当前静态 transform 与脚本动画存在以平移为主的路径；需设计完整矩阵/原点/组合变换，并让绘制和逆变换命中共享结果（H-0413–0427）。
- 关键帧采样目前覆盖属性有限；核对稀疏轨道、变量求值、逐属性级联、延迟/方向/填充、filter/clip 与 `@starting-style`（H-0030、H-0380–0385）。
- `LayoutTree.Transitions.cs` 对 transition 列表的复用方式与参考重复名称从尾部匹配线索不同（H-0417）；确认增删列表后轨道身份/时钟不串位。
- WAAPI 已有实现路径，需覆盖播放/暂停/反向/定位/完成/取消、Promise/事件及 CSS 动画同帧边界；不要重建第二套帧时钟。
- 滤镜、遮罩和绘制效果已有部分路径；补齐顺序、离屏范围、硬裁剪与渐变 alpha mask 对命中的不同影响，限制中间层面积和分配。

**性能/正确性风险：** 动画每帧不得隐式触发全树布局；变换绘制、视觉几何、命中和计算样式应在同一采样时刻一致。

### WP6 — Canvas、SVG、图像与音视频

**涉及线索：** H-0010–H-0021、H-0199–H-0207、H-0256–H-0276、H-0332–H-0337、A-0539–A-0597、A-0616–A-0660。

**对照：** Html5View `PageScript.Canvas.cs`、`Canvas2D/`、`SvgImage.cs`、`HtmlDocument.SvgAnimation.cs`、`HtmlDocument.Images.cs`、`HtmlDocument.Embedded.cs`、`PageChannels.cs`、`LayoutTree.Images.cs`；参考 `CanvasDrawingBindings.cs`、`HtmlCanvas.cs`、`HtmlImageAnimation.cs`、`HtmlRaster.cs`、`HtmlMedia.cs`、`HtmlAwAUILayoutSurface*.cs`、`HtmlAwAUIControlHost.cs`。

**优先差距：**

- **Canvas 脚本表面与像素（H-0010–0021）：** 现有 Canvas2D 与脚本绑定不等于完整对象语义；核查 Path2D、真实曲线/复合/裁剪、pattern、字体测量、像素预算、导出及保留内容读回。任何读回/导出须有有界内存和明确同步行为，不能用伪造像素替代。
- **SVG 内联与图片资源（A-0616 等）：** inline SVG 已有解析/绘制路径，单独核对 `<img>` SVG 自然尺寸、viewBox/preserveAspectRatio 与 CSS object-fit 映射；不能用 inline SVG 结果替代图片资源行为。外部引用继续拒绝或按宿主授权处理。
- **位图/动图（H-0199–0207、H-0332–0337）：** 当前 Html5View 图片加载/代际/PNG 路径已有基础；参考测试还涉及格式探测、损坏/超大容器拒绝、逐帧合成、循环、活动播放额度和最后消费者释放。先核对当前许可依赖可提供的格式能力，不允许因参考项目实现而引入未批准依赖。
- **媒体与 AwAUI overlay（H-0256–0276、A-0594–0597）：** Html5View 有宿主媒体通道和画面绘制基础；补齐元数据尺寸、poster、资源切换/取消、播放 Promise/状态、首帧队列、呈现与卸载释放，并核对缺少平台后端时的降级。不得默认联网或依赖特定平台播放器。
- **AwAUI 原生控件/失效（A-0539–0597、A-0616–0660）：** 当前 `Html5View.cs` 走直接 surface 输入与绘制；参考另有控件 host 和多类绘制效果。核对文本输入、焦点、禁用态、滚动跟随、paint-only invalidation、图片/字体缓存和失败清理，不把架构差异本身当成需要新增投影树的理由。

**风险：** 解码炸弹、资源额度共享、取消竞态、显存/CPU 缓存回收、UI 线程阻塞、AOT 和平台能力。使用既有许可依赖与宿主明确提供的能力。

### WP7 — 安全边界、对比及验收闭环

**涉及线索：** 网络/Fetch/XHR/Referrer/CORS、认证、导航、WebGL fallback、脚本安全、AOT/平台测试，以及全部 AwAUI 动态释放用例。

**对照：** Html5View `PageNetworkContracts.cs`、`PageScript.Fetch.cs`、`HtmlDocument.Network.cs` 与开发方案安全原则；参考 `HtmlPublicNetwork.cs`、`HtmlFetch.cs`、`HtmlXmlHttpRequest.cs`、`HtmlReferrer.cs`。

**补齐原则：** Html5View 维持“核心表达请求意图、宿主决定传输/授权”的合同。对重定向、来源、方法/header/body、并发/响应预算、取消、失败对象和迟到响应逐项核对；安全拒绝要有明确可观察结果。ShoneHtml 的公网传输、cookie/proxy/CORS 能力不自动成为 Html5View 默认行为。外部资源仅在宿主明确授权时验证。

**阶段末闭环：** 集中补全结束后再恢复 v0.6 逐项移植等价断言（独立编写、不复制测试资产），每项含正例、反例、动态更新和结果记录；约束不适用条目记录理由。按开发方案执行锁定还原、Release build、现有验证程序、WebView 对照及发布验收。像素、硬件 GPU、屏显、分配/尾延迟、断批、长稳和 NativeAOT 未执行的项目继续标记未验证。

## 4. 推荐推进门槛

| 顺序 | 工作包 | 先决条件 | 阶段产物/完成判据 |
| --- | --- | --- | --- |
| 0 | 差距账本 | 无 | CSV 条目分类和源码定位齐全；“未验证/受限/已定位”分清。 |
| 1 | DOM/parser | WP0 | 树/文档身份、parser 模式、限制与替换/卸载路径设计完成并编译。 |
| 2 | CSS/资源及异步生命周期 | WP1 | 级联/样式资源/任务代际合同明确，取消与 stale completion 处理一致并编译。 |
| 3 | 布局/几何/绘制 | WP1–2 | 同一几何用于布局读取、绘制、命中和滚动；避免全量失效和保序破坏。 |
| 4 | API、动画、Canvas/SVG、媒体 | WP1–3 | 共用 DOM、帧时钟、资源预算和宿主授权；编译通过，能力限制登记。 |
| 5 | 兼容断言与完整验证 | WP0–4 | 逐项等价断言及运行记录完成；按开发方案完成可运行的集成/发布检查。 |

每阶段只按开发方案执行其授权验证。当前集中补全阶段不运行新增测试，不将编译成功当作兼容验收；后续性能热点按仓库规则报告影响范围、分配、尾延迟、断批、实际 draws、像素差分与同条件 WebView 屏显结果。

## 5. 风险与不在本方案中的事项

1. **范围/优先级：** 660 条追踪需归并，不能以“把所有 Pending 都做完”为单一开发任务；先处理共享根因，再清点未适用行为。
2. **误报缺失：** 有类型、有局部实现、有旧检查记录均不代表对等；反之，Pending 也不代表没有实现。每项改动前检查两边具体边界。
3. **安全与依赖：** 不扩展脚本默认权限、外部网络、引擎数量、NuGet 依赖、项目边界；AwAUI/SimdCodecs 源码只读。
4. **架构：** 不增加 DOM 镜像、第二引擎或 WebView 运行依赖；保持增量布局、保序 GPU 合批、单一文档主路径及裁剪/NativeAOT 兼容。
5. **运行验证：** 本文为静态对照和开发路线，不声称已运行对比、GPU、长稳或 AOT 验证；未测事实要保留为未验证。
6. **不包含：** 复制 ShoneHtml 实现/测试资产、扩展 v0.6 之外的项目边界、变更安全模式或验收标准。

## 6. 实现记录

[WP1–WP7 集中补全记录](Html5View集中补全记录.md)汇总源码入口、宿主配置、资源限额、已知差异和验证状态。[差距账本](Html5View差距账本.csv)可按原 H/A 编号查找对应入口。
