# SiteCompare 与 conformance.html 第三轮复测报告（ShoneHtm vs WebView2）

## 0. 快照与口径

- 代码快照：`HEAD 652a4f1` + 工作区未提交改动（14 个文件，+415 / −18，集中在 `PageScript.*`、`HtmlDocument.*` 与测试工具 `tools/Shared/StaticPageRenderer.cs`）。`dotnet build Html5View.slnx -c Release --no-restore` 通过（0 警告 0 错误）。
- `SiteCompare` 第三轮：`--live --real-fonts --dump-html`，左侧为真实系统字体的 ShoneHtm live 渲染，右侧沿用 `artifacts/sitecompare/webview38/` 的 WebView2 基线（未重采，见第 6 节）。
- `HtmlDiff` 第三轮：conformance.html 70 个用例、141 个探针，左侧整页 1280×11939（`--real-fonts --full-page --settle-ms 1500`），右侧 `artifacts/htmldiff/conformance-webview/` 基线（本轮未重采）。
- 对比基线：`live38-fonts`（真实字体二轮/第四轮）与 `conformance/`（二轮）。第二轮报告：`docs/SiteCatalog首页渲染二轮截图对比分析.md`、`docs/conformance.html 渲染差异分析.md`。

## 1. 结论摘要

- **SiteCompare**：37/38 完成渲染，仅 `juejin` 失败（同址导航循环被 16 次上限拦截，耗时 27.6s）。36 个共同可对照站点平均 `changedRatio 0.618→0.617`、`meanChannelError 81.31→78.16`、`layoutError 79.60→76.63`，整体基本持平、误差略降；`bilibili` 由失败转为可渲染（0.819），`zhihu`（0.732→0.592）、`youku`（0.990→0.942，误差 212.57→111.03）、`gitee`、`xiaohongshu` 改善，但 `cnblogs`、`sohu`、`ifeng`、`gov`、`douban` 出现 0.01~0.05 量级回退；脚本错误覆盖 20 站、45 条（上轮 19 站）。
- **HtmlDiff**：70 用例平均 `changedRatio 0.0653→0.0660`、`meanChannelError 6.15→6.13`，整页高度差由 100px 收窄到 68px（11939 vs 11871）；样式不一致探针 23/141→9/141，计算样式缺失探针 4→0，68/70 用例的独立几何仍在 1px 阈值外（主要是跨用例累计 `dy` 与行盒高度）。
- **已确认修复**：Canvas 像素读回（5/5 可读、lit 计数与基准同量级）、表单控件 UA 样式与 `fieldset` 收缩宽度、`dashed/dotted/double` 边框、`radial-gradient`、`word-break/overflow-wrap`、`vertical-align`、嵌套列表外边距、破损图 alt 文本、`pre/code` 等宽族计算值。
- **仍残留**：`hr` 无 UA 默认边框（0px vs 1.6px，真实缺口）；表单/行内盒高度系统性偏大（`fieldset +4.42`、`details-open +4`、`pre +6.53`、`float-wrap +8`、`font-mono +2.18`、`d-inline +1.8`、input/textarea/button +0.8~1.13）；`img-broken`/`fit-*` 尺寸略大；`canvas-text` 字形栅格 lit 1574 vs 2031；`c-html-anchor` 像素差 0.0466→0.0654 成为文档类最差。
- **SiteCompare 新暴露/未解问题**：`juejin` 同址导航循环；`iqiyi` 的 `TextDecoder` 只支持 UTF-8；`arc`/`amap`/`hainan-tax`/`zhihu` 的 `TypeError: object is not a constructor` 与 body 仅 SCRIPT、高度 0；`xiaohongshu` 内容高度发散到 2,570,594px；`bilibili` 仍触达 768MiB 跟踪分配预算；`charAt` 未定义错误仍是第一大脚本错误（13 次）。

## 2. SiteCompare 第三轮复测（38 站）

### 2.1 通过率

| 指标 | 二轮（live38，占位字体） | 真实字体基线（live38-fonts） | 第三轮（live38-r3） |
| --- | --- | --- | --- |
| 渲染成功 | 32/38 | 37/38 | 37/38 |
| 失败站 | 6（CSS 复杂度/变量、Float exclusion、分配、调用栈等） | bilibili（分配预算） | juejin（导航循环） |
| 可对照像素指标站数 | 32 | 37 | 37（含 bilibili） |

`juejin` 失败错误：`Document navigation limit exceeded: https://juejin.cn/ -> https://juejin.cn/ -> …`（8 次同址后触发 16 次上限；`req=0`，耗时 27655ms）。

### 2.2 与真实字体基线（live38-fonts）的像素指标对比

36 个两轮均可对照站点（剔除 juejin 本轮失败、bilibili 上轮失败）：

| 指标 | 第二轮 | 第三轮 | 变化 |
| --- | --- | --- | --- |
| `changedRatio` 均值 | 0.6184 | 0.6167 | −0.0017 |
| `meanChannelError` 均值 | 81.31 | 78.16 | −3.15 |
| `layoutError` 均值 | 79.60 | 76.63 | −2.97 |

第三轮 37 个可对照站点整体均值为 `changedRatio 0.6222`、`meanChannelError 78.26`、`layoutError 76.81`。

主要变化站点：

| 站点 | 二轮 changed / err | 第三轮 changed / err | 判定 |
| --- | --- | --- | --- |
| `zhihu` | 0.732 / 53.88 | 0.592 / 40.71 | 明显改善（但内容仍近空白，见 2.3） |
| `youku` | 0.990 / 212.57 | 0.942 / 111.03 | 明显改善 |
| `bilibili` | 失败 | 0.819 / 81.76 | 由失败转为可渲染（仍超分配预算） |
| `xiaohongshu` | 0.979 / 204.80 | 0.973 / 196.69 | 略改善（高度仍发散） |
| `gitee` | 0.946 / 55.25 | 0.939 / 53.47 | 略改善 |
| `arc` | 0.348 / 73.28 | 0.342 / 73.76 | 基本持平 |
| `ifeng` | 0.603 / 84.65 | 0.625 / 87.67 | 回退 |
| `gov` | 0.504 / 61.41 | 0.522 / 62.08 | 回退 |
| `douban` | 0.615 / 37.61 | 0.628 / 37.97 | 小幅回退 |
| `sohu` | 0.463 / 57.89 | 0.509 / 57.59 | 回退（误差略降） |
| `cnblogs` | 0.279 / 23.92 | 0.306 / 26.02 | 回退 |
| `baidu` | 0.067 / 9.66 | 0.072 / 10.31 | 微幅回退 |
| `juejin` | 0.681 / 19.13 | 失败 | 新增失败 |

### 2.3 失败与异常站点诊断

| 站点 | 第三轮结果 | 直接证据 | 根因线索 |
| --- | --- | --- | --- |
| `juejin` | failed，27655ms | `Document navigation limit exceeded: https://juejin.cn/ -> …`（同址 8 次），`req=0` | 页面脚本/导航路径反复请求同址文档替换；`LiveHost` 逐次 `CompleteTrustedNavigation` 后再次触发，属于需要引擎或宿主侧同址导航抑制/幂等处理的场景，也需确认是否是 `location` 赋值被脚本循环触发。 |
| `iqiyi` | rendered-live，nodes 52，h=0 | `RangeError: Unsupported encoding` | `src/Shone.Html5.Core/PageScript.Data.cs:151-154`：`TextDecoder` 构造器只接受 `utf-8/utf8/unicode-1-1-utf-8`，站点解码非 UTF-8 编码（如 gbk/gb18030/utf-16）即抛错并中断首屏脚本。 |
| `arc` | rendered-live，nodes 2199，h=0；`--dump-html` 显示 body 仅 5 个 `SCRIPT` 节点 | `diag-arc` 复现 h=20.3；`diag-blank` 无脚本错误仅 `nodes=2201, h=20.3` | 首屏 DOM 完全依赖脚本挂载；脚本链在 head 中执行但疑似某构造/挂载路径中断且未抛出到 `ScriptErrors`（或模块/异步链被预算截断），需以 `arc.html` 做最小化复现。 |
| `amap` | rendered-live，nodes 603，h=0 | `diag-blank`：`TypeError: object is not a constructor`（nodes 605，h=17.5） | 页面脚本对某个全局对象做了 `new X()`，而该对象在引擎全局上存在但不是构造器；`diag-blank` 与 `live38-r3` 节点数/高度存在波动，说明还受外部资源加载时序影响。 |
| `hainan-tax` | rendered-live，nodes 35，h=0 | `diag-blank`：`nodes=1929, h=900`，`TypeError: object is not a constructor`、`$ is not defined`、`jQuery is not defined` | 首屏依赖 jQuery 与外链脚本；`$`/`jQuery` 未定义说明脚本加载顺序或外链脚本未执行完即开始内联脚本；两次运行结果差异较大，需固定资源加载完成判定。 |
| `zhihu` | rendered-live，nodes 461，h=18.75 | `diag-blank`：`nodes=285, h=937.5`，`TypeError: object is not a constructor` | 与 `amap` 同类的构造器错误；首屏 DOM 取决于脚本，所以不同时序下高度大幅波动（0~937px），像素指标会随运行漂移。 |
| `xiaohongshu` | rendered-live，nodes 1841，h=2,570,594 | `TypeError: Cannot read properties of undefined (reading 'charAt')` | 高度发散到 257 万 px，疑似某元素尺寸/定位被脚本无限撑开或百分比/`vh` 循环计算未收敛；需增加高度上限或定位具体节点。 |
| `bilibili` | rendered-live，nodes 2910，h=5078.89 | `Tracked allocation budget of 805306368 bytes exceeded.` | 已不再整页失败，但仍触达 768MiB 跟踪分配上限，页面在预算截断处停止后续脚本。 |
| `weibo` | rendered-live，nodes 78，h=16 | `undefined is not a function`、`ReferenceError: File is not defined`（`charAt` 等） | 双侧均停留在访客/风控页；`File` 构造函数缺失是引擎缺口（`File` API 未实现），不是该页空白的主因。 |
| `toutiao` | rendered-live，nodes 45，h=16 | `Cannot read properties of undefined (reading 'charAt')` | 风控跳转页；需先补齐 `charAt` 类 DOM 缺失返回值的健壮性，再看能否进入真实首页。 |
| `dianping` / `ctrip` | rendered-live，nodes 58 / 206，h=351 / 600 | 无脚本错误 | 近空白骨架页，与 WebView2 基线对照需确认右侧是否也停在风控/引导页。 |

### 2.4 脚本错误分布（20 站 / 45 条）

| 类型 | 次数 | 明细 |
| --- | --- | --- |
| `TypeError: Cannot read properties of undefined (reading 'charAt')` | 13 | jd、qq、sohu、netease、youku、csdn、xiaohongshu、kuaishou、toutiao、weibo 等 |
| `ReferenceError: $ is not defined` | 7 | cnblogs、fishbowl、hainan-tax 等 |
| `TypeError: Cannot set properties of undefined (setting 'innerHTML')` | 3 | cnblogs、fishbowl、netease |
| `TypeError: Cannot read properties of undefined (reading 'slice')` | 3 | qq 等 |
| `TypeError: object.getAttribute is not a function` | 2 | baidu、sogou |
| `TypeError: Right-hand side of 'instanceof' is not an object` | 2 | kuaishou |
| `ReferenceError: QRCode is not defined` / `FileCache` 初始化前访问 / `Feedback` / `wd_paramtracker` / `File` | 各 1 | ebtool、fishbowl、bing-cn、gov、weibo |
| `TypeError: undefined is not a function` | 1 | weibo |
| `TypeError: Cannot read properties of undefined (reading 'toLowerCase' / 'fn' / 'value' / 'indexOf' / 'focus' / 'controller' / 'iconNormal')` | 各 1 | douban、gov、sohu、sogou、bing-cn、amap 等 |
| `RangeError: Unsupported encoding` | 1 | iqiyi |
| `Tracked allocation budget of 805306368 bytes exceeded.` | 1 | bilibili |

按大类：TypeError 31、ReferenceError 12、RangeError 1、预算 1。与上一轮相比，`charAt` 类错误仍是最大单一来源（13 次），`$` 未定义从少数站扩散到 7 次，说明外链 jQuery/首屏脚本加载完成与执行时序仍是首要脚本问题。

## 3. HtmlDiff 第三轮复测（conformance.html，70 用例）

### 3.1 总览与分类

整体：70 用例平均 `changedRatio 0.0660`、`meanChannelError 6.13`（上轮 0.0653 / 6.15）；页面总高 ShoneHtm 11939 vs WebView2 11871（差 68px，上轮差 100px）。141 个探针中 130 条仍被判定为几何或样式有差异，其中**样式值差异探针 9 条**（上轮 23 条），计算样式缺失探针 0/4。

| 分类 | 用例数 | 三轮 changed / err | 二轮 changed / err |
| --- | --- | --- | --- |
| 文档 | 10 | 0.0454 / 4.02 | 0.0425 / 4.17 |
| 表单 | 8 | 0.0738 / 6.48 | 0.0700 / 6.18 |
| 排版 | 10 | 0.0555 / 4.52 | 0.0560 / 4.71 |
| CSS | 17 | 0.0629 / 4.86 | 0.0630 / 4.90 |
| SVG | 11 | 0.0660 / 8.65 | 0.0660 / 8.65 |
| 图片 | 3 | 0.0745 / 9.03 | 0.0745 / 9.03 |
| Canvas | 5 | 0.0890 / 7.81 | 0.0889 / 7.81 |
| 动态 | 6 | 0.0932 / 7.98 | 0.0931 / 7.98 |

最差用例：`c-js-classlist` 0.1168、`c-js-dom` 0.1119、`c-css-display` 0.1062、`c-css-background` 0.1040（上轮 0.1094）、`c-canvas-transform` 0.1034。最好用例：`c-html-lists` 0.0298（上轮 0.0469）、`c-html-headings` 0.0322、`c-css-grid` 0.0355、`c-html-table` 0.0356（上轮 0.0421）。

### 3.2 第二轮问题修复核对

| 二轮项 | 三轮状态 | 证据（三轮报告） |
| --- | --- | --- |
| P0-1 Canvas 像素预算 4096 | **已修复** | 5/5 canvas `painted=true`、无 `Canvas pixel budget exceeded`；读回 lit：shapes 9074/9036、gradient 25200/25200、transform 7268/7250、composite 16992/16992，仅 `canvas-text` 1574 vs 2031（字形栅格差异）。 |
| P0-2 表单 UA 默认样式 | **基本修复** | `in-text` 高 22 vs 21.2、`button` 24.69 vs 23.6、`textarea` 54.93 vs 53.8、`select` 差 0.6w/0.4h；`fieldset` 宽由 466.57 修正为 1236（与基准一致），高 95.47 vs 91.05。 |
| P0-3 边框 dashed/dotted/double | **已修复** | 计算样式值已正确；`b-solid` 的 `3px vs 2.4px` 与 `outline` 的 `3px vs 2.4px` 属 DPR 1.25 吸附，不是引擎差异。 |
| P0-4 `radial-gradient` 的 `at` | **已修复** | `background-image` 计算值为 `radial-gradient(circle, rgb(255,255,255), rgb(138,138,138))`，`c-css-background` 0.1094→0.1040。 |
| P1-5 `word-break` / `overflow-wrap` | **已修复** | `wrap-break-all` 高 63→42（基准 42）、`wrap-anywhere` 21→42（基准 42），探针计算值正确。 |
| P1-6 `vertical-align` | **已修复** | `inline-sub` 高 21→26.97（基准 26.55），`vertical-align` 已可取值。 |
| P1-7 嵌套列表外边距 | **已修复** | `c-html-lists` 0.0469→0.0298，`ul` 高 84 与基准一致。 |
| P1-8 破损图片 alt 文本 | **已修复（尺寸仍偏大）** | `img-broken` 由 160×56 改为 alt 行盒 140.96×23（基准 139×21）；`img-broken-nosize` 93×21 一致。 |
| P1-9 SVG 图片固有尺寸 | **已修复** | `img-svg` 报告 `naturalWidth/Height=300×150`、渲染 120×60 与基准一致；`fit-*` 元素尺寸仍 96×64 vs 94×62（见 3.3）。 |
| P2-10 计算样式暴露缺口 | **已修复** | 探针 `missing` 由 4 条降为 0 条。 |
| P2-11 `pre/code` 等宽族计算值 | **已修复（高度另计）** | `pre` 的 `font-family` 计算值已是 `monospace`；`font-mono` 亦为 `monospace`。 |
| P2-12 WebView2 DPR 1.25 假差异 | 仍存在（口径问题） | `hr` 0.8/1.6px、`b-solid`/`outline` 2.4px、canvas 元素 321.6×81.6、`canvas-*` 探针 dw/dh −1.6 均由 DPR 吸附造成，未改引擎。 |

### 3.3 残留差异

#### 样式值不一致探针（9 条，均为可定位项或 DPR 噪声）

| 探针（用例） | 属性 | ShoneHtm | WebView2 | 判定 |
| --- | --- | --- | --- | --- |
| `hr`（c-html-block） | `height` / `border-top-width` | `0px` / `0px` | `1.6px` / `0.8px` | **真实缺口**：UA 默认 `hr{border:1px inset; margin:.5em auto}` 的边框未实现（宽度/水平居中外边距已生效：x=20、w=1240）。 |
| `in-text`（c-form-text） | `height` | 22px | 21.2px | 控件高度 +0.8px |
| `textarea`（c-form-textarea） | `height` | 54.93px | 53.8px | +1.13px |
| `button`（c-form-button） | `height` | 24.69px | 23.6px | +1.09px |
| `b-solid`（c-css-border） | `border-top-width` | 3px | 2.4px | DPR 吸附 |
| `outline`（c-css-shadow） | `outline-width` | 3px | 2.4px | DPR 吸附 |
| `float-wrap`（c-css-float） | `height` | 99px | 91px | +8px，行盒/清除浮动高度 |
| `flex-column`（c-css-flex） | `align-items` | `flex-start` | `flow-start` | 计算值序列化口径需核对规范/Chromium；视觉无差异 |
| `canvas-shapes`（c-canvas-shapes） | `width` / `height` | 320px / 80px | 321.6px / 81.6px | DPR 吸附 |

#### 几何高度偏差（探针级，|dh| > 1.2px）

| 探针 | 用例 | ShoneHtm 高 | WebView2 高 | 差值 |
| --- | --- | --- | --- | --- |
| `float-wrap` | c-css-float | 99 | 91 | +8 |
| `pre` | c-html-block | 69.53 | 63 | +6.53 |
| `fieldset` | c-form-fieldset | 95.47 | 91.05 | +4.42 |
| `details-open` | c-html-details | — | — | +4 |
| `font-mono` | c-type-font | 23.18 | 21 | +2.18 |
| `d-inline` | c-css-display | 21 | 19.2 | +1.8 |
| `hr` | c-html-block | 0 | 1.6 | −1.6（缺 UA 边框） |
| `canvas-*` ×5 | Canvas 用例 | 80 | 81.6 | −1.6（DPR） |

用例级高度差多数是上述小偏差在不同用例内的累积：`c-form-text` 336.5 vs 314.76（dh 21.74，9 个输入行每行控件高差 0.8px 并叠加行盒差，探针只覆盖 `in-text`）、`c-form-select` 196.95 vs 190.5、`c-css-float` 174.5 vs 170.3、`c-html-block` 205.03 vs 209.9（`pre` 引起）、`c-html-details` 148.5 vs 148.3（但 `details-open` 内部 +4）。剩余 68 个用例的 `dy` 在 ±1~59px 之间，主要由 `c-form-*` 的表单行累计引起后续区块整体下移；按各自用例顶边裁剪后的像素指标已消除这部分累计漂移。

#### 图片尺寸

| 探针 | ShoneHtm | WebView2 | 备注 |
| --- | --- | --- | --- |
| `img-broken` | 140.96×23 | 139×21 | alt 行盒已渲染，宽 +1.96、高 +2 |
| `fit-fill` / `fit-contain` / `fit-cover` | 96×64 | 94×62 | 三者同尺寸偏差，疑似 `object-fit` 基准框/像素吸附口径需核对（WebView2 侧 DPR 1.25 下 94×62 → 117.5×77.5 设备像素） |
| 其余 6 张图（`img-svg`、PNG/JPEG 等） | 与基线一致 | — | — |

#### 其他

- `c-html-anchor` 像素差 0.0466→0.0654、`meanChannelError 4.65→5.78`，成为文档类最差用例；该用例 rect 只差 dy 1.67 / dh 0.2，说明差异在文字/链接渲染细节，尚未拆分。
- Canvas 仍只有 `canvas-text` 的 lit 1574 vs 2031 偏差（文字栅格），其余 4 个 canvas 的 lit 与基准一致。
- `c-js-classlist`/`c-js-dom` 继续居最差前列（0.1168 / 0.1119），与上轮完全相同（0.1168 / 0.1116），像素差主要来自动态改动后的文字重排与渲染噪声，未见回归。

## 4. 下一批修复优先级建议

| 优先级 | 问题 | 影响面 | 建议入口/验收 |
| --- | --- | --- | --- |
| P0 | `juejin` 同址导航循环导致整站失败 | 真实站点可用性；单站 27.6s 后失败 | 先抓取触发源（`live38-r3/juejin.html`、导航地址链），在引擎/宿主侧对同址重复导航做幂等或限频；验收：`juejin` 单次加载内完成，不再出现同址链。 |
| P0 | `TextDecoder` 仅支持 UTF-8 标签 | `iqiyi` 等非 UTF-8 站点首屏脚本中断 | `src/Shone.Html5.Core/PageScript.Data.cs:151-154` 扩展 gbk/gb18030/utf-16/big5 等常见标签，或至少不抛错按 UTF-8 降级；验收：`iqiyi` 无 `Unsupported encoding` 且 h > 0。 |
| P0 | `TypeError: object is not a constructor` | `arc`、`amap`、`hainan-tax`、`zhihu` 首屏挂载失败 | 用 `--dump-html` + 最小页复现，逐个确认被 `new` 的全局对象；验收：上述站不再出现该错误，body 不再仅 SCRIPT 且高度 > 0。 |
| P1 | `charAt` 未定义（13 次，跨 10 站） | jd/qq/sohu/netease/youku/csdn/xiaohongshu/kuaishou/toutiao 等 | 抓取首次抛错调用栈，核对是哪类 DOM 查询/属性返回 `undefined` 而非空对象/空串。 |
| P1 | `$ is not defined`（7 次）与 `innerHTML` undefined（3 次） | cnblogs、fishbowl、hainan-tax、netease 等 | 核对 `defer`/外链脚本执行顺序与 `load` 完成判定；验收：jQuery 站点首屏不再首行报错。 |
| P1 | `xiaohongshu` 高度发散 2,570,594px | 单站内存/布局时间，8.7s | 定位被撑开的节点并加高度收敛/上限；验收：页面高回到合理量级（与 WebView2 同量级）。 |
| P1 | `bilibili` 仍超 768MiB 跟踪分配预算 | 首屏脚本截断 | 定位分配热点，评估预算与释放；验收：无 `Tracked allocation budget` 且后续脚本执行完成。 |
| P1 | `hr` 缺 UA 默认样式 | `c-html-block` 及真实站点分割线 | `CssComputed`/`CssBox` 补齐 `hr` 的 `border:1px inset` 与 `margin:0.5em auto`；验收：`border-top-width` 非 0、高度 ≈1.6px。 |
| P1 | 行盒/控件高度系统性偏大（`float-wrap +8`、`pre +6.53`、`fieldset +4.42`、`details-open +4`、`font-mono +2.18`、`d-inline +1.8`、表单控件 +0.8~1.1） | 文档/表单/排版/整页高度差 68px | 分别定位 `LayoutTree` 中 `line-height: normal` 与表单/`pre`/`details` 的 UA 行高、padding、边框占位；验收：上述 |dh| ≤ 1px，整页高差收窄至 <20px。 |
| P2 | `img-broken` 尺寸 +2px、`fit-*` 96×64 vs 94×62 | 图片用例 | 核对 alt 行盒宽度/高度计算与 `object-fit` 布局框；验收：尺寸差 ≤1px 或明确归因为 DPR 吸附。 |
| P2 | `flex-column` 的 `align-items` 序列化、`c-html-anchor` 像素差、`canvas-text` lit 1574 vs 2031 | 计算样式/文字栅格 | 分别与规范/Chromium 计算值比对，或归入文字抗锯齿基线差异。 |
| P2 | `File` 未定义、`getAttribute` 非函数等 API 细节 | weibo、baidu、sogou | 补齐 Web API 与 DOM 方法健壮性。 |

## 5. 复现命令与证据路径

```sh
# 编译（快照 652a4f1 + 工作区改动）
dotnet build Html5View.slnx -c Release --no-restore

# SiteCompare 第三轮（38 站，真实字体，导出 HTML）
dotnet run -c Release --no-build --project tools/Shone.Html5View.SiteCompare -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/live38-r3 --live --real-fonts --dump-html

# 并排截图与像素指标
node artifacts/sitecompare/compare-shots.mjs \
  artifacts/sitecompare/live38-r3 artifacts/sitecompare/pairs-r3 \
  artifacts/sitecompare/pixel-metrics-r3.json

# HtmlDiff 第三轮
dotnet run -c Release --no-build --project tools/Shone.Html5View.HtmlDiff -- \
  --real-fonts --full-page --settle-ms 1500 --report-id report \
  --output artifacts/htmldiff/conformance-r3/html5view.ppm

node artifacts/htmldiff/compare-reports.mjs \
  artifacts/htmldiff/conformance-r3 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/conformance-r3/report-diff.json

node artifacts/htmldiff/compare-cases.mjs \
  artifacts/htmldiff/conformance-r3 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/cases-r3 artifacts/htmldiff/case-metrics-r3.json
```

证据路径：

- SiteCompare：`artifacts/sitecompare/live38-r3/report.json`、`live38-r3-run.log`、`live38-r3/*.ppm|*.html`、`pairs-r3/*.png` 与 `sheet-1..10.png`、`pixel-metrics-r3.json`
- 诊断：`artifacts/sitecompare/diag-juejin/report.json`、`diag-blank/`、`diag-arc/`
- HtmlDiff：`artifacts/htmldiff/conformance-r3/html5view.ppm`、`report.element.json`、`report.json`、`report-diff.json`、`cases-r3/*.png`、`case-metrics-r3.json`
- 历史基线：`artifacts/sitecompare/live38-fonts/`、`pixel-metrics-fonts.json`、`artifacts/htmldiff/conformance/`、`case-metrics.json`、`artifacts/htmldiff/conformance-webview/`

## 6. 未验证项与口径限制

- WebView2 基线（`webview38/` 与 `conformance-webview/`）本轮未重采；真实站点内容可能随时间/风控变化，SiteCompare 的 r2→r3 像素差同时包含引擎改动与线上内容变化，变化小于 0.01 的站点不宜直接归因。
- `arc`、`amap`、`hainan-tax`、`zhihu`、`bilibili` 等脚本驱动站点在两次运行之间节点数/高度存在波动（见 2.3），说明结果依赖外链脚本加载时序；本轮未固定资源加载完成条件，也未在离线快照上复测。
- `diag-blank`、`diag-arc` 为带 `--eval` 的即时诊断快照，与 `live38-r3` 数值不完全一致，仅用于取 `ScriptErrors` 线索。
- `c-html-anchor` 像素差、`img-broken`/`fit-*` 尺寸差、`flex-column` 的 `align-items` 序列化尚未逐项拆分根因；`c-form-text` 用例级 21.74px 高差未拆分到逐行行盒。
- 交互态（focus/selection/disabled/placeholder）、动画、滚动与真实站点动态交互仍未覆盖。

## 7. 报告后实现记录

以下记录只描述源码变更。第三轮站点和 conformance 页面均未重跑，原报告中的像素值和脚本错误数量保持为历史快照。

- `juejin` 的同址导航允许一次同 URL 文档替换，再对重复循环停止继续替换，保留最近一次完成的页面，避免整站因导航次数达到上限而失败。
- SiteCompare 错误记录现在保留脚本来源和有界异常详情。旧快照没有调用栈，因此 `arc`、`amap`、`hainan-tax`、`zhihu` 的构造器错误与跨站 `charAt` 错误尚无法在不猜测的情况下定位。
- `TextDecoder` 增加常见 UTF-16、GBK / GB18030、Big5、Shift_JIS、EUC-JP / KR、Windows 单字节及部分 ISO-8859 / KOI8 / Macintosh 编码，支持 BOM、fatal 与有界流式解码。流式边界现在按多字节序列结构识别，并保留 UTF-16 尾随高代理项。
- `hr` 增加默认 inset 边框和半行高上下外边距。浮动清除时不再重复计入被 clearance 消耗的上外边距，普通块容器末尾子块的下外边距也按折叠规则从内容高度中扣除。
- CSS 长度计算现在支持常见百分比 `min()` / `max()` / `clamp()` 形式，并对无法表示的混合斜率组合拒绝错误换算；下限高于上限时按下限收敛。
- CSS 渐变补上多图层背景绘制，并扩展线性像素长度及 radial circle / ellipse 尺寸解析，覆盖常见渐变声明的实际绘制路径。
- Jaunt 全局对象属性变更会递增全局缓存版本，防止新增或删除全局属性后仍按旧槽位读取。该修复覆盖可能导致构造器或全局变量读取异常的缓存路径，具体站点效果仍待后续回归确认。
- 页面脚本现有 `Blob` / `File` 可供有界 `FileReader` 读取，支持 ArrayBuffer、文本、Data URL、二进制字符串与关键读取事件。文件选择器和 `FileList` 未实现。
- 内联 module 已加入解析后 defer 队列，等文档解析完成后与外链 defer/module 按文档顺序执行。
- `SiteCompare` 和 Demo 宿主现在可以承接可信 iframe 的文档与子资源请求。低位深灰度 / 索引 PNG 增加了有界解码路径。
- DOM 增加 `Node.compareDocumentPosition()` 和位置常量；inline event handler 与常见 `alert` / `confirm` / `prompt` 全局入口已经接入页面脚本层。

全解决方案 Release 编译通过，0 警告、0 错误。按任务要求没有新增单元测试，也没有运行集成、回归或线上站点复测。

仍缺少可安全调整的证据项包括 bilibili 的分配热点、小红书撑高到 257 万像素的具体节点，以及 form / pre / details / object-fit / Canvas 文本等像素差异根因。当前没有据此放宽 768 MiB 脚本预算或增加全页高度上限，避免用更大的资源界限掩盖根因。
