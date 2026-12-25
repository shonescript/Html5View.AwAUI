# conformance.html 渲染差异分析（ShoneHtm vs WebView2）

> 单独汇总报告，供开发团队按优先级修复。数据来自 `tools/Shone.Html5View.HtmlDiff/conformance.html`（70 个用例、141 个探针、5 个 canvas、9 张图片）在 ShoneHtm 与本机 WebView2 上的同页对照。

## 1. 结论摘要

- **能力面一致**：两侧 `capabilities` 27 项探测全部相同（`getComputedStyle`/`requestAnimationFrame`/`matchMedia`/`localStorage`/`customElements`/`IntersectionObserver`/`ResizeObserver`/`fetch`/`Promise`/`classList`/`canvas2d`/`JSON`/`dataset` 等），页面自检 `errors` 均为 0，探针数量同为 141、用例同为 70。**不是"大面积不可用"，而是"局部渲染与度量不精确"**。
- **像素层面已高度接近**：按用例对齐后（消除纵向漂移），70 个用例平均 `changedRatio = 0.0653`、`meanChannelError = 6.15`；最好 0.034（`c-html-headings`），最差 0.117（`c-js-classlist`）。
- **但存在 12 类可定位的确定性缺陷**，其中 4 类会直接改变用户可见结果：
  1. **Canvas `getImageData` 像素预算只有 4096 px**（=64×64），320×80 的常规画布读取即抛 `RangeError: Canvas pixel budget exceeded`，导致页面无法自检 canvas 内容（绘制本身正常）。
  2. **表单控件完全没有 UA 默认样式**：无边框、无内边距、控件字体/高度不继承浏览器默认值，`input` 宽 134px vs 156px、`button` 高 31.9px vs 23.6px、`textarea` 高 67.9px vs 53.8px、`select` 高 25px vs 18.4px，`fieldset` 宽 769px 不收缩。
  3. **边框样式只支持 `solid`**：`dashed`/`dotted`/`double` 被丢弃（`border-top-style` 计算值回落到 `none`），视觉上所有虚线/点线/双线边框都变成无边框。
  4. **`radial-gradient(circle at center, …)` 整体失效**：`at <position>` 语法未解析，声明被丢弃，`background-image` 计算值为 `none`，径向渐变不绘制。
- **另有 4 类度量/API 缺口**：`word-break`/`overflow-wrap` 完全未实现（长串不断行）、`vertical-align` 未实现行内基线位移（`sub`/`sup`）、`list-style-type`/`text-indent`/`resize` 未在计算样式中暴露、破损图片不渲染 alt 文本。
- **必须排除的环境噪声**：WebView2 宿主窗口 DPR = 1.25，Chromium 会把边框宽度吸附到设备像素（1px → 0.8px、3px → 2.4px），因此 WebView2 报告的 `border-top-width`/`outline-width`/canvas 尺寸（321.6×81.6）与 CSS 精确值不同。**ShoneHtm 的取值（1px、3px、320×80）才是规范值**，不要按此"差异"改引擎。

## 2. 验证方法与口径

### 2.1 工具链（均为本仓库自有工具）

| 步骤 | 命令 | 产物 |
| --- | --- | --- |
| ShoneHtm 渲染 | `dotnet run -c Release --project tools/Shone.Html5View.HtmlDiff -- --html tools/Shone.Html5View.HtmlDiff/conformance.html --output artifacts/htmldiff/conformance --real-fonts --full-page --settle-ms 800 --report-id report` | `html5view.ppm`（1280×11980 整页）、`report.element.json`（页面自检报告）、`report.json` |
| WebView2 基线 | `dotnet run -c Release --project tools/Shone.Html5.WebViewProbe -- --sites artifacts/htmldiff/conformance-sites.json --output artifacts/htmldiff/conformance-webview --wait-ms 2500 --nav-timeout 15000 --scroll-captures artifacts/htmldiff/scroll-plan.json` | `conformance.png`（视口）、`conformance-<caseId>.png`（70 张逐用例视口截图）、`report.json`（含页面自检报告原文） |
| 报告比对 | `node artifacts/htmldiff/compare-reports.mjs` | `conformance/report-diff.json` |
| 像素比对 | `node artifacts/htmldiff/compare-cases.mjs` | `cases/<caseId>.png`（左 ShoneHtm / 右 WebView2）、`case-metrics.json` |

### 2.2 对齐口径

- 两侧跑**同一份 HTML、同一段自检脚本**，脚本把实测值写入 `#report`，因此 DOM/样式/盒模型差异是数值可比，而非目测。
- ShoneHtm 侧使用真实系统字体（`AwAUI.Text.DefaultTextEngine` + `Microsoft YaHei`/`Segoe UI`），WebView2 侧为 Chromium Skia；剩余的字形抗锯齿差异构成每例 3%–5% 的基线噪声。
- 整页高度：ShoneHtm `11979`，WebView2 `11871`（差 108px，全部来自下述表单/列表/换行缺陷）。
- WebView2 只截视口，故按用例 `scrollTo(case.y)` 逐个截图，再与 ShoneHtm 整页图按**各自**的用例顶边裁剪对齐比较（消除累计漂移）。

## 3. 总览数据

| 指标 | ShoneHtm | WebView2 |
| --- | --- | --- |
| 页面高度 | 11971 px | 11871 px |
| DOM 节点 | 1828 | 675（`document.querySelectorAll('*')`） |
| 用例数 / 探针数 | 70 / 141 | 70 / 141 |
| 脚本错误（页面 `errors`） | 0 | 0 |
| 能力探测差异 | 无（27/27 相同） | 无（27/27 相同） |
| canvas 可读像素 | 5/5 抛 `Canvas pixel budget exceeded` | 5/5 正常（lit 9036 / 25200 / 2031 / 7250 / 16992） |

### 3.1 按用例类别的像素差异（对齐后）

| 类别 | 用例数 | 平均 changedRatio | 平均 meanChannelError | 最差用例 |
| --- | --- | --- | --- | --- |
| 文档 | 10 | 0.0425 | 4.17 | `c-html-entities` 0.0509 |
| 表单 | 8 | 0.0700 | 6.18 | `c-form-misc` 0.0989 |
| 排版 | 10 | 0.0560 | 4.71 | `c-type-font` 0.0774 |
| CSS | 17 | 0.0630 | 4.90 | `c-css-background` 0.1094 |
| SVG | 11 | 0.0660 | 8.65 | `c-svg-img` 0.0835 |
| 图片 | 3 | 0.0745 | 9.03 | `c-img-fit` 0.0768 |
| Canvas | 5 | 0.0889 | 7.81 | `c-canvas-transform` 0.1034 |
| 动态 | 6 | 0.0931 | 7.98 | `c-js-classlist` 0.1168 |
| **合计** | **70** | **0.0653** | **6.15** | — |

> 说明：`Canvas`/`动态`/`SVG`/`图片` 四类基线偏高，主要是文字栅格化差异（AwAUI 软件渲染 vs Chromium Skia）与动画/滤镜渲染差异，不是结构性错误。

### 3.2 探针级差异分布

- 计算样式值差异：**23 / 141**（全部集中在下表列出的属性）。
- 几何（位置/尺寸）差异：**131 / 141**，但绝大多数是纵向累计漂移（`dy`），真正独立的尺寸差异见 3.3。
- 属性缺失（页面 `missing` 数组）：`vertical-align`、`list-style-type`（ul/ol）、`resize`。

### 3.3 独立几何差异（排除累计漂移）

| 用例 | 探针 | ShoneHtm | WebView2 | 差异 | 根因 |
| --- | --- | --- | --- | --- | --- |
| 表单 | `fieldset` | 宽 1236 / 高 129 | 宽 467 / 高 194 | 宽 +769、高 −65 | fieldset 无 UA 边框/内边距，且未实现 `min-inline-size: min-content` |
| 文档 | `ul`（含嵌套 ul） | 高 112 | 高 84 | +28 | 嵌套列表未清零 UA 外边距（各多 14px） |
| 排版 | `wrap-break-all` | 高 +21 | 基准 | +21 | `word-break: break-all` 未实现，按默认规则断行 |
| 排版 | `wrap-anywhere` | 高 −21 | 基准 | −21 | `overflow-wrap: anywhere` 未实现，长串不换行而溢出 |
| 表单 | `textarea` | 高 67.93 | 53.8 | +14.13 | textarea 无 UA 默认尺寸/字体 |
| 表单 | `select-multi` | 94×88 | 90.4×79.2 | +3.6×+8.8 | select 无 UA 尺寸/行高 |
| 表单 | `button` | 高 31.93 | 23.6 | +8.33 | button 无 UA 默认行高/内边距 |
| 排版 | `inline-sub` | 高 −5.55 | 基准 | −5.55 | `sub`/`sup` 无基线位移（`vertical-align` 未实现） |
| 文档 | `details-open` | 高 +4 | 基准 | +4 | `details`/`summary` 标记盒与间距不同 |
| CSS | `float-wrap` | 高 +8 | 基准 | +8 | 浮动行盒高度与清除规则细节偏差 |
| 图片 | `img-broken` | 160×56 | 139×21 | +21×+35 | 破损图片不画 alt 文本，按自定义尺寸留白 |
| 图片 | `img-broken-nosize` | 宽 77 | 93 | −16 | alt 文本宽度按引擎字体计算，与 Chromium 不同 |
| 图片 | `img-svg` | 固有尺寸 120×60 | 300×150 | 固有尺寸规则不同 | SVG 作图片时未实现"无固有尺寸则用 300×150 替换元素默认尺寸" |
| 图片 | `fit-fill/contain/cover` | 固有 80×40 | 300×150 | 同上 | 同上 |
| 动态 | `js-click` | 宽 −11 | 基准 | −11 | 动态插入节点的行内盒宽度计算偏差 |

## 4. 渲染差异的代码根源（按修复优先级）

### P0-1 Canvas 像素预算过小，导致任何常规画布无法读回像素

- 现象：`getImageData(0,0,320,80)` 直接抛 `RangeError: Canvas pixel budget exceeded`，5 个 canvas 用例全部采集失败。
- 位置：`src/Shone.Html5.Core/PageScript.Canvas.cs:314-317`

```js
function pixelSize(w,h) {
  if (!w || !h) throw new DOMException('Empty image','IndexSizeError');
  if (w*h>4096) throw new RangeError('Canvas pixel budget exceeded');   // 4096 = 64×64
}
```

- 影响面：任何做像素级读回（截图、指纹、图像处理、动画采样、自动化测试）的站点都会整段脚本失败。
- 建议：把 4096 改为**单边上限 + 总字节上限**（例如单边 ≤ 8192、总计 ≤ 16 M 像素或 64 MiB），并复用已有的 `chargePixels` 记账（`PageScript.Canvas.cs:320-335`）而不是硬编码 4096；同时把 `ImageData` 构造与 `getImageData` 的预算区分开。

### P0-2 表单控件缺失 UA 默认样式

- 现象：`input` 的 `border-top-width` 计算值为 `0px`、`padding-left` 为 `0px`（Chromium 为 1.6px/2px）；`button`/`select`/`textarea` 高度偏大；`fieldset` 无边框内边距且不收缩宽度；视觉上输入框是一块无边框白底（见 `artifacts/htmldiff/cases/c-form-text.png`）。
- 位置：`src/Shone.Html5.Core/CssComputed.cs:14-140` 的 `Resolve()` 只对标题/列表/表格等给了 UA 默认值，**没有任何 `input`/`select`/`textarea`/`button`/`fieldset` 分支**；绘制侧 `src/Shone.Html5.Core/LayoutTree.Paint.cs:615-682` 只画控件文本，不画 UA 外观。
- 建议：补一组 UA 默认（边框、内边距、控件字体 13.33px Arial 系、行高、`size` 属性对应的宽度换算、`fieldset` 的 `min-inline-size: min-content` 与 `border: 2px groove` + `padding`），并在 `PaintFormControl` 中绘制边框/背景/焦点环。

### P0-3 边框样式只支持 `solid`

- 现象：`border:3px dashed/dotted/double` 的元素计算值回落为 `border-top-style: none`、`border-top-width: 0px`，视觉上完全没有边框。
- 位置：`src/Shone.Html5.Core/CssBox.cs:64`（`token is "solid" or "none" or "hidden" || outline && token is "dashed" or "dotted"` —— `dashed`/`dotted` 仅对 outline 放行，`double` 完全未支持）；计算值序列化 `src/Shone.Html5.Core/LayoutTree.Computed.cs:194-197` 只会输出 `solid`/`none`/`hidden`。
- 建议：把虚线/点线/双线纳入边框样式枚举，绘制层用 dash 数组/双线两次描边实现；计算值同步输出真实样式名。

### P0-4 `radial-gradient` 的形状与位置语法未实现

- 现象：`background-image: radial-gradient(circle at center,#ffffff,#8a8a8a)` 整条声明被丢弃，计算值为 `none`，不绘制（见 `artifacts/htmldiff/cases/c-css-background.png` 左侧对应位置为空白）。
- 位置：`src/Shone.Html5.Core/CssGradient.cs:69` 仅在首段**恰好**等于 `"circle"`/`"ellipse"` 时识别形状，`"circle at center"` 会落入颜色解析分支并 `TryColor` 失败 → 整条声明返回 false。
- 建议：在渐变解析器里支持 `<shape> at <position>` 组合，并透传位置到 `RadialGradientBrush`（`CssGradient.cs:23-27` 已具备 brush 构造能力，只差参数解析）。

### P1-5 `word-break` / `overflow-wrap` 完全未实现

- 现象：`word-break:break-all` 的长 URL 未按字符断行（比基准多 21px）；`overflow-wrap:anywhere` 的长串不换行而溢出（比基准少 21px）。
- 位置：全仓 `src/Shone.Html5.Core` 检索 `word-break`/`break-all`/`overflow-wrap`/`anywhere` **无任何实现**；断行逻辑集中在 `src/Shone.Html5.Core/LayoutTree.cs:1373` 的 `WhiteSpace` 分支，只处理 `pre`/`pre-wrap`/`break-spaces`。
- 建议：在文本断行层增加 `break-all`（任意字符断点）与 `anywhere`（长单词优先断行且影响 min-content 尺寸）两种模式。

### P1-6 `vertical-align` 行内基线位移未实现

- 现象：`H<sub>2</sub>O`、`x<sup>2</sup>` 行高比基准少 5.55px；`getComputedStyle(el).verticalAlign` 为空（页面 `missing` 报告该项）。
- 位置：`vertical-align` 只映射到表格单元格对齐（`src/Shone.Html5.Core/CssComputed.cs:37-42,175`，`CellAlign`），行内盒没有基线偏移实现；计算样式序列化表（`src/Shone.Html5.Core/LayoutTree.Computed.cs`）无 `vertical-align` 分支。
- 建议：为 `sub`/`sup`/`baseline`/`middle` 等实现行内基线偏移，并在计算样式中暴露该属性。

### P1-7 嵌套列表未清零 UA 外边距

- 现象：含嵌套 `ul` 的列表比基准高 28px（= 嵌套列表上下各 14px）。
- 位置：`src/Shone.Html5.Core/CssComputed.cs:45-52` 给 `ul`/`ol` 一律套用 `spacing = 1`（外边距 = 1em），未区分"列表项内的列表"。
- 建议：参照 Chromium UA 表，列表内的 `ul`/`ol` 外边距置 0（同时保留顶层列表 1em 外边距）。

### P1-8 破损图片不渲染 alt 文本

- 现象：`img-broken` 渲染为 160×56 空白块（基准为 139×21 的 alt 文本行）；无尺寸的 `img-broken-nosize` 宽 77 vs 93。
- 位置：`src/Shone.Html5View` 全域检索无 alt 文本绘制路径（`HtmlDocument.Images.cs` 只处理解码成功的位图，`LayoutTree.Paint.cs:619-626` 仅画 `img` 的图像内容）。
- 建议：图片加载失败时按 alt 文本生成行内占位盒（文本 + 破图标），宽度按字体度量而非 CSS 指定尺寸。

### P1-9 SVG 作为图片时的固有尺寸规则不符

- 现象：`img-svg` 的 `naturalWidth/naturalHeight` 为 120×60（基准 300×150）；`fit-fill/contain/cover` 固有尺寸 80×40（基准 300×150）。
- 位置：SVG 矢量加载在 `src/Shone.Html5View/SvgImage.cs`，其固有尺寸取自 `viewBox`/属性；Chromium 对"无固有尺寸的 SVG 图片"回落到替换元素默认尺寸 300×150。
- 建议：区分"有固有尺寸"与"仅有 viewBox"两种情况，后者在 `naturalWidth/naturalHeight` 上回落到 300×150。

### P2-10 计算样式 API 暴露缺口

- 现象：页面 `missing` 报告 `vertical-align`、`list-style-type`（ul/ol）、`resize`；另有 `text-indent` 返回 `2em` 而非解析后的 `28px`；`background-image` 返回作者原文（`linear-gradient(to right,#0b4f8a,#f5c542)`）而非规范化的 `rgb()` 形式。
- 位置：`src/Shone.Html5.Core/LayoutTree.Computed.cs:150-238` 的计算值 switch 缺少 `vertical-align`/`list-style-type`/`resize`/`text-indent`，未命中时回落到"行内样式原文"（`CssCascade.GetProperty`），于是作者值原样返回或返回空串。
- 建议：补齐这些属性的计算值；`text-indent` 等相对单位按当前字体解析为 px；颜色统一序列化为 `rgb()`。

### P2-11 `pre`/`code` 的等宽族默认值未反映到计算样式

- 现象：`pre` 的 `font-family` 仍返回正文的 `"Microsoft YaHei", "Segoe UI", Arial, sans-serif`，基准为 `monospace`（排版本身按等宽渲染，字形宽度正常）。
- 位置：`src/Shone.Html5.Core/CssComputed.cs:79` 已把 `code`/`pre`/`kbd`/`samp` 的族设为 `GenericFamily.Monospace`，但 `src/Shone.Html5.Core/LayoutTree.Computed.cs:213` 优先返回继承来的 `s.FontList.Source`，导致计算值仍是父级字体列表。
- 建议：UA 默认族应覆盖继承的 `FontList`，或在序列化时优先输出 `GenericFamily`。

### P2-12 WebView2 侧 DPR 1.25 造成的"假差异"（**不要改引擎**）

- 现象：WebView2 报告 `hr` 边框 `0.8px`、`outline-width` 2.4px（作者写 3px）、canvas 元素 321.6×81.6（作者写 320×80 + 1px 边框）。
- 原因：WebView2 宿主窗口 DPR = 1.25（快照 1600×1125 对应 1280×900 CSS px），Chromium 会把边框宽度吸附到整数设备像素（1 CSS px → 0.8 CSS px，3 CSS px → 2.4 CSS px）。
- 结论：这些是浏览器渲染环境差异，**不是 ShoneHtm 缺陷**；ShoneHtm 给出的 1px/3px/320×80 才是规范值。建议在后续对照中把 WebView2 侧的边框类测量改为"作者值"或显式标注 DPR，避免误报。

## 5. 修复优先级清单

| 优先级 | 问题 | 影响用例/站点 | 修改入口 | 验收口径 |
| --- | --- | --- | --- | --- |
| P0 | Canvas 像素预算 4096 → 单边/总量上限 | 5 个 canvas 用例；所有像素读回站点 | `src/Shone.Html5.Core/PageScript.Canvas.cs:314` | `getImageData(0,0,320,80)` 不抛错，lit 计数与基准同量级 |
| P0 | 表单控件 UA 默认样式 | 8 个表单用例；全部表单站点 | `src/Shone.Html5.Core/CssComputed.cs:14`、`LayoutTree.Paint.cs:646` | `input` 宽 156/高 21.6、`button` 高 23.6、`fieldset` 收缩至内容宽 |
| P0 | 边框样式 dashed/dotted/double | `c-css-border`、所有虚线分隔 | `src/Shone.Html5.Core/CssBox.cs:64`、`LayoutTree.Computed.cs:194` | `border-top-style` 计算值与基准一致且可见 |
| P0 | `radial-gradient` 的 `at <position>` | `c-css-background`、渐变站点 | `src/Shone.Html5.Core/CssGradient.cs:69` | `background-image` 不为 `none`，像素与基准一致 |
| P1 | `word-break` / `overflow-wrap` | `c-type-wrap`、长串布局站点 | `src/Shone.Html5.Core/LayoutTree.cs:1373` | 两段用例高度差 ≤ 1px |
| P1 | `vertical-align` 行内基线 | `c-html-inline`、上下标站点 | `src/Shone.Html5.Core/CssComputed.cs:37` | `inline-sub` 高度差 ≤ 1px，计算值非空 |
| P1 | 嵌套列表外边距 | `c-html-lists` | `src/Shone.Html5.Core/CssComputed.cs:45` | `ul` 高度 84（基准） |
| P1 | 破损图片 alt 文本 | `c-img-broken` | `src/Shone.Html5View/HtmlDocument.Images.cs`、`LayoutTree.Paint.cs:619` | 破损图显示 alt 文本，行高 ≈ 21px |
| P1 | SVG 图片固有尺寸回落 300×150 | `c-img-fit`、`c-img-svg` | `src/Shone.Html5View/SvgImage.cs` | `naturalWidth/Height` 与基准一致 |
| P2 | 计算样式暴露缺口（`vertical-align`/`list-style-type`/`resize`/`text-indent`） | 页面 `missing` 项 | `src/Shone.Html5.Core/LayoutTree.Computed.cs` | 页面 `missing` 数组为空 |
| P2 | `pre`/`code` 等宽族计算值 | `c-html-block` | `src/Shone.Html5.Core/CssComputed.cs:79` | `pre` 计算值含 `monospace` |
| — | DPR 1.25 边框吸附 | 全部用例 | 不改引擎，改进对照口径 | 在报告中标注或改用作者值比对 |

## 6. 证据路径

- ShoneHtm 整页截图（1280×11980）：`artifacts/htmldiff/conformance/html5view.ppm`
- ShoneHtm 页面自检报告：`artifacts/htmldiff/conformance/report.element.json`
- ShoneHtm 渲染报告（含引擎指标）：`artifacts/htmldiff/conformance/report.json`
- WebView2 基线与逐用例截图：`artifacts/htmldiff/conformance-webview/`（`conformance.png` + 70 张 `conformance-<caseId>.png`）
- WebView2 自检报告原文：`artifacts/htmldiff/conformance-webview/report.json`
- 探针级差异：`artifacts/htmldiff/conformance/report-diff.json`
- 逐用例像素指标：`artifacts/htmldiff/case-metrics.json`
- 逐用例并排图（左 ShoneHtm / 右 WebView2）：`artifacts/htmldiff/cases/<caseId>.png`
- 比对脚本：`artifacts/htmldiff/compare-reports.mjs`、`artifacts/htmldiff/compare-cases.mjs`、`artifacts/htmldiff/image-io.mjs`

## 7. 本轮为工具增强（非引擎改动）

为支撑上述对照，本轮只扩展了测试工具，未修改引擎：

- `tools/Shared/StaticPageRenderer.cs`：新增 `CreateTextEngine()`（真实系统字体）与 `RenderPage()`（支持 settle 泵帧、整页绘制、`#report` 导出），原有 `Render`/`RenderLive` 行为与默认 `TestTextEngine` 保持不变。
- `tools/Shone.Html5View.HtmlDiff/Program.cs`：新增 `--real-fonts`、`--full-page`、`--settle-ms`、`--report-id`，整页截图与基线尺寸校验按实际渲染尺寸比对。
- `tools/Shone.Html5.WebViewProbe/SitesProbe.cs`：指标脚本新增 `reportText`（抓取页面 `#report`），并新增 `--scroll-captures` 按用例滚动截图。

## 8. 未验证项

- 本报告只覆盖 `conformance.html`（自包含、无外网资源）；真实站点的字体回退链、阴影/滤镜合成、动画插值未在此页覆盖。
- 阴影/滤镜/混合模式的像素差（`c-css-shadow` 0.0896、`c-svg-filter` 等）未逐项拆分，文字栅格化噪声与真实实现差异尚未分离。
- WebView2 侧 DPR 为 1.25，未在 DPR=1 下复测；如需精确像素基线，应把 WebView2 宿主改为 96 DPI 或把 CSS 像素与设备像素分离后重采。
- 表单控件 UA 样式修复后，需连带验证交互态（focus 环、选区、禁用态、placeholder 着色）是否与基准一致。
- 未验证 `word-break`/`overflow-wrap` 在嵌套 flex/grid 容器中的表现。
