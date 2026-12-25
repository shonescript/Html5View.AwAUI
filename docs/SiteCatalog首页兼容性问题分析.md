# SiteCatalog 首页兼容性问题分析（Shone.Html5View vs WebView2）

**日期**：2026-12-25 · **视口**：1280×900 · **对照引擎**：WebView2 159.0.4402.78（Windows 11 x64）
**依据**：`samples/Shone.Html5View.Demo/SiteCatalog.cs` 全部 38 个网站；SiteCompare（`catalog2` 运行）与 WebViewProbe 站点基线；15 个本地最小复现用例对照。

## 1. 结论摘要

| 项目 | Shone.Htm 引擎（SiteCompare） | WebView2 引擎 |
|---|---|---|
| 成功打开首页 | 16 / 38（其中 7 个仅 5–49 节点、16–36px 近空白） | 38 / 38 |
| 直接失败 | 22 / 38（HTTP 403 4、拒绝重定向 6、JS 异常 12） | 0 |
| 具备实际页面内容 | 9 / 38 | 38 / 38 |

主要问题并非单一布局缺陷，而是 **外链脚本/样式/图片加载链路缺失** 与 **Document/DOM 绑定缺口** 叠加，导致脚本在解析阶段即抛错中止；核心 CSS 布局（Grid/Flex gap/媒体查询/变量/`:has`/`@supports`/`clamp`）在本地同输入对照中与 WebView2 一致。

## 2. 逐站结果矩阵

SiteCompare 节点/高度为引擎内建 DOM 数与内容高度；WebView2 为 `document.querySelectorAll('*').length`、`innerText` 长度与 `scrollHeight`。

| 站点 | SiteCompare 结果 | 节点 / 内容高度 | WebView2 元素 / 文本 / 高度 | 主要归类 |
|---|---|---|---|---|
| cnblogs | 渲染 | 2123 / 4470 | 1138 / 6289 / 3566 | C1/M1 共性 |
| awaui | 渲染 | 715 / 5537 | 520 / 1581 / 4860 | C1/M1 共性 |
| arc | 失败(200) | - / - | 1757 / 2462 / 6563 | J1 脚本超 128KiB |
| ebtool | 失败(200) | - / - | 3524 / 16710 / 24206 | J6 文档地址缺失 |
| h5test | 渲染 | 264 / 1531 | 107 / 1337 / 1642 | C1/M1 共性 |
| fishbowl | 失败(200) | - / - | 804 / 1920 / 2802 | J4 外链脚本缺失 |
| baidu | 渲染 | 179 / 900 | 494 / 389 / 900 | C1/M1 共性 |
| sogou | 失败(200) | - / - | 138 / 224 / 900 | D1 表单命名属性 |
| bing-cn | 失败(200) | - / - | 522 / 388 / 2871 | J4 外链脚本缺失 |
| qq | 渲染（近空白） | 5 / 36 | 2227 / 6755 / 8535 | J4/D3 动态 DOM |
| sina | 失败(200) | - / - | 3850 / 9613 / 6792 | J3 document.referrer |
| netease | 失败(403) | - / - | 2281 / 7683 / 8371 | N2 HTTP 403 |
| sohu | 失败(403) | - / - | 1489 / 5744 / 8706 | N2 HTTP 403 |
| ifeng | 失败(200) | - / - | 2323 / 11072 / 8299 | J1 脚本超 128KiB |
| gov | 失败(200) | - / - | 714 / 1289 / 2462 | J4 外链脚本缺失 |
| hainan-tax | 渲染（近空白） | 23 / 16 | 4564 / 616 / 900 | D3/J4 动态 DOM |
| taobao | 渲染 | 361 / 1981 | 4132 / 2214 / 2380 | C1/M1；骨架占位 |
| jd | 失败(200) | - / - | 3303 / 6091 / 5129 | J2 document.cookie |
| tmall | 渲染 | 375 / 2029 | 4128 / 2281 / 2404 | C1/M1；骨架占位 |
| pinduoduo | 渲染 | 267 / 1170 | 457 / 2152 / 5249 | C1/M1 共性 |
| meituan | 渲染 | 1073 / 21196 | 876 / 1278 / 2583 | C1/M1 高度失真 |
| dianping | 渲染（近空白） | 28 / 16 | 237 / 370 / 1039 | D3 风控/动态 DOM |
| ctrip | 失败(302) | - / - | 1590 / 3402 / 900 | N1 拒绝重定向 |
| amap | 失败(302) | - / - | 741 / 787 / 900 | N1 拒绝重定向 |
| 12306 | 渲染（近空白） | 16 / 16 | 1202 / 709 / 1713 | D3/J4 动态 DOM |
| zhihu | 失败(403) | - / - | 239 / 471 / 900 | N2 HTTP 403 |
| weibo | 失败(302) | - / - | 1596 / 1450 / 4106 | N1 拒绝重定向 |
| douban | 失败(403) | - / - | 1316 / 4183 / 5955 | N2 HTTP 403 |
| xiaohongshu | 失败(302) | - / - | 1353 / 1763 / 3012 | N1 拒绝重定向 |
| bilibili | 失败(302) | - / - | 1488 / 644 / 1937 | N1 拒绝重定向 |
| iqiyi | 渲染（近空白） | 49 / 16 | 2035 / 1946 / 900 | D3/J4 动态 DOM |
| youku | 失败(302) | - / - | 1570 / 1890 / 2404 | N1 拒绝重定向 |
| kuaishou | 渲染（近空白） | 5 / 36 | 697 / 704 / 900 | D3/J4 动态 DOM |
| toutiao | 渲染（近空白） | 43 / 16 | 685 / 1742 / 2228 | D3/J4 动态 DOM |
| csdn | 失败(200) | - / - | 1554 / 7987 / 4006 | J1 脚本超 128KiB |
| juejin | 失败(200) | - / - | 1422 / 3282 / 2189 | J4 外链脚本缺失 |
| gitee | 渲染 | 2843 / 39061 | 2461 / 3341 / 6820 | C1/M1 高度失真 |
| aliyun | 失败(200) | - / - | 2894 / 10272 / 10654 | J2 document.cookie |

## 3. 按分类归纳问题根源

### JS / 脚本

**J1 — 单个内联脚本 128 KiB 硬上限（3 站致命）**
- 现象：`arc`（230099 字符）、`ifeng`（172081）、`csdn`（407380）均报 `Source length N exceeds the limit of 131072`。
- 根源：`src/Shone.Html5.Core/PageScript.cs` 的 `CompileOptions.MaxSourceLength = 128 * 1024`，由 Jaunt `JsCompiler` 在编译期抛 `SourceTooLarge`，解析在首个超长脚本处中止，整页无内容。现代站点常把 hydration 数据内联为 200–600 KiB 脚本（另见 `youku` 619113、`kuaishou` 296381 字符内联脚本）。
- 建议：提高上限或支持大脚本分片/惰性解析，避免单个脚本超限导致整页失败。

**J2 — `document.cookie` 未绑定（2 站致命，9 站引用）**
- 现象：`jd`、`aliyun` 报 `TypeError: Cannot read properties of undefined (reading 'split')`，均来自 `document.cookie.split(';')`。本地复现 `cookie` 用例：ShoneHtm `cookie=undefined`，WebView2 `cookie=`。
- 根源：`src/Shone.Html5.Core/PageScript.Tree.cs` 中 `class Document` 只提供 `readyState/currentScript/body/head/documentElement/doctype/title`，`PageScript.Documents.cs` 未补充 `cookie` 属性；`navigator.cookieEnabled` 虽已定义（`PageScript.Language.cs`），文档侧无对应读写实现。
- 建议：至少提供与宿主 Cookie 策略一致的 `document.cookie` 读/写语义（默认空字符串，写操作由宿主决定）。

**J3 — `document.referrer` 未绑定（1 站致命，3 站引用）**
- 现象：`sina` 报 `TypeError: Cannot read properties of undefined (reading 'toLowerCase')`，源码为 `F=document; F.referrer.toLowerCase()`。本地复现 `referrer` 用例：ShoneHtm 抛同样异常，WebView2 返回 `ref=`。
- 根源：同 J2，`Document` 缺失 `referrer` 属性；`PageNetworkContracts.cs` 已有 `Referrer` 字段但未暴露给 JS。
- 建议：补齐 `document.referrer`、`domain`、`URL`、`baseURI`、`characterSet`、`compatMode`。

**J4 — 外链脚本完全不加载（4 站致命，24/28 页面依赖）**
- 现象：`fishbowl`/`gov` 报 `$ is not defined`（jQuery 为 `<script src>`），`bing-cn` 报 `_d is not defined`（`_d` 在 `r.bing.com` 外链脚本中定义），`juejin` 报 `object._SdkGlueInit is not a function`（`sdk-glue.js` 未加载）。本地复现 `external-script` 用例：ShoneHtm `ext=undefined`。
- 根源：`src/Shone.Html5.Core/HtmlParser.cs` 的 `IsInlineClassic` 明确排除带 `src` 的 `<script>`，只把内联脚本加入 `tree.Scripts`；`HtmlDocument.cs` 仅执行 `_dom.Scripts`，`StartScriptFetch`（`HtmlDocument.Network.cs`）只服务 `fetch`/XHR，不服务 `<script src>`；`ParseTrusted(html, enableInlineModules)` 也仅支持内联模块，无外链模块装载器。
- 建议：按 HTML 规范实现外链经典脚本与模块的解析/阻塞/async/defer 执行，并支持协议相对 URL（`//host/path`，见 `jd`/`sina`/`aliyun`）和 `nonce`/`crossorigin`。这是影响面最大的单项缺口。

**J5 — 脚本错误传播与异步错误隔离**
- 现象：`ebtool` 报 `Unhandled Promise rejection: TypeError: Only HTTP(S) URL bases are supported`；任一内联脚本抛错即让 `HtmlDocument.Parse` 直接向调用方抛出，整页渲染中断。
- 根源：`PageScript.cs` 的 `UnhandledRejection` 将拒绝写入 `_reported`，`ReportErrors()` 在无 `ScriptError` 订阅时 `throw error`；`HtmlDocument.cs:243-268` 的 `ScriptError` 未订阅时同样重抛。浏览器规范中单脚本异常不应中止后续脚本与 DOM 解析。
- 建议：宿主提供错误收集回调而非整页中止；对未处理 Promise 拒绝仅上报并记录。

**J6 — 文档地址/基准 URL 缺失（测试台与宿主需共同处理）**
- 现象：`ebtool` 在设置 `document.Address` 后原 `Only HTTP(S) URL bases` 消失，转为后续 `Host function '__page_fetch' failed`（需要宿主 fetch 接线）。
- 根源：SiteCompare 直接 `HtmlDocument.Parse(html)` 未设置 `Address`，导致 `location.href="about:blank"`、`origin="null"`（`HtmlDocument.Environment.cs:128-131`），相对 `new URL(..., location.href)` 触发 `PageScript.Capabilities.cs:81` 的 `Only HTTP(S) URL bases are supported`。
- 建议：宿主导航时必须设置 `HtmlDocument.Address`；SiteCompare 已增加 `--set-address` 用于复现真实导航环境。

**J7 — 未验证项**：ES 模块导入图、import maps、Service Worker、WebAssembly、复杂框架 hydration（React 19/Vue/Next）在真实外链脚本条件下的行为未验证。

### DOM

**D1 — 表单元素原型映射错误（致命，影响所有表单命名访问）**
- 现象：`sogou` 报 `TypeError: Cannot read properties of undefined (reading 'focus')`，源码 `document.sf.query.focus()`。本地复现 `form-named`：`document.sf.query` 返回 `undefined`（WebView2 为 `OK:hello`）。
- 定位：本地最小复现确认 `document.createElement('form')` 与 `document.getElementById('sf')` 的原型均为 **`FocusEvent.prototype`**（`constructor.name === 'FocusEvent'`），而非 `HTMLFormElement.prototype`；因此 `tagName`、`nodeName`、`getAttribute`、`querySelector`、`elements`、`namedItem`、`reset` 全部缺失，`document.sf.query` 无法解析。其余 30 个常用标签的原型映射均正确，仅 `form` 异常。
- 根源：`src/Shone.Html5.Core/PageScript.Semantics.cs:123` 的 `semanticTypes` 映射 `{ ... form: HTMLFormElement ... }` 在引导脚本编译/执行后实际解析为 `FocusEvent`（`HTMLFormElement` 全局类本身正确，`HTMLFormElement.prototype !== FocusEvent.prototype`），属于 `PageScript.Semantics.cs` + Jaunt 引导脚本编译的深层问题；`node()` 使用该表创建包装对象（`PageScript.cs:609`）。
- 建议：优先修复 `semanticTypes.form` 的绑定并增加 `document.createElement('form') instanceof HTMLFormElement` 与 `document.formName.controlName` 断言。

**D2 — Document 标准属性与命名属性体系不完整**
- `Document` 缺失 `cookie`/`referrer`/`domain`/`URL`/`baseURI`/`characterSet`/`forms`/`images`/`scripts`/`styleSheets` 等常用属性（`PageScript.Tree.cs:171-214`、`PageScript.Documents.cs`），部分站点通过命名属性回退导致行为与浏览器不同。
- 命名属性索引位于 `src/Shone.Html5.Core/DomTree.NamedProperties.cs` 与 `PageScript.Collections.cs`，需与 D1 联合核对优先级（id / name / 表单控件 / iframe）。

**D3 — 动态 DOM 与 SPA 壳**
- `qq`（5 节点/36px）、`hainan-tax`（23/16）、`dianping`（28/16）、`12306`（16/16）、`iqiyi`（49/16）、`kuaishou`（5/36）、`toutiao`（43/16）在 SiteCompare 中仅有壳或脚本占位；WebView2 对应为 237–4564 节点、370–6755 字符、1039–8535px。
- 根源：J4 外链脚本缺失 + N1/N2/N3 网络策略差异 + J5 错误中止，导致客户端渲染/风控校验无法完成，而非布局引擎无法生成节点。

### CSS

**C1 — 外部样式表未加载（22/28 页面含 `<link rel=stylesheet>`）**
- SiteCompare 只解析内联 `<style>`，不请求外链 CSS；`taobao`/`tmall` 只剩灰色骨架占位，`meituan` 高度 21196px（WebView2 2583px）、`gitee` 39061px（WebView2 6820px）等明显失真。
- 根源：引擎侧已有 `HtmlDocument.StyleLinks.cs`、`DomTree.StyleSheets.cs` 与 `StartScriptFetch` 资源请求通道，但 SiteCompare 未接 `HostRequest`；Demo 宿主当前只加载顶层 HTML（`ShoneBrowser.cs`）。需宿主接通样式资源请求并遵守 v0.7 可信网络默认权限。

**C2 — `backdrop-filter` 未实现**
- 使用站点：`aliyun`、`ebtool`、`gitee`（毛玻璃导航栏/卡片）。
- 根源：`src/Shone.Html5.Core/CssFilters.cs` 仅解析 `filter`（`ParseFilter`/`ParseDrawingFilter`），全仓无 `backdrop-filter` 值解析与绘制路径。

**C3 — 外链字体与 `@font-face` 资源**
- `ebtool` 使用 `@font-face`，站点普遍使用 WOFF2 图标/正文；`HtmlDocument.Fonts.cs` 与 `CssCascade.Responsive.cs` 有 `@font-face` 规则解析，但字体文件加载依赖宿主请求与格式解码能力，本轮未验证。

**C4 — 核心 CSS 布局能力经对照基本正常（非主因）**
- 本地 14 个最小复现中，以下用例 ShoneHtm 与 WebView2 数值完全一致：
  - `css-grid`: `0,100,110,280,400,100`（三列 + gap）
  - `css-flex-gap`: `0,100,200`
  - `css-media`: `w=200,bg=rgb(255, 0, 0)`
  - `css-vars`: `w=150,bg=rgb(10, 20, 30)`
  - `css-supports-has`: `has=rgb(0, 128, 0),supports=120`
  - `css-clamp`: `w=300`
- 结论：应优先修复资源加载与脚本/DOM 绑定，而非重写布局引擎。

### Media

**M1 — 栅格图解码仅支持 PNG（+ 内联/文本 SVG）**
- 现象：本地复现 `media-image` 中，ShoneHtm 对 `/pixel.png` 返回 `ext=true/0`（未加载，SiteCompare 无宿主取图），对 `data:image/svg+xml` 返回 `svg=true/100`；WebView2 对 PNG 与 SVG 均正常。
- 根源：`src/Shone.Html5View/HtmlDocument.Images.cs:339-361` 的 `Decode(byte[])` 要求 `PngCodec.CanDecode(png)` 且校验 PNG `IHDR`/`IEND` 块；`HtmlDocument.Backgrounds.cs` 复用 `DecodeAsset`。尽管请求头声明 `Accept: image/png,image/jpeg,image/gif,image/webp,image/svg+xml`，实际网络响应若为 JPEG/GIF/WebP/AVIF 会被直接拒绝。站点首页大量使用 JPEG/WebP，导致 logo、banner、商品图全部空白。
- 建议：在允许的依赖范围（`Sdcb.SimdCodecs.*`）内补齐 JPEG/GIF/WebP 解码，或由宿主统一转码为 PNG 后调用 `CompleteImage`。

**M2 — 图像/媒体宿主请求未接通**
- 引擎提供 `SetImageLoader`、`HostRequestCompleted/Failed`、`CompleteImage`、`CompleteImageResource` 等入口，但 SiteCompare 和 Demo 外部导航未完整接线；因此 16 个“渲染成功”站点的外链图片均缺失。

**M3 — 响应式图片与预算**
- `srcset`/`sizes`/`<picture>`/`loading=lazy` 已在 `HtmlDocument.Images.cs` 识别（`_responsive`、`PromoteImages`、`RefreshPicture`），但需与 M1/M2 配合才能生效；单图 ≤2 MB、≤4096×4096、单文档 ≤256 请求、懒加载 256px margin，对高分辨率大图可能过严。
- 未验证：`<video>`/`<audio>` 实际播放、`canvas` 复杂绘制、WebGL 回退。

### 网络 / 宿主与测试工具（非引擎核心，但决定首页可达性）

| 编号 | 现象 | 站点 | 根源与建议 |
|---|---|---|---|
| N1 | 302 重定向被拒 | ctrip、amap、weibo、xiaohongshu、bilibili、youku（6） | SiteCompare 为保持显式主机白名单主动拒绝 `Location`；WebView2 全部跟随成功。宿主需按 v0.7 可信网络策略跟随同源/可信重定向并保留代次校验。 |
| N2 | HTTP 403 | netease、sohu、zhihu、douban（4） | 默认 `HttpClient` 无浏览器 UA/Cookie/TLS 指纹；WebView2 正常。宿主应提供合规默认 UA 与 Cookie 容器。 |
| N3 | Cookie 探测/风控跳转 | amap、ctrip、weibo、dianping | `ShoneBrowser`/SiteCompare 均 `UseCookies=false`；`amap` 先跳 `__amap_cookie_probe`，`ctrip` 跳 `verify.ctrip.com`。 |
| N4 | 仅 UTF-8 解码 | 本批站点多为 UTF-8，但通用性不足 | SiteCompare 使用 `Encoding.UTF8.GetString`；本地 `charset-gbk` 复现：ShoneHtm 乱码 `�������Ĳ���`，WebView2 正确显示中文。应按 HTTP `Content-Type` 与 `<meta charset>` 解码。 |
| N5 | 工具说明与实际不符 | SiteCompare `report.json` mode 字段 | 文案称“Scripts are not executed”，实际 `HtmlDocument.Parse` 会执行内联脚本并因脚本错误报告 `failed`。应修正描述，区分内联执行与外链不加载。 |

## 4. 修复优先级建议

1. **P0（直接决定能否打开首页）**
   - J4 外链经典脚本/模块装载（含协议相对 URL、阻塞/`async`/`defer` 顺序）；
   - J2/J3 `document.cookie`、`document.referrer` 及 J6 文档地址设置；
   - D1 `semanticTypes.form` 原型映射修复（搜狗及所有表单站点）；
   - J1 128 KiB 单脚本上限提升/分片；
   - M1 补齐 JPEG/GIF/WebP 解码或宿主转码通路；
   - J5 单脚本错误不中断整页解析。
2. **P1（决定页面完整度与视觉一致性）**
   - C1/N1/N2/N3/N4 宿主资源与导航管线（样式、图片、重定向、UA、Cookie、编码检测）；
   - C2 `backdrop-filter`；C3 外链字体；
   - 命名属性/Document 标准属性补全（D2）。
3. **P2（框架级兼容与验证）**
   - 在 P0 完成后重跑 38 站，针对 SPA/风控站点核对 hydration、路由与动态 DOM；
   - 补齐 ES 模块、Service Worker、媒体播放、长稳与像素差异报告。

## 5. 复现方式与证据

- 站点清单：`artifacts/sitecompare/sites-catalog.json`（与 `SiteCatalog.cs` 38 项一一对应）。
- ShoneHtm 运行：`dotnet run -c Release --project tools/Shone.Html5View.SiteCompare -- --sites artifacts/sitecompare/sites-catalog.json --output artifacts/sitecompare/catalog2 --dump-html`；报告 `artifacts/sitecompare/catalog2/report.json`，含逐站 HTML 快照与 PPM 渲染图。
- WebView2 对照：`dotnet run -c Release --project tools/Shone.Html5.WebViewProbe -- --sites artifacts/sitecompare/sites-catalog.json --output artifacts/sitecompare/webview --wait-ms 2000`；合并结果 `artifacts/sitecompare/webview-merged.json`（38 张 PNG）。
- 本地复现：`artifacts/sitecompare/repro-server.mjs`、`sites-repro.json`、`repro-sc/report.json`、`repro-wv/report.json`（14 个用例，含 `--eval` 与 `--set-address` 诊断输出）及 `form-diag` 表单原型专项用例，共 15 项。
- 诊断工具增强（仅工具层，未改核心引擎）：SiteCompare 新增 `--dump-html`、`--eval`、`--set-address`；WebViewProbe 新增 `--sites`、`--output`、`--wait-ms`、`--nav-timeout`。
- 已知无关问题：`dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --browser-shell` 失败于 `Browser shell host loads external HTML without scripts`，与 v0.7 可信默认权限后的旧断言过时有关，非本轮工具改动引入。

## 6. 未验证项

- 真实宿主（Demo）在 v0.7 权限下接通脚本/样式/图片请求后的 38 站复测结果；
- 硬件 GPU draws、断批原因、像素差分定量指标（本轮为 1280×900 软件渲染/TestTextEngine 字形下的数据）；
- 外链字体、视频/音频播放、WebGL、Service Worker、NativeAOT。

## 7. 修复进度（实现后，复验前）

本节记录 2026-12-25 的代码改动，不代表网站复测通过。按本轮要求，当前阶段只做 Release 编译检查，真实网站和回归集成结果留待修复收尾统一验证。

- J1 将 Jaunt 页面脚本编译上限提至有界 8 MiB、AST 节点 4,194,304、嵌套 512，并同步提高执行、栈和跟踪分配预算。编译超时、单页硬上限和宿主取消仍保留。
- J2/J3/D1 增加宿主可配置的 `document.cookie`、`document.referrer`，Cookie 写入交给宿主策略处理，`navigator.cookieEnabled` 反映宿主设置。表单代理原型显式绑定 `HTMLFormElement.prototype`。
- J4 增加外链经典脚本请求，支持解析阻塞、`async`、`defer`、协议相对地址、`crossorigin`、`referrerpolicy`、请求取消和过期结果检查。外链 ES module/import graph、动态 `import()` 和有界 import maps 已接入。
- J5 脚本异常及未处理 Promise 拒绝改为可选上报，不再默认中止后续文档解析。异常诊断回调自身抛错也不会打断解析。
- J6 Demo 外部导航现设置最终文档地址和 referrer。Demo 宿主接入有界请求管线、有限重定向、Cookie 容器、UA、CORS 预检与响应校验、外链脚本、样式、图片和字体请求，以及按 BOM、HTTP charset、meta charset 解码。
- C1/M2 的引擎资源入口已有宿主消费者。站点实际样式、图片和字体显示仍需真实运行确认。C2 `backdrop-filter` 仍未实现。C3 字体解码当前接受 SFNT/OTF，WOFF/WOFF2 仍不支持。
- M1 原报告所写的“栅格解码仅 PNG”与当前代码不符。现有 `HtmlDocument.Raster.cs` 已使用锁定的 `Sdcb.SimdCodecs.*` 解码 JPEG、GIF 和 WebP，PNG 也已支持。本轮补通的是 Demo 资源请求，不声称 AVIF 或所有站点资源均可显示。
- N1/N3/N4 在 Demo 层增加手动有界重定向、Cookie 容器和响应编码识别。N2 的默认 UA 与 Cookie 支持已补充，但反机器人策略和站点 HTTP 403 仍由对端决定。HTTP 错误响应正文会继续交给文档渲染路径。

## 8. 二轮反馈后的修复批次（编译阶段）

本批次将二轮截图中的致命预算和宿主缺口纳入修复队列。当前只完成 Release 编译验证，未把历史截图数据改写为复测结论。

- JS 采用有界 8 MiB 源码、4,194,304 AST 节点、512 层可捕获调用栈、20M 指令和 768 MiB realm 跟踪分配上限。超限仍会隔离脚本执行，页面生命周期保持可回收。
- CSS 选择器匹配和查询预算提升到 1,048,576，变量环境提升到 2,048 项，float exclusion 保留独立预算和安全降级。`backdrop-filter` 已加入 v0.8 批准的有界层路径，AwAUI 无场景采样时退化为元素层滤镜。
- LiveHost 已接入脚本导航、可信导航文档替换、并发统计原子汇总和不再声明未实现的 AVIF 响应格式。import maps 支持有界 `imports`、`scopes`、最长前缀和 `null` 阻断。
- WOFF1 解码、XHR `withCredentials`、Storage、传统 performance timing、`Document.hasFocus()` 和 `HTMLScriptElement` 均已接入。WOFF2、AVIF、WebGL、wasm、Intl 仍分别按能力边界处理或未验证。

当前验证只有全解决方案 Release 编译通过，0 警告、0 错误。SiteCompare 仍是静态 HTML 对照工具，其旧报告不能作为以上改动的复验结果。
