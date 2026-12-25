# ebtool HTML5 兼容性测试双引擎评分对比分析（Html5View vs ShoneHtml Jaunt）

**日期**：2026-12-25 · **测试页**：`https://ebtool.com/zh-CN/html5-test/` · **视口**：1280×900
**对照**：本仓库 Shone.Html5View（Release，当前工作树，`external/Jaunt.X` 5c2cdcb） vs ShoneScript 的 ShoneHtml Jaunt（HtmlBrowser + HtmlBrowserView / AwAUI CSS 桥，ShoneScript `Jaunt.X` 8487f9c）。

## 0. 方法与数据来源

- **Html5View**：`Shone.Html5View.SiteCompare --sites artifacts/html5test/sites.json --live --eval ... --dump-html`。由 LiveHost 加载线上页面、执行内联与外链资源并等待帧/网络稳定，再通过 `--eval` 读取 `#h5-score`、`#h5-max`、`#h5-count` 与 `#h5-results .h5-row`（`data-r` 为 `y/p/n`）。
- **ShoneHtml Jaunt**：`ShoneScript/tools/ShoneHtml.SiteCompare --site ebtool --engine jaunt --settle-ms 4000`，通过其 `SC_DIAG_JS` 在同一组 DOM 上读取相同字段。
- 页面自带的检测脚本为**内联脚本**（约 700 项、693 项实际执行），含同步检测与 22 项异步深度检测；分数按页面自身权重计算（支持=权重，部分支持=半权重），非官方标准。
- 运行环境：两者均从线上加载同一页面；`cdn.jsdelivr.net` 的资源（qrcode、jquery、bootstrap、prism 等）在两次运行中都因 SSL/连接被重置而加载失败，两边都出现 `QRCode is not defined`，不影响内联测试脚本与评分项。页面显示的 UA 分别为 Chrome 131（Html5View 默认 UA）与 Chrome 159（ShoneHtml 默认 UA），检测项本身不依赖 UA。
- 原始数据（`artifacts/html5test/`，已被 `.gitignore` 忽略）：`html5view-eval.json`、`shonehtml-jaunt.json`、`test-meta.json`（693 项的分组/类型/权重）、`analysis.txt`（分组与归因明细）、`diff.txt`（246 项逐项差异）。

## 1. 总览

| 指标 | ShoneHtml Jaunt | Html5View |
|---|---|---|
| 页面显示总分 | **582 / 754** | **321 / 746**（满权重 754，6 项异步未结算故少计 8 权重） |
| 支持 / 部分 / 不支持 | 531 / 1 / 161 | 287 / 1 / 399（另有 6 项仍为“…”未结算） |
| 已结算测试项 | 693 / 693 | 687 / 693 |
| 页面识别浏览器 | Chrome 159.0.0.0 · Windows X64 | Chrome 131.0.6778.86 · Win32 |

分差 **261 分** = ShoneHtml 支持而 Html5View 不支持/未结算的 **246 项（权重 263）** − Html5View 反向领先的 2 项（权重 2）。

分组得分（括号内为“不支持/未结算”的条目数，权重按页面定义）：

| 分组 | 权重 | ShoneHtml | Html5View | 分差 | 回归条目(权重) |
|---|---:|---:|---:|---:|---:|
| 语义与表单 | 78 | 77 | 56 | 21 | 20 (21) |
| DOM 与 BOM | 74 | 72 | 42 | 30 | 30 (30) |
| CSS 选择器 | 58 | 58 | 19 | 39 | 37 (39) |
| CSS 布局与盒模型 | 70 | 70 | 21 | 49 | 46 (49) |
| CSS 颜色、文字与视觉效果 | 69 | 68.5 | 18.5 | 50 | 45 (50) |
| JavaScript 语法 | 46 | 46 | 46 | 0 | 0 |
| JavaScript 内置对象 | 62 | 61 | 60 | 1 | 1 (1) |
| 存储与离线 | 27 | 11 | 6 | 5 | 3 (5) |
| 图形与动画 | 43 | 27 | 12 | 15 | 15 (15) |
| 通信与网络 | 40 | 24 | 19 | 5 | 5 (6) |
| 设备与传感器 | 70 | 13 | 4 | 9 | 9 (9) |
| 多媒体与编解码 | 54 | 14 | 7 | 7 | 7 (8) |
| 安全与性能 | 38 | 34 | 9 | 25 | 24 (25) |
| 深度检测（异步，真实调用） | 25 | 6 | 1 | 5 | 4 (5) |
| **合计** | **754** | **581.5→582** | **320.5→321** | **261** | **246 (263)** |

## 2. 差距构成（按根因）

| 归因 | 条目 | 权重 | 占回归权重 | 测试类型 |
|---|---:|---:|---:|---|
| A. `CSS.supports` 判定口径差异 | 122 | 130 | 49.4% | CP 91 + CS 31 |
| B. Web API / DOM 接口面缺失 | 119 | 127 | 48.3% | A 86 + PR 14 + INLINE 19 |
| C. 分离 `<img>` 事件未派发导致异步图片未结算 | 4 | 5 | 1.9% | 异步 IMG（WebP ×4） |
| D. WebAssembly 后端差异（SIMD 校验） | 1 | 1 | 0.4% | EV 1 |
| **合计** | **246** | **263** | **100%** | |

> 结论先行：分差几乎全部来自“特性检测口径/暴露面”（A+B 共 253 权重，占 96%），而不是布局、JS 语法或排版能力本身——JavaScript 语法组两家 46/46 完全一致。

### 2.1 A. `CSS.supports` 判定口径差异（122 项，权重 130）

**现象**：页面用 `CSS.supports(prop, val)` 测了 122 个样式声明（权重 138），用 `CSS.supports('selector(...)')` 测了 39 个选择器（权重 42）。Html5View 分别只得 39/138（31 项）与 11/42（8 项）；ShoneHtml 得 138/138 与 42/42，全部通过。

**Html5View 根源**：`CSS.supports` 直接绑定到布局引擎自己的解析器：
- `src/Shone.Html5.Core/PageScript.Styles.cs:198-203`：`globalThis.CSS` 只暴露 `supports/escape`，`supports` 调用 `host.cssSupports` → `CssCascade.SupportedCondition`。
- `src/Shone.Html5.Core/CssCascade.Responsive.cs:106-192`：`SupportedCondition → SupportsDeclaration → ParseDeclaration`，将声明写入固定大小的 `Declaration[(int)Property.Count]`，任意一项 `Rank != 0` 才算 true。`Property` 枚举（`src/Shone.Html5.Core/CssValues.cs:18-34`）只包含布局/绘制实际消费的属性（约 100 个）。
- `src/Shone.Html5.Core/CssCascade.Responsive.cs:138-145,214-232`：`selector(...)` 用 `new Selector(test)` 验证，伪类走固定白名单（`ReadPseudo` 只认 `root/first-child/last-child/only-child/empty/hover/active/focus/focus-within/enabled/disabled/checked/required/optional/placeholder-shown/link/any-link` 等少数项），伪元素与 `:focus-visible`、`:lang()`、`:not(a,b)` 之外的新选择器均被拒。

因此 Html5View 的 `CSS.supports` 回答的是“**本引擎是否真正实现了并会应用该属性/值/选择器**”：
- 它通过的项目（31 项 CP）都是已实现的布局/视觉特性：Grid、Flexbox、gap、`aspect-ratio`、`backdrop-filter`、`mask-image`、`clip-path`、`oklch()/color-mix()`、`conic-gradient`、`dvh/svh/lvh`、容器查询 `container-type` 等；
- 未实现或未建模的特性全部返回 false，包括 `writing-mode`、`perspective/preserve-3d`、`scroll-*`、`content-visibility`、`contain`、`min()/max()/clamp()`、`calc()` 数学函数、`hwb()/lab()/lch()/color()`、混合模式、`text-wrap`、字体变体，以及 17 个伪类、13 个伪元素、`&` 嵌套等——这些确实不在 Html5View 现有布局/样式模型内。

**ShoneHtml 根源**：其 `CSS.supports` 并不以 ShoneHtml 自身的布局能力为准，而是委托给 AwAUI.Css 的 `@supports` 求值器（`src/ShoneHtml/HtmlWebApis.cs:163-171` → `HtmlCssSupport` → `src/ShoneHtml.AwAUI/HtmlCssBridge.cs:253-268`），内部依次：
1. 用 `AwAUI.Css` 解析 `@supports (<prop>:<value>) {}` / `selector(...)`（AwAUI 的 `SupportsCondition` 基于其完整 CSS 属性注册表 `CssProperties.TryGet` 与值解析器 `PropertyParsers`，选择器用 `SelectorParser`）；
2. 对声明再套一层“前向兼容属性名白名单”兜底（`SupportsForwardCompatibleDeclaration`，只要属性名在列表内直接返回 true，不再校验值）；
3. 对 `selector(...)` 再套一层纯语法兜底 `SupportsSelectorSyntax`：只检查以 `selector(` 开头、`)` 结尾且非空、无换行。

实测探针（ShoneHtml Jaunt，同一页面执行 `SC_DIAG_JS`）：
- `CSS.supports('selector(%%)')` → **true**（非法选择器也通过，说明兜底只做语法外观检查）；
- `CSS.supports('selector(:focus-visible)')` → true；
- `CSS.supports('scrollbar-width','thin')` → true，而 `CSS.supports('scrollbar-width','not-a-real-value-xyz')` → false（属性值由 AwAUI 解析）；
- `CSS.supports('display','masonry')` → false。

即 ShoneHtml 的 122 项全过，来源于 **AwAUI.Css 具备更完整的 CSS 语法/属性注册表 + 宽松兜底**，与 ShoneHtml 自身是否渲染 `writing-mode`/`perspective`/`hwb()` 无关。它让“特性检测页”看到浏览器式的语法识别结果，但不是渲染能力的证明。

**影响与取舍**：站点常用 `CSS.supports`/`@supports` 做渐进增强分支（例如检测 `oklch()`、`text-wrap: balance`、容器查询）。Html5View 返回 false 在语义上偏“保守且诚实”（不会进入自己渲染不了的样式分支），但会与真实浏览器结果不一致，导致兼容性评分与前卫样式分支缺失。若要把该项对齐浏览器语义，需把 `CSS.supports` 的“语法/属性识别”和“实际渲染支持”解耦（属性/值语法校验器 + 选择器语法校验器），但这会带来“声明支持却忽略渲染”的视觉风险，建议作为明确的产品策略单独评审，而不是直接把未实现特性全部返回 true。

### 2.2 B. Web API / DOM 接口面缺失（119 项，权重 127）

这一块由页面的 `A(name, path)`（沿 `window` 路径检查存在）、`PR(name, tag, prop)`（`prop in document.createElement(tag)`）和 19 个内联 `typeof/hasOwnProperty/in` 检查构成。**其中 119 项在 Html5View 源码中均未绑定为页面可访问的 JS 接口**（逐项 grep 全部源码为零命中；个别命中的 `inert`/`FontFace`/`ImageDecoder` 只是 C# 宿主或 CSS 解析代码中的同名词，并非 JS 全局/原型成员）。

**Html5View 根源（只暴露已实现能力，无通用探测存根）**：
- **navigator 是固定字面量对象**（`src/Shone.Html5.Core/PageScript.Language.cs:93-97`），只有 `userAgent/userAgentData/platform/appVersion/appCodeName/appName/product/productSub/vendor/vendorSub/plugins/mimeTypes/javaEnabled/language/languages/cookieEnabled/maxTouchPoints`；缺少 `storage`（`StorageManager.estimate/persist`）、`serviceWorker`、`permissions`、`hardwareConcurrency`、`deviceMemory`、`mediaCapabilities`、`scheduling`、`onLine`。
- **CSSOM 接口很少**：`globalThis.CSS` 仅 `supports/escape`（`PageScript.Styles.cs:198-217`），缺 `registerProperty/paintWorklet/highlights`、`CSSUnitValue`；`PageScript.Sheets.cs:120-145,251` 只定义了 `CSSRule/CSSStyleRule/CSSStyleSheet/CSSRuleList/StyleSheetList`，缺 `CSSLayerBlockRule/CSSContainerRule/CSSScopeRule/CSSPropertyRule/CSSStartingStyleRule`；没有 `FontFace` 全局与 `document.fonts`（`CssFonts.cs` 只解析 `@font-face`）。
- **元素 IDL 反射是显式子集**：`PageScript.Semantics.cs:202-299` + `PageScript.Forms.cs:110-180` 只反射了 `title/lang/accessKey/dir/contentEditable/draggable/spellcheck/tabIndex/hidden/translate`、图片 `src/srcset/decoding/loading/fetchPriority/crossOrigin`、脚本 `async/defer/noModule/type/integrity/referrerPolicy`、链接 `rel/href/referrerPolicy`、表单 `value/checked/type/formAction/min/max/step/pattern/accept/multiple` 等。缺失的正是本次 14 个 PR + 6 个内联项：`popover`、`inert`、`inputMode/enterKeyHint/autocomplete/dirName/capture/webkitdirectory/autofocus`、`iframe loading/sandbox/allow`、`<a ping>`、`div.onbeforematch`、`contentEditable='plaintext-only'`（当前 getter 把 `plaintext-only` 归一成 `inherit`，`PageScript.Semantics.cs:206-210`）、`relList.supports()`（`PageScript.Tree.cs:271-274` 的 DOMTokenList 代理未实现 `supports()`）、`HTMLScriptElement.supports`。
- **其余构造器/成员整体缺失**：`crypto` 只有 `subtle.digest(SHA-256)` 与 `getRandomValues`（`PageScript.Environment.cs:6-18`），无 `randomUUID`；无 `isSecureContext/crossOriginIsolated/originAgentCluster`；无 `XMLSerializer/TreeWalker/NodeIterator/createTreeWalker/createNodeIterator/URLPattern/File/FileReader/FileList/OffscreenCanvas/createImageBitmap/ImageDecoder/Worker/EventSource/MediaRecorder/AudioContext/OfflineAudioContext/TextTrack/DragEvent/Sanitizer/ReportingObserver` 等；无 `Element.checkVisibility/setHTML/getHTML/requestPointerLock/setPointerCapture`、`Selection.getComposedRanges`、`Animation.commitStyles`、`DocumentTimeline`、`document.evaluate`、`document.documentElement.requestFullscreen`、`document.pictureInPictureEnabled`、`screen.orientation`、`document.permissionsPolicy/featurePolicy/onfreeze/prerendering/onpageshow`、`performance.memory/measureUserAgentSpecificMemory`、`Performance*` 条目构造器、`IntersectionObserverEntry.isVisible`、`CanvasRenderingContext2D.letterSpacing`、`HTMLImageElement.decode`、`HTMLMediaElement/HTMLCanvasElement.captureStream`、`HTMLVideoElement.requestPictureInPicture`、`getScreenDetails/documentPictureInPicture/EyeDropper/ScrollTimeline/ViewTimeline/CloseWatcher/EditContext/ToggleEvent` 等。
- 需要区分“真的不支持实现”与“实现被误判”：例如 **SVG** 项检查的是 `createElementNS(...,'svg').createSVGRect`；Html5View 实际上已有 SVG 解析/绘制（`SvgImage`、`DomTree.IsSvg`），只是 `SVGSVGElement` 没有暴露 `createSVGRect` 方法，属于 DOM 接口缺口而非渲染缺失；`hidden="until-found"` 的 `hidden` 属性值 Html5View 已支持，失败点是缺少 `onbeforematch` 属性。
- 这套“只绑定可用能力”的做法本身符合本仓库的工程原则（避免虚假能力），但特性检测页的 `A/PR/INLINE` 只检查存在性，于是这些全被判为“不支持”。

**ShoneHtml 侧对照**：它专门实现了一层面向特性检测的兼容面（`HtmlCompatibilityApis.cs`，注释即“Low-risk browser capability surface used by feature detection pages”），并补充了元素语义/属性反射（`HtmlElementSemantics.cs` 含 `popover`、`inert`、各类 input IDL 属性）。其中：
- 部分是真实现或较完整实现：`TreeWalker/NodeIterator`、`OffscreenCanvas`（含 2D）、`FontFaceSet/document.fonts`、`Performance` 用户计时、`requestIdleCallback/scheduler`、`createImageBitmap`、`BlobWorker`、`crypto.randomUUID`、`isSecureContext` 等；
- 部分只是**存在性存根**：`document.evaluate` 调用会抛 `NotSupportedError`；“Fullscreen API”只暴露 `requestFullscreen`，调用抛 `NotAllowedError`；`Element.setHTML` 抛 `NotSupportedError`；`getScreenDetails` 抛 `NotAllowedError`；`serviceWorker.register` 返回拒绝的 Promise；`navigator.storage.estimate/persist` 只返回固定值（0/5 MiB 与 false）的 Promise；`requestPointerLock/setPointerCapture` 为空操作；`File/FileReader/FileList/XMLSerializer/ReportingObserver/URLPattern/Sanitizer/ScrollTimeline/...` 是空原型构造器；`SVG` 通过给 `Element.prototype` 挂 `createSVGRect` 存根通过；`CSSLayerBlockRule` 等 5 个接口是空构造器。由于测试只做存在性判断，这些全部计分。

这说明 B 类差距（127 权重）大部分是**“是否提供探测面”而非“是否真的可用”**。用抛错的存根提升检测分有现实风险：页面一旦在检测通过后真正调用（如调用 `document.evaluate` 或 `requestFullscreen`），会从“优雅降级”变成运行时异常。

### 2.3 C. 分离 `<img>` 事件未派发导致异步图片未结算（4 项，权重 5；Html5View 共 6 项 pending）

**现象**：页面异步检测用 `new Image()` 设置 `data:image/webp|avif|jxl` 的 `src`，在 `onload/onerror` 中 resolve Promise。Html5View 的 WebP 图片、WebP 无损、WebP 透明通道、WebP 动画、AVIF、JPEG XL **6 行一直停留在“…”**，导致 `max` 从 754 降为 746；ShoneHtml 则正常结算，其中 4 项 WebP 为 y，AVIF/JXL 为 n。

**Html5View 根源**：问题不在 WebP 解码能力，而在**事件派发条件**：
- `Image()` 通过 `document.createElement('img')` 创建**未插入文档**的 `<img>`（`src/Shone.Html5.Core/PageScript.Semantics.cs:94-100`）。
- `FinishImage` 在加载/失败完成后写入 `_dom.ImageEvents[id]`（`src/Shone.Html5View/HtmlDocument.Images.cs:369-399`），Html5View 本身支持 WebP 解码（`HtmlDocument.Raster.cs:30-57`，使用 `ImageDecoder`/`WebPCodec`），所以 WebP data URL 本应成功。
- 但 `PageScript.Images.cs:47-61` 的 `DeliverImages` 在派发 `load/error` 前要求 `_imageDom.ComposedConnected(id)`：`if(events.Remove(id,out bool loaded)&&_imageDom.ComposedConnected(id)) DispatchEvent(...)`。未连接的 `<img>` 永远不满足条件，`onload/onerror` 都不触发，Promise 永久 pending。
- 修复方向：图片事件的派发不应以“已连接文档”为前提（浏览器对 `new Image()` 也会派发 load/error），或至少在状态完成时对 detached 图片也派发；这同时是真实的业务兼容性 bug（大量站点用 `new Image()` 做预加载/格式探测/埋点）。
- AVIF/JXL 即便派发事件也会失败：`HtmlDocument.Images.cs:188-210` 的 data URL 白名单与 `HtmlDocument.Raster.cs:30-37` 的格式识别只覆盖 PNG/JPEG/GIF/WebP/SVG（ShoneHtml 同样不支持 AVIF/JXL，故这两项打平）。

### 2.4 D. WebAssembly SIMD（1 项，权重 1）

页面 `EV` 用 `WebAssembly.validate(...)` 校验一个含 SIMD 指令（`0xFD` 前缀）的模块。Html5View 的 `external/Jaunt.X` 内建 `WebAssembly` 是文档化的 **MVP 子集**解码器/解释器，`WasmModuleData.ValidateCode` 只接受 `0x45..0x8a` 等 MVP 操作码，遇到 `0xFD` 抛 `FormatException` → `validate` 返回 false。ShoneHtml 在宿主层把 `WebAssembly` 全局替换成完整的 .NET WebAssembly 运行时（`HtmlJauntWebAssembly.cs`，`ReadFromBinary` 校验），所以 SIMD 模块校验为 true。属于 JS 引擎/宿主 WASM 后端差异，与 DOM/CSS 无关。

### 2.5 非差距项与反向优势

- **JavaScript 语法**：38/38 项、46/46 权重，两家完全一致；**JavaScript 内置对象** 60 vs 61（仅差 WebAssembly SIMD）。现代 TS/JS 语法、标准内置对象（Promise、Temporal、Intl、Set 新方法、Iterator helpers、Float16Array 等）两家 Jaunt 都通过。
- **Html5View 反向领先 2 项**：`ReadableStream 异步迭代`、`<picture> / srcset`（ShoneHtml 为 n）。
- **共同不支持 157 项**：WebGL/WebGPU、WebXR、音视频编解码/录制、WebRTC、设备传感器、支付/钱包/推送、后台同步、OPFS/File System Access 等重型或系统能力。ShoneHtml 自身也失败 161 项，说明其高分主要靠检测面而非完整浏览器能力。

## 3. 结论与建议

1. **先修真实 bug（C 类）**：让 detached `<img>` 在完成/失败时也派发 `load/error`。改动小，直接命中真实兼容性问题（`new Image()` 预加载/格式探测是常见模式），并让本页 6 项异步检测不再悬挂、`max` 恢复 754；其中 4 项 WebP 会自动转为支持（+5 权重）。
2. **CSS.supports 策略需要单独拍板（A 类，130 权重 / 49%）**：目前 Html5View 语义是“已实现才为 true”，ShoneHtml 语义是“AwAUI CSS 语法/注册表识别（含宽松兜底）”。前者诚实、不会引导站点进入未实现的样式分支；后者更接近浏览器特性查询结果、更符合兼容性评分。若要对齐浏览器，建议实现一个与布局解耦的 CSS 特性查询表（属性/值语法校验 + 选择器语法校验），并按优先级补齐高价值特性（颜色函数/数学函数/`text-wrap`/`perspective` 等），而不是对所有未知声明返回 true。
3. **按真实需求补 API 实现，而不是加抛错存根（B 类，127 权重 / 48%）**：优先补成本低、站点真正依赖的能力，例如 `crypto.randomUUID`、`isSecureContext/crossOriginIsolated`（由地址与策略计算）、`navigator.onLine/hardwareConcurrency/deviceMemory`、`StorageManager.estimate/persist`、`document.fonts`/`FontFace`、`File/FileReader/FileList`、`XMLSerializer`、`TreeWalker/NodeIterator`、`requestIdleCallback/scheduler.postTask`/`scheduler.yield`、`CSS.registerProperty/CSSUnitValue`、`Element.getHTML`、`SVGSVGElement.createSVGRect`、`HTMLInputElement` 缺失的 IDL 属性反射等。对 `document.evaluate`、`requestFullscreen` 这类“检测到了就会真正调用”的接口，宁可不暴露也不要只放抛错存根；否则会把检测通过的页面引向运行时异常。
4. **低优先级**：WebAssembly SIMD（D 类 1 权重）需要宿主替换 WASM 后端，成本/收益比低；AVIF/JPEG XL 两家都不支持，可不做。
5. **验证口径**：本次仅为单次线上运行（2026-12-25），页面 693 项快照，未同时采集 WebView2 基线；CDN 脚本加载失败对双方同样发生且不参与评分项。后续回归建议固定保存两份 JSON（已在 `artifacts/html5test/`），并对修复 C 类后新增通过项做正反例断言（连接/分离、成功/失败、WebP/不支持格式）。

## 附录：246 项逐项差异（按根因与分组）

### CSS.supports（122 项，权重 130）

- **CSS 选择器（31）**：`:focus-visible`、`:nth-child(n of S)`、`:lang()`、`:dir()`、`:modal`、`:popover-open`、`:fullscreen`、`:picture-in-picture`、`:user-valid`、`:user-invalid`、`:autofill`、`:read-only`、`:default / :indeterminate`、`:in-range`、`:target-within`、`:defined`、`:host-context()`、嵌套选择器 `&`、`::part()`、`::slotted()`、`::marker`、`::selection`、`::backdrop`、`::placeholder`、`::file-selector-button`、`::first-letter`、`::highlight()`、`::view-transition`、`::target-text`、`::spelling-error`、`::details-content`
- **CSS 布局与盒模型（46）**：Grid subgrid、Grid masonry、`display: contents`、`display: ruby`、inset-inline / logical、`container-type: scroll-state`、`overflow: overlay`、scrollbar-gutter、scrollbar-width、scrollbar-color、scroll-snap-type、scroll-behavior、scroll-margin、scroll-padding、overscroll-behavior、content-visibility、contain、contain-intrinsic-size、`min() / max() / clamp()`、单位 lh / rlh、单位 cap、`calc()` 嵌套 / round()、三角函数 sin()、pow() / sqrt()、anchor-name、position-anchor、position-area、anchor()、field-sizing、interpolate-size、calc-size()、margin-trim、text-box-trim、zoom、writing-mode、text-orientation、appearance、accent-color、caret-color、color-scheme、forced-color-adjust、will-change、touch-action、user-select、view-transition-name、reading-flow
- **CSS 颜色、文字与视觉效果（45）**：hwb()、lab() / lch()、color()（display-p3）、相对颜色语法、light-dark()、渐变 repeating-*、渐变插值色彩空间、background-clip: text、background-blend-mode、mix-blend-mode、isolation、mask-composite、shape-outside、offset-path、3D 变换 perspective、transform-style: preserve-3d、backface-visibility、transition-behavior: allow-discrete、animation-timeline、animation-range、animation-composition、text-wrap: balance、text-wrap: pretty、line-clamp、-webkit-line-clamp、hyphens、word-break: auto-phrase、text-decoration-thickness、text-underline-offset、text-decoration-skip-ink、text-emphasis、text-indent: hanging、-webkit-text-stroke、font-variation-settings、font-optical-sizing、font-variant-numeric、font-feature-settings、font-synthesis、font-size-adjust、font-palette、initial-letter、tab-size、image-rendering: pixelated、paint-order、color-interpolation-filters

### Web API / DOM 接口面（119 项，权重 127）

- **语义与表单（20）**：popover 属性、popover=hint（提示型）、input.inputMode、input.enterKeyHint、input.autocomplete、input.dirName、input.capture、input.webkitdirectory（选目录）、`hidden="until-found"`、inert 属性、contenteditable=plaintext-only、enterkeyhint、autofocus、`<a ping>`、`<link rel=modulepreload>`、`<link rel=preload>`（relList）、`<script type=speculationrules>`、`<iframe loading=lazy>`、`<iframe sandbox>`、`<iframe allow>`
- **DOM 与 BOM（30）**：Element.checkVisibility、Element.setHTML（Sanitizer API）、Element.getHTML、Element.requestPointerLock、Element.setPointerCapture、XMLSerializer、XPath (document.evaluate)、Selection.getComposedRanges、TreeWalker、NodeIterator、ReportingObserver、URLPattern、File、FileReader、FileList、requestIdleCallback、scheduler.postTask、scheduler.yield、window.crossOriginIsolated、Highlight API (CSS.highlights)、CSS Typed OM、CSS.registerProperty (@property)、CSS Paint API (paintWorklet)、ScrollTimeline、ViewTimeline、CloseWatcher、EditContext、window.getScreenDetails、documentPictureInPicture、Popover toggle 事件
- **CSS 选择器（CSSOM 接口，6）**：@layer 层叠层、@container 容器查询、@scope、@property、@starting-style、@font-face 的 font-display
- **存储与离线（3）**：Service Worker、StorageManager.estimate、StorageManager.persist
- **图形与动画（15）**：ImageBitmap / createImageBitmap、ImageDecoder（WebCodecs）、Canvas letterSpacing / fontKerning、OffscreenCanvas、OffscreenCanvas 2D、SVG、SVG SMIL 动画、SVG foreignObject、Animation.commitStyles、DocumentTimeline、Paint Timing (FCP/LCP)、Screen Orientation、Fullscreen API、Picture-in-Picture、EyeDropper
- **通信与网络（5）**：Server-Sent Events、Web Workers、Service Worker 注册、navigator.onLine、Reporting API
- **设备与传感器（9）**：MediaRecorder、Permissions API、Device Memory、hardwareConcurrency、Media Capabilities、Pointer Lock、Drag & Drop API、FontFace 动态加载、document.fonts
- **多媒体与编解码（7）**：Web Audio API、OfflineAudioContext、HTMLMediaElement.captureStream、HTMLCanvasElement.captureStream、Picture-in-Picture (video)、Text Tracks / WebVTT、`<img>` 的 decode()
- **安全与性能（24）**：安全上下文 (HTTPS)、crypto.randomUUID、Permissions-Policy 查询、Feature Policy（旧）、跨源隔离 (COOP/COEP)、Origin-Agent-Cluster、Sanitizer API、Navigation Timing、Resource Timing、Long Tasks、Long Animation Frames、Event Timing (INP)、Layout Shift (CLS)、Largest Contentful Paint、Element Timing、User Timing L3、Server Timing、performance.memory、measureUserAgentSpecificMemory、Page Lifecycle（freeze/resume）、Prerender / Speculation、Back/Forward Cache 事件 (pageshow)、Navigator.scheduling.isInputPending、Intersection v2（trackVisibility）

### 异步图片（4 项，权重 5）

WebP 图片、WebP 无损、WebP 透明通道、WebP 动画（Html5View 另有 AVIF 图片、JPEG XL 图片 2 项同样未结算，ShoneHtml 这两项为不支持）。

### WebAssembly（1 项，权重 1）

WebAssembly SIMD。

### Html5View 反向领先（2 项，权重 2）

ReadableStream 异步迭代、`<picture> / srcset`。

## 4. 本轮实现进度

以下是代码变更记录，不代表评分页已重跑，文中的 321 / 746 仍是原始快照分数。

- 已修复分离 `new Image()` 的源加载启动与完成唤醒。图片仍分离时也能排队派发 `load` / `error`，避免异步探测 Promise 悬挂。
- CSS 颜色解析已增加 `hwb()`、`lab()` / `lch()`、`color(srgb)`、`color(srgb-linear)`、`color(display-p3)` 与透明度处理。渐变绘制已扩展多图层、线性像素长度和 radial shape / extent。选择器解析和匹配已增加 `:lang()`、`:dir(ltr|rtl)`、完整 `an+b` 与 `:nth-child(... of S)`。
- 百分比 `min()` / `max()` / `clamp()` 的常见可表示形式现保留比例与像素偏移；不同斜率且无法由当前布局尺寸模型表达的组合不会错误折算成像素边界。
- 已补充真实页面接口，包括 `crypto.randomUUID`、`isSecureContext`、`navigator.storage`、`hardwareConcurrency`、`requestIdleCallback`、`scheduler`、`TreeWalker`、`NodeIterator`、`XMLSerializer`、`Element.checkVisibility/getHTML`、图片 `decode()`、`File`、`FileReader`、popover 属性、部分表单及 iframe IDL 反射、`relList.supports()` 和 `HTMLScriptElement.supports()`。
- `Node.compareDocumentPosition()`、inline event handler 与 inline module 延后执行也已补齐；SiteCompare 记录脚本来源及有界异常详情。
- `TextDecoder` 已扩展到常见 UTF-16、GBK / GB18030、Big5、日文与韩文编码、Windows 单字节编码及部分 ISO-8859 / KOI8 / Macintosh 标签，保留有界输入、fatal 与流式尾部状态。
- Jaunt 全局对象的属性新增、定义与删除现在递增全局缓存版本，避免属性字典变化后读取陈旧槽位。
- 按既有要求，WebAssembly SIMD 不进入本轮实现队列。AVIF 和 JPEG XL 不在 ShoneHtml 的本次支持差异中。

全解决方案 Release 编译已通过，0 警告、0 错误。本轮没有新增测试，也没有运行集成、回归或评分测试。`FileList`、文件选择器、完整 `CSS.supports` 项目以及未实现的高阶 Web API 仍未覆盖。
