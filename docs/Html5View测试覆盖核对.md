# ShoneHtml 测试与 Html5View 覆盖核对

盘点日期为 2026-12-25。本记录仅统计外部参考项目的测试声明与文件主题，不复制测试实现、输入 fixture 或资源。

## 结论

**两套测试仍未完全对等。** [逐项追踪表](Html5View测试逐项追踪.csv)按方法记录 660 条，当前 363 条标记通过，297 条部分覆盖，0 条待落实。`VerifyCoverage.ps1` 已核对 947 个编号执行。Html5View 核心程序直接运行通过 926 项，AwAUI 程序通过 36 项。部分项目只验证了宿主边界，限制已在追踪表和集中补全记录中披露。参考项目按参数展开共 1,141 项。核心项目 352 个 Fact、176 个 Theory、557 组 InlineData，另有六个动画方法各三组 MemberData，共 927 项。AwAUI 项目 96 个 Fact、36 个 Theory、118 组 InlineData，共 214 项。

| 测试项目 | 参考方法 | 通过 | 部分 | 待落实 | 已运行编号分支 | 原有分组 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Shone.Html5View.Tests | 528 | 339 | 189 | 0 | 916 | 7 |
| Shone.Html5View.AwAUI.Tests | 132 | 24 | 108 | 0 | 31 | 5 |

每个方法只计一次。编号后的方括号表示参数分支，原有分组单独报数。947 个编号执行来自两个程序的运行日志，另有未编号的启动、生命周期和宿主检查。H-0295 已验证脚本点击和宿主点击的监听器快照、动态重挂、接收者与派发结束后的微任务顺序。脚本引擎切换等依赖其他引擎的行为仍受单引擎约束，未计通过。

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
- 本阶段已执行两套 Release 测试程序和 VerifyCoverage，947 个编号执行已核对，Html5View 核心程序 926 项通过，AwAUI 程序 36 项通过。追踪表 660 条已全部登记，其中 363 条标记 Passed、297 条标记 Partial，Partial 项目的宿主边界和能力限制已逐项写入 Result。G1 校准、G2 的 13 组离线配对快照、G3 实现切片预检和 G4 表格/Grid/flow/嵌套预检均通过。G2 脚本明确性能门仍待独立认证，G3/G4 脚本也不代表屏幕性能或发布验收。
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

在仓库根目录执行以下命令。脚本依次执行两个 Release 程序并核对清单中的项目、方法和参数序号。未登记、重复、漏跑及失败均会返回非零退出码。加上 `-RequireComplete` 还会检查 660 条是否全部标记 Passed。本轮基础核对通过，`-RequireComplete` 按预期因 297 条 Partial 返回失败。命令输出保存在 `artifacts/compatibility/`。

```powershell
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
powershell -ExecutionPolicy Bypass -NoProfile -File tests/Shone.Html5View.Tests/VerifyCoverage.ps1
```

最近一次直接运行结果为 Html5View 核心程序 926 项通过，AwAUI 程序 36 项通过。VerifyCoverage 已核对 947 个编号执行，追踪表不再有 Pending。`-RequireComplete` 仍因宿主能力和未实现浏览器等价语义的 Partial 项返回失败。G1/G2/G3/G4 预检已经完成，性能门和发布级性能验收仍需单独测量。

逐项断言必须独立编写，核对正例、反例和动态更新。脚本只核实运行记录，断言与原需求的对应关系仍需人工复查。处理受限条目时要记录未满足的能力及限制依据。

## 本次验证范围

- 本机 Jaunt 未提供 Intl。数字格式化通过 BCL 回退实现十进制、部分货币、分段和选项校验。已验证 H-0222 和 H-0223 的七个分支，未验证完整 ECMA-402 或其他平台的原生 Intl。

- Release 锁定还原、全解决方案编译和两套程序通过。可信网络默认权限已切换为可信文档默认脚本、外站资源、导航和跨域请求由宿主请求处理器承接，宿主仍可显式关闭脚本或样式资源。`ParseUntrusted` 保持惰性脚本与外部资源关闭。既有 Checks 的 G3 全组、G4 表格、Grid、流式布局、嵌套、伪元素、运行时和 G5 单测通过。
- G1 校准、G2 的 13 组离线配对快照、G3 实现切片预检和 G4 表格/Grid/flow/嵌套预检已在本轮执行并通过。脚本没有认证实际 GPU draws、断批原因、分配、尾延迟、像素差异、同条件 WebView 屏显、长稳、裁剪发布和 NativeAOT，这些仍需独立验收。
- 调整影响 CSS 长度解析、样式更新、Flex、Grid、定位、表单控件、SVG 和帧调度。含视口单位的样式表在视口尺寸变化时重新计算样式。混合长度增加了 BoxSize 的浮点偏移字段，算式按样式表去重并限制总数。分配、尾延迟、GPU 断批原因、实际 draws 和 NativeAOT 尚未验证。
- HtmlDiff 复用现有 Edge 无头基准，1280×900 的 conformance.html 差异为 216,736 像素（18.81%），平均绝对通道误差 22.39，最大 255。结果见 `artifacts/htmldiff/compatibility/`。这次未验证同条件 WebView2 屏显，也未复跑站点列表。
