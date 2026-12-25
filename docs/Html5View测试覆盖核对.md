# ShoneHtml 测试与 Html5View 覆盖核对

盘点日期为 2026-12-25。本记录仅统计外部参考项目的测试声明与文件主题，不复制测试实现、输入 fixture 或资源。

## 结论

**两套测试仍未完全对等。** [逐项追踪表](Html5View测试逐项追踪.csv)按方法记录 660 条，当前账本有 358 条 `Passed`、297 条 `Pending`、5 条按明确不支持的 Intl/WebGL 能力 `Abandoned`。H-0008 是混合用例，其中 WebGL 参数分支单独记录在 [分支放弃表](Html5View测试分支放弃.csv)，detached validation 分支仍为 Pending。`VerifyCoverage.ps1` 历史记录曾核对 947 个编号执行。Html5View 核心程序直接运行通过 926 项，AwAUI 程序通过 36 项，这些历史执行数不代表本轮修复后的复验。部分项目只验证了宿主边界，限制已在追踪表和集中补全记录中披露。参考项目按参数展开共 1,141 项。核心项目 352 个 Fact、176 个 Theory、557 组 InlineData，另有六个动画方法各三组 MemberData，共 927 项。AwAUI 项目 96 个 Fact、36 个 Theory、118 组 InlineData，共 214 项。

| 测试项目 | 参考方法 | Passed | Pending | Abandoned | 历史运行编号分支 | 原有分组 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Shone.Html5View.Tests | 528 | 334 | 189 | 5 | 916 | 7 |
| Shone.Html5View.AwAUI.Tests | 132 | 24 | 108 | 0 | 31 | 5 |

每个方法只计一次。编号后的方括号表示参数分支，原有分组单独报数。947 个编号执行来自两个程序的历史运行日志，另有未编号的启动、生命周期和宿主检查。H-0295 已验证脚本点击和宿主点击的监听器快照、动态重挂、接收者与派发结束后的微任务顺序。脚本引擎切换等依赖其他引擎的行为仍受单引擎约束，未计通过。

## 297 条部分覆盖原因与提升路线

### 统计口径与现状

660 条是参考方法数；947 是历史运行日志中的带 ID 检查次数；926 是核心兼容程序历史通过项；36 是 AwAUI 兼容程序历史通过项。这些数字分别描述参考库存、编号执行和两个程序的历史运行结果，不能相加或相互替代。编号执行只证明某个本地检查运行并返回 PASS，不证明其输入、操作和断言完整覆盖对应参考方法。当前 358 条 Passed 的 `AssertionMap` 仍含未人工审计的旧映射，不能据此推导已完成逐项行为断言核对；在人工核验具体行为断言并填入审计记录前，不提升为新口径下的已审计通过。

对当前 297 条 `Partial` 的 `Result` 文本按主要缺口归类如下。类别仅作迁移排期，彼此按主要原因互斥归类；重审时以参考行为及本地断言为准，不作为保留 `Partial` 的豁免。

| 主要缺口 | 条数 | 代表 ID | 现有证据 | 解除条件 |
| --- | ---: | --- | --- | --- |
| renderer/browser adapter、原生控件/字体/后端或完整语义未验证 | 211 | H-0008、H-0103、H-0268、H-0344、A-0529、A-0594、A-0656 | 已有宿主边界、局部状态或通用映射检查；完整渲染、浏览器流程、宿主适配器行为未证明 | 对同样输入和操作建立可观察的像素、几何、事件、状态或资源断言；可控边界用确定性宿主替身，真实后端契约另做集成验证 |
| 只运行部分参数分支 | 38 | H-0033、H-0054、H-0150、H-0317、H-0262 | Result 指明已运行分支，其余参数未验证 | 逐个传递参考参数并执行对应行为断言，正反例及动态变化均核实后再通过 |
| 只验证 Jaunt 分支 | 34 | H-0042、H-0121、H-0164、H-0438 | Jaunt 上已有具体行为检查；未验证其他引擎 | 按单 Jaunt.X 约束，在 Jaunt 上执行同样输入、操作和断言；通过只代表约定测试等价，不代表 V8/ShoneJs 引擎等价 |
| 明确指出相邻能力未实现 | 9 | H-0110、H-0115、H-0118 | 目前检查的是 DOM/边界相邻行为，目标序列化、Markdown 或本地文件能力未实现 | 在项目边界内实现目标行为并加正例、反例和更新断言，重跑至通过 |
| 宿主 Cookie/CORS 边界 | 1 | H-0009 | credential policy 已通过；Cookie jar 和完整宿主 CORS 隔离仍属宿主契约 | 以确定性宿主替身验证 Html5View/Jaunt 可控请求语义，并安排宿主集成验证 Cookie 与 CORS 隔离 |
| 其他未分类缺口 | 5 | 逐项复核 CSV `Result` | 当前自由文本不足以归入上述原因或缺少可核查断言映射 | 先补齐参考行为、断言、参数和缺口记录，再按失败行为进入修复与复验 |

上述 211 条中，AwAUI 有 108 条：89 条都映射到同一个 `AwAuiHostIndependentBoundary`，该检查只覆盖基础几何、文本更新和滚动；另 19 条聚焦原生控件、字体或后端。89 条通用映射目前按参考主题粗分为绘制/裁剪/文本、动画、DOM/运行时、交互/控件、媒体/网络/字体和布局/其他。主题分组不是覆盖结论，必须逐条重建行为断言。19 条同样不能因已走过 AwAUI 程序就认定通过。

本仓库不得引入第二引擎或额外依赖。只有参考行为明确涉及且 Html5View 明确不支持的 wasm、WebGL、Intl 子行为，才可记录为“放弃”，并逐项注明能力和理由。混合测试方法不能整行放弃：例如 H-0008 同时涉及 detached validation 与 WebGL fallback，非 WebGL 行为仍须测试；应拆分本地断言或保留未通过状态。WebView、V8、ShoneJs 只作为约定行为的等价测试来源，不声称实现了这些完整产品或引擎。环境或宿主责任也不构成豁免，仍须验证本仓库控制的边界并安排真实宿主集成证据。

### 分阶段路线

1. **建立判定账本**：逐项补充参考原测试行为、对应本地行为断言、等价类别（一般、Jaunt 替代、WebView 替代、明确不支持）、已运行参数和缺口。编号 PASS 与语义状态分开核对。`Pending` 表示尚未判定通过；`Passed` 必须有具体行为断言；`Abandoned` 必须有 wasm、WebGL 或 Intl 类别及理由。既有 297 条 Partial 在补足映射前均不算合格覆盖。
2. **先清理等价替代与参数分支**：逐个补跑 38 条未覆盖参数分支；V8/ShoneJs 条目在 Jaunt 上运行同样测试输入、操作与断言；WebView 条目用 Html5View 运行相同行为并以断言判定。只有实际断言通过后才转 Passed。
3. **替换 89 条 AwAUI 通用映射**：按参考主题拆成绘制/裁剪效果、动画帧、DOM 投影、交互、媒体/网络桥等专测；传递理论参数，验证实际像素、几何、事件、状态或资源结果。19 条控件/字体/后端项目增加真实可观察的集成断言。除三个明确不支持类别外，失败项进入 Html5View/Jaunt 修复队列，修复后重跑。
4. **修复明确缺口和其余失败**：按依赖关系处理 9 条明确未实现能力及所有剩余失败。网络、媒体、字体、原生控件等用确定性宿主测试替身覆盖可控行为，并安排真实宿主集成验证其余契约。不能因责任在宿主或外部适配器而自动保留 Partial；需定位可修复边界并持续重跑。若需要改变 v0.7 项目边界、依赖范围、架构主路径或验收门槛，须先修订开发方案并获负责人批准。
5. **持续复验和汇总**：每批运行相关 Release 检查、`VerifyCoverage.ps1` 和全量锁定构建。最终允许状态仅为 Passed 或上述三类明确放弃，Partial/Pending 均为未完成。按功能断言验证正例、反例和动态更新。性能、GPU、视觉差异、长稳与 NativeAOT 继续按开发方案分别提供证据，不能从方法覆盖状态推导。

### 当前执行阶段

本轮规则调整后，账本有 358 条旧口径 Passed、297 条 Pending、5 条 Abandoned。H-0004/H-0005 的 WebGL 纯行为和 H-0159/H-0222/H-0223 的 Intl 行为按明确不支持规则放弃。H-0008 只放弃 WebGL 参数分支，detached validation 仍需处理。旧 Passed 映射仍待逐项断言审计，已登记的历史执行数不构成等价覆盖完成证明。下列提升路线是逐批清账路线，不表示 297 条已在本轮全部重测或修复。实现时必须保留原始参考测试来源，不复制外部测试代码、fixture 或资源。

### 二轮首页反馈后的当前修复阶段

本阶段仍遵守“修复期间只编译，不运行回归或集成测试”。当前账本数量和每项状态保持不变，直到最终统一复跑产生实际断言证据。已纳入修复队列的实现变更如下。

- JS 页面脚本预算统一调整为 8 MiB 源码、4,194,304 AST 节点、512 层可捕获调用栈、20M 指令和 768 MiB 跟踪分配。该调整只改变有界上限，不能把历史 `ScriptErrors` 站点直接记为 Passed。
- CSS 选择器预算调整为 1,048,576，变量环境调整为 2,048 项，浮动排除保留独立预算的安全降级。`backdrop-filter` 已按 v0.8 批准的有界层路径接入，后端不支持场景保留安全退化语义。
- SiteCompare LiveHost 已接通脚本导航和可信导航文档替换，并把并发资源统计改为原子汇总。默认 `CompleteNavigation` 继续保持惰性文档，只有宿主显式调用 `CompleteTrustedNavigation` 才继承可信脚本与资源策略。外链模块图、动态 `import()`、内联模块和有界 import maps 已接入。WOFF1、Storage、传统 performance timing、`Document.hasFocus()`、`HTMLScriptElement` 和 XHR `withCredentials` 维持已实现状态。
- DOM 边界保护已补齐 `activeElement`、`elementFromPoint`、动态 `instanceof` 右值、`customElements.define` 原型和 iframe 命名属性构造器检查，仍需最终覆盖核对产生断言证据。GIF 播放已区分无 loop 扩展的一次播放与显式无限循环，并修复 parser lifecycle 重复排队导致的 `NeedsFrame` 残留。
- `H-0227` 的 import-map 行为在最终 Jaunt 等价断言执行前仍保持 Pending。V8/ClearScript/ShoneJs 命名条目须在 Jaunt 上完成同输入、操作和断言后才能改为 `JauntReplacement`。当前 34 条 JauntReplacement 和其余 Pending 均未因本阶段编译通过而提升。

## ShoneHtml.Tests 文件清单

| 参考测试文件 | Fact | Theory | InlineData | Html5View 对等状态 |
| --- | ---: | ---: | ---: | --- |
| `BrowserCompatibilityTests.cs` | 2 | 7 | 14 | 未建立逐项等价映射 |
| `CanvasDrawingTests.cs` | 10 | 0 | 0 | 未建立逐项等价映射 |
| `CanvasTextAnchorTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `ComputedStyleTests.cs` | 5 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlAnimationCascadeTests.cs` | 6 | 2 | 16 | 未建立逐项等价映射 |
| `HtmlAnimationsTests.cs` | 1 | 6 | 0 | 未建立逐项等价映射 |
| `HtmlAttributeCreationTests.cs` | 1 | 3 | 9 | 1/4 通过，2 部分 |
| `HtmlBrowserApiTests.cs` | 2 | 0 | 0 | 2/2 通过，0 部分 |
| `HtmlBrowserEnvironmentTests.cs` | 3 | 1 | 2 | 4/4 通过，0 部分 |
| `HtmlBrowserTests.cs` | 19 | 2 | 9 | 未建立逐项等价映射 |
| `HtmlCanvasTests.cs` | 7 | 0 | 0 | 6/7 通过，0 部分 |
| `HtmlCompatibilityReportTests.cs` | 4 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlCssNestingTests.cs` | 6 | 0 | 0 | 6/6 通过，0 部分 |
| `HtmlDataModuleTests.cs` | 2 | 4 | 12 | 未建立逐项等价映射 |
| `HtmlDataScriptTests.cs` | 3 | 5 | 30 | 2/8 通过，0 部分 |
| `HtmlDocumentSourceTests.cs` | 9 | 3 | 11 | 1/12 通过，0 部分 |
| `HtmlDomCallbackProjectionTests.cs` | 1 | 10 | 30 | 1/11 通过，10 部分 |
| `HtmlDomCompatibilityApiTests.cs` | 3 | 4 | 12 | 0/7 通过，3 部分 |
| `HtmlDomNamedPropertyTests.cs` | 0 | 5 | 15 | 未建立逐项等价映射 |
| `HtmlDomParserTests.cs` | 5 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlDynamicStylesheetTests.cs` | 6 | 4 | 12 | 未建立逐项等价映射 |
| `HtmlEngineParityTests.cs` | 2 | 2 | 7 | 2/4 通过，0 部分 |
| `HtmlFetchStreamsTests.cs` | 4 | 2 | 4 | 3/6 通过，2 部分 |
| `HtmlFlexCrossSizeTests.cs` | 0 | 1 | 3 | 1/1 通过，0 部分 |
| `HtmlFlexIntrinsicTests.cs` | 4 | 3 | 13 | 5/7 通过，0 部分 |
| `HtmlFloatContextTests.cs` | 8 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlFlowRegressionTests.cs` | 4 | 1 | 3 | 4/5 通过，0 部分 |
| `HtmlGeometryObservationTests.cs` | 5 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlHeadersIterationTests.cs` | 0 | 1 | 3 | 0/1 通过，1 部分 |
| `HtmlHydrationTests.cs` | 0 | 3 | 9 | 0/3 通过，3 部分 |
| `HtmlImageAnimationTests.cs` | 16 | 2 | 5 | 未建立逐项等价映射 |
| `HtmlInlineStyleTests.cs` | 0 | 3 | 9 | 0/3 通过，3 部分 |
| `HtmlJauntBuiltinsTests.cs` | 2 | 0 | 0 | 2/2 通过，0 部分 |
| `HtmlJauntIntlTests.cs` | 0 | 2 | 7 | 2/2 通过，0 部分 |
| `HtmlJauntModuleTests.cs` | 5 | 0 | 0 | 1/5 通过，0 部分 |
| `HtmlJauntProjectionTests.cs` | 7 | 1 | 2 | 5/8 通过，0 部分 |
| `HtmlJauntSchedulingTests.cs` | 2 | 1 | 2 | 3/3 通过，0 部分 |
| `HtmlLanguageScriptTests.cs` | 6 | 2 | 5 | 1/8 通过，0 部分 |
| `HtmlLightweightTests.cs` | 4 | 4 | 9 | 未建立逐项等价映射 |
| `HtmlMediaLayoutTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlMediaQueryTests.cs` | 2 | 2 | 7 | 未建立逐项等价映射 |
| `HtmlMediaTests.cs` | 13 | 1 | 3 | 未建立逐项等价映射 |
| `HtmlModernColorTests.cs` | 1 | 3 | 19 | 2/4 通过，0 部分 |
| `HtmlMotionPathTests.cs` | 4 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlNodeEqualityTests.cs` | 0 | 1 | 3 | 0/1 通过，1 部分 |
| `HtmlOwnerTaskTests.cs` | 4 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlPageTests.cs` | 12 | 3 | 6 | 7/15 通过，0 部分 |
| `HtmlPaintOrderTests.cs` | 4 | 2 | 10 | 未建立逐项等价映射 |
| `HtmlPositionedLayoutTests.cs` | 5 | 1 | 2 | 6/6 通过，0 部分 |
| `HtmlPublicNetworkTests.cs` | 10 | 5 | 53 | 未建立逐项等价映射 |
| `HtmlRasterTests.cs` | 5 | 1 | 3 | 未建立逐项等价映射 |
| `HtmlReferrerTests.cs` | 4 | 2 | 8 | 未建立逐项等价映射 |
| `HtmlRendererTests.cs` | 14 | 2 | 5 | 未建立逐项等价映射 |
| `HtmlResponsiveStickyTests.cs` | 6 | 0 | 0 | 4/6 通过，0 部分 |
| `HtmlSchedulingTests.cs` | 2 | 1 | 3 | 2/3 通过，0 部分 |
| `HtmlScriptDeadlineTests.cs` | 6 | 2 | 8 | 未建立逐项等价映射 |
| `HtmlShadowLayoutTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlStartingStyleTests.cs` | 5 | 1 | 5 | 未建立逐项等价映射 |
| `HtmlStyleCascadeTests.cs` | 5 | 1 | 3 | 6/6 通过，0 部分 |
| `HtmlStyleSheetTests.cs` | 1 | 4 | 8 | 未建立逐项等价映射 |
| `HtmlStyleSnapshotTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlSvgGeometryTests.cs` | 0 | 4 | 9 | 未建立逐项等价映射 |
| `HtmlSynchronousXhrTests.cs` | 4 | 2 | 5 | 未建立逐项等价映射 |
| `HtmlTableLayoutTests.cs` | 3 | 0 | 0 | 2/3 通过，0 部分 |
| `HtmlTransformAnimationTests.cs` | 14 | 1 | 2 | 未建立逐项等价映射 |
| `HtmlViewportUnitTests.cs` | 3 | 1 | 3 | 4/4 通过，0 部分 |
| `HtmlWebApiTests.cs` | 18 | 10 | 30 | 8/28 通过，8 部分 |
| `HtmlWebCompatibilityTests.cs` | 1 | 3 | 8 | 未建立逐项等价映射 |
| `HtmlWebComponentsTests.cs` | 1 | 15 | 33 | 未建立逐项等价映射 |
| `HtmlWindowOpenTests.cs` | 0 | 2 | 6 | 未建立逐项等价映射 |
| `HtmlWindowsSandboxTests.cs` | 3 | 1 | 3 | 未建立逐项等价映射 |
| `HtmlWriteAndMessagingTests.cs` | 7 | 14 | 36 | 未建立逐项等价映射 |
| `MutationObserverTests.cs` | 0 | 4 | 12 | 未建立逐项等价映射 |
| `ScriptComputedStyleTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `SharedHtmlLayoutTests.cs` | 14 | 2 | 4 | 6/16 通过，0 部分 |

文件数为 78，测试方法声明 528 个，其中 Fact 352 个、Theory 176 个，InlineData 557 条。另有 18 组 MemberData，合计 927 项。

## ShoneHtml.AwAUI.Tests 文件清单

| 参考测试文件 | Fact | Theory | InlineData | Html5View 对等状态 |
| --- | ---: | ---: | ---: | --- |
| `BoxEffectsTests.cs` | 3 | 1 | 4 | 未建立逐项等价映射 |
| `BrowserAnimationTests.cs` | 1 | 0 | 0 | 未建立逐项等价映射 |
| `BrowserEngineSwitchTests.cs` | 4 | 1 | 4 | 未建立逐项等价映射 |
| `CanvasInvalidationTests.cs` | 1 | 0 | 0 | 未建立逐项等价映射 |
| `CanvasPageCompatibilityTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `ClearScriptTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `ColumnRenderingTests.cs` | 0 | 1 | 3 | 未建立逐项等价映射 |
| `CssTransformTests.cs` | 1 | 2 | 17 | 未建立逐项等价映射 |
| `DomCollectionTests.cs` | 1 | 4 | 8 | 未建立逐项等价映射 |
| `DomImplementationTests.cs` | 0 | 4 | 8 | 未建立逐项等价映射 |
| `EllipseBoxPaintingTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `FormControlRenderingTests.cs` | 2 | 3 | 6 | 未建立逐项等价映射 |
| `GradientMaskTests.cs` | 3 | 1 | 4 | 未建立逐项等价映射 |
| `HtmlAnimationSurfaceTests.cs` | 13 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlAwAUILayoutControlsTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlAwAUILayoutTests.cs` | 5 | 2 | 11 | 未建立逐项等价映射 |
| `HtmlMarkerTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlMediaOverlayTests.cs` | 3 | 1 | 2 | 未建立逐项等价映射 |
| `HtmlPopupInteractionTests.cs` | 0 | 1 | 3 | 未建立逐项等价映射 |
| `HtmlProjectionTests.cs` | 10 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlV8ModuleTests.cs` | 2 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlViewerTests.cs` | 1 | 0 | 0 | 未建立逐项等价映射 |
| `HtmlXmlHttpRequestTests.cs` | 0 | 4 | 8 | 未建立逐项等价映射 |
| `ImageObjectFitTests.cs` | 0 | 2 | 9 | 未建立逐项等价映射 |
| `InlineSvgIconTests.cs` | 5 | 1 | 2 | 6/6 通过，0 部分 |
| `InlineSvgTests.cs` | 10 | 1 | 7 | 11/11 通过，0 部分 |
| `InlineSvgTextTests.cs` | 1 | 0 | 0 | 1/1 通过，0 部分 |
| `NativeControlInteractionTests.cs` | 3 | 0 | 0 | 未建立逐项等价映射 |
| `NestedWheelTests.cs` | 5 | 0 | 0 | 5/5 通过，0 部分 |
| `ReplacementSizingTests.cs` | 4 | 1 | 5 | 1/5 通过，0 部分 |
| `ScriptRuntimeParityTests.cs` | 0 | 4 | 12 | 未建立逐项等价映射 |
| `TextEffectsTests.cs` | 2 | 1 | 2 | 未建立逐项等价映射 |
| `WebFontTests.cs` | 4 | 1 | 3 | 未建立逐项等价映射 |

文件数为 33，测试方法声明 132 个，其中 Fact 96 个、Theory 36 个，InlineData 118 条。按 Fact + InlineData 粗略估计展开用例为 214，该估计不计 MemberData、动态生成和自定义理论数据。

## 复验与验收

在仓库根目录执行以下命令。脚本依次执行两个 Release 程序并核对清单中的项目、方法和参数序号。未登记、重复、漏跑及失败均会返回非零退出码。加上 `-RequireComplete` 会检查账本是否没有 Pending 项，明确放弃的能力按独立规则保留。核对脚本现支持混合用例中的分支级放弃，以及按 Jaunt 等价规则核验 JauntReplacement 参数分支。本轮修复完成后再统一执行这些命令，输出保存在 `artifacts/compatibility/`。

```powershell
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
powershell -ExecutionPolicy Bypass -NoProfile -File tests/Shone.Html5View.Tests/VerifyCoverage.ps1
```

最近一次直接运行结果为 Html5View 核心程序 926 项通过，AwAUI 程序 36 项通过。VerifyCoverage 历史上核对过 947 个编号执行。本轮尚未运行回归或集成检查，Pending 项仍待最终复验。G1/G2/G3/G4 预检已经完成，性能门和发布级性能验收仍需单独测量。

逐项断言必须独立编写，核对正例、反例和动态更新。脚本只核实运行记录，断言与原需求的对应关系仍需人工复查。处理受限条目时要记录未满足的能力及限制依据。

## 本次验证范围

- 本机 Jaunt 未提供原生 Intl。仓库内仍有基于 BCL 的有限数字格式化回退，但 H-0159、H-0222、H-0223 的原测试涉及 Intl 行为，已按明确不支持规则标记 Abandoned，不据此宣称完整 ECMA-402 支持。

- Release 锁定还原、全解决方案编译和两套程序通过。可信网络默认权限已切换为可信文档默认脚本、外站资源、导航和跨域请求由宿主请求处理器承接，宿主仍可显式关闭脚本或样式资源。`ParseUntrusted` 保持惰性脚本与外部资源关闭。既有 Checks 的 G3 全组、G4 表格、Grid、流式布局、嵌套、伪元素、运行时和 G5 单测通过。
- G1 校准、G2 的 13 组离线配对快照、G3 实现切片预检和 G4 表格/Grid/flow/嵌套预检已在本轮执行并通过。脚本没有认证实际 GPU draws、断批原因、分配、尾延迟、像素差异、同条件 WebView 屏显、长稳、裁剪发布和 NativeAOT，这些仍需独立验收。
- 调整影响 CSS 长度解析、样式更新、Flex、Grid、定位、表单控件、SVG 和帧调度。含视口单位的样式表在视口尺寸变化时重新计算样式。混合长度增加了 BoxSize 的浮点偏移字段，算式按样式表去重并限制总数。分配、尾延迟、GPU 断批原因、实际 draws 和 NativeAOT 尚未验证。
- HtmlDiff 复用现有 Edge 无头基准，1280×900 的 conformance.html 差异为 216,736 像素（18.81%），平均绝对通道误差 22.39，最大 255。结果见 `artifacts/htmldiff/compatibility/`。这次未验证同条件 WebView2 屏显，也未复跑站点列表。

## 第三轮报告后的覆盖登记

本轮只做实现和编译，没有新增测试或执行回归。以下行为应纳入最终覆盖复验，当前均未验证。

- 图片与编码覆盖包括 detached `Image()` 成功 / 失败事件、`TextDecoder` UTF-16 BOM、尾随高代理项与常见多字节编码流式边界。
- CSS 覆盖包括 `:lang()`、`:dir()`、`:nth-child(an+b of S)`、百分比 `min/max/clamp`、多图层渐变、线性像素长度、radial circle / ellipse 与 `hwb/lab/lch/color()`。
- Web API 覆盖包括 File、FileReader 读取 / 中止 / 事件、`Node.compareDocumentPosition()`、StorageManager、scheduler、TreeWalker / NodeIterator、XMLSerializer、popover 反射与 rel-list / script 支持查询。
- 脚本覆盖包括 inline event handler、inline module 与 defer/module 的文档顺序。渲染覆盖包括 `hr` UA 样式、float clearance 和末尾块外边距折叠。SiteCompare 还需复验同址导航循环抑制与有界异常详情记录。
- iframe 定时器覆盖应包含 `setTimeout` / `setInterval` 到期推进、取消后重新聚合最早唤醒时间、嵌套 iframe、子文档卸载，以及父子共享页面时钟。实现通过宿主任务调度唤醒顶层帧，未来任务时间不会持续触发逐帧绘制。本项尚未运行行为测试。
- 媒体播放仍需真实宿主提供 `IHtmlMediaPlayer` 解码与音频输出适配器；仓库当前没有可连接的播放器实现，不能把空 handler 视为已支持。
- Jaunt 全局属性缓存版本更新需要覆盖定义、删除、动态添加后再次读取以及多个脚本间的缓存刷新。

上述条目没有被本次 Release 编译覆盖为行为断言。编译通过不代表这些动态语义或像素效果已通过验收。
