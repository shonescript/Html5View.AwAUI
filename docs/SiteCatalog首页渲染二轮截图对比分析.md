# SiteCatalog 首页渲染二轮截图对比分析（ShoneHtm vs WebView2）

## 1. 结论摘要

二轮在修复第一轮主要问题后，以 `SiteCompare --live` 按 `ShoneBrowser` 的真实宿主方式（重定向、Cookie、浏览器 UA、字符集识别、外链脚本/样式/图片/字体）重新渲染 38 个首页，并与 WebView2 同视口 1280×900 截图逐站并排对照。

- **可达性大幅提升**：32/38 完成 live 渲染（第一轮仅 16/38 且 7 个近空白）；6 个致命失败全部来自有界预算/调用栈，而非网络或 HTML 解析。
- **版面骨架已初步成立**：`sogou`（changed 0.066 / layoutErr 4.24）、`baidu`（0.092 / 21.43）、`jd`（0.252 / 26.24）、`cnblogs`（0.347 / 36.90）、`csdn`（0.345 / 33.62）等站点首屏框架、栅格与 WebView2 基本对齐；`ebtool` 内容高度 23042 vs WebView2 24241，`netease` 8272 vs 8375，`douban` 5281 vs 5955。
- **主要矛盾已从"资源不加载"转为"脚本跑不完 / 跑不对"**：32 个成功站点中有 23 个记录了 `ScriptErrors`，其中 13 个命中 JS 编译或执行预算（AST 131072 节点、1 MiB 源码、200 万指令、2 秒超时、256 MiB 跟踪分配、128 层调用栈），其余集中在全局 API 缺失与 DOM/表单命名属性语义残留。
- **像素差异整体仍大**：32 个可对照站点平均 `changedRatio = 0.600`、平均 `meanChannelError = 85.80`、平均 `layoutError = 84.60`；`changedRatio ≥ 0.7` 有 11 站，`0.4–0.7` 有 15 站，`< 0.4` 仅 6 站。
- **必须区分测试口径差异**：`StaticPageRenderer` 使用 `TestTextEngine` 与软件渲染，左侧截图中文字显示为黑色/灰色测试字形条，而非真实字形；因此 `changedRatio` 是"版面 + 内容 + 文字 + 图片"的综合差异，不能直接当作纯布局错误。判定版面是否对齐应结合内容高度、DOM 节点数、并排截图中的区块位置与脚本错误一起看。

## 2. 逐站结果矩阵

说明：`changed` / `layoutErr` 来自 `artifacts/sitecompare/pixel-metrics.json`；`n` 为 DOM 节点数，`h` 为 ShoneHtm 内容高度，`wvH` / `wvTxt` 为 WebView2 内容高度与可见文本长度；`req` / `KB` 为 live 宿主子资源请求数与字节数。

| 站点 | live 状态 | n / h | req / KB | changed / layoutErr | WebView2 对照 | 主要版面现象与首要障碍 |
| --- | --- | --- | --- | --- | --- | --- |
| cnblogs | rendered-live | 2163 / 4300 | 13 / 445 | 0.347 / 36.90 | h=3541 txt=6293 | 首屏框架与列表区接近；正文/头像/图标缺失，`$ is not defined`、`innerHTML`、`.split` |
| awaui | rendered-live | 744 / 900 | 23 / 1549 | 0.947 / 193.90 | h=4860 txt=1581 | 左仅深色导航骨架，右完整文档站；`performance.navigationStart`、`HTMLScriptElement`、Clerk 报错 |
| arc | rendered-live | 2155 / 5349 | 45 / 2239 | 0.476 / 109.42 | h=6563 txt=7835 | 轮廓接近但卡片与配色差异大；`navigationStart`、`HTMLScriptElement`、Clerk publishableKey |
| ebtool | rendered-live | 11019 / 23042 | 8 / 787 | 0.474 / 55.56 | h=24241 txt=18968 | 主结构高度基本一致；表格文字/按钮/二维码缺失；AST 预算、`QRCode is not defined` |
| h5test | rendered-live | 267 / 2664 | 9 / 355 | 0.586 / 53.94 | h=5955 txt=10358 | 顶部特性表已渲染，评分 518/555 与分类分数区缺失；`navigationStart` 连续报错 |
| fishbowl | rendered-live | 1673 / 2904 | 136 / 2436 | 0.992 / 199.87 | h=2802 txt=1941 | 左为浅色表单骨架，右为深色性能浮层与完整内容；`$`/`layui` 未定义、`FileCache` TDZ |
| baidu | rendered-live | 848 / 900 | 17 / 2615 | 0.092 / 21.43 | h=900 txt=394 | 高度一致，搜索框与热搜位置基本吻合；AST 预算导致热搜动态数据差异 |
| sogou | rendered-live | 497 / 900 | 14 / 643 | 0.066 / 4.24 | h=900 txt=224 | 最接近基线；仅测试字形与热词细节差异；`charAt`/`focus`/`getAttribute` 残留 |
| bing-cn | **failed** | — | — | — | h=2871 txt=370 | `CSS complexity limit exceeded.`，首屏完全不可用 |
| qq | rendered-live | 894 / 3334 | 24 / 1865 | 0.912 / 138.54 | h=8535 txt=6703 | 左仅导航与搜索条骨架，右完整门户；`slice` ×6、`getItem` |
| sina | rendered-live | 7450 / 6312 | 61 / 1246 | 0.401 / 55.31 | WebView2 12s 超时（retry4 基线） | 主体框架已成形，正文/侧栏有出入；`Invalid timeout`、`undefined is not a function` |
| netease | rendered-live | 6252 / 8272 | 35 / 2674 | 0.493 / 50.43 | h=8375 txt=7645 | 高度几乎一致，频道/广告/正文数据缺失；AST、`XHR credentials are unsupported`、`Invalid scheme` |
| sohu | rendered-live | 1112 / 1723 | 28 / 1147 | 0.503 / 70.64 | WebView2 Navigation failed: 9（retry2 基线） | 页面显著短于基线；AST、`value`/`indexOf` |
| ifeng | **failed** | — | — | — | h=8322 txt=10801 | `Float exclusion budget exceeded.`，布局阶段中断 |
| gov | rendered-live | 1968 / 900 | 39 / 1366 | 0.546 / 63.51 | h=2462 txt=1289 | 顶部栏与搜索框在位，正文栏目缺失；`localStorage is not defined`、`indexOf` |
| hainan-tax | rendered-live | 35 / 0 | 8 / 1865 | 0.983 / 125.03 | h=900 txt=616 | 左几乎空白，右完整政务首页；脚本注入与首屏内容生成失败 |
| taobao | **failed** | — | — | — | h=2380 txt=2203 | `Tracked allocation budget of 268435456 bytes exceeded.` |
| jd | rendered-live | 2010 / 1479 | 21 / 3556 | 0.252 / 26.24 | h=5129 txt=5897 | 顶部搜索栏与左分类骨架近似，商品楼层空白；1.37 MiB 超 1 MiB 源码上限 |
| tmall | rendered-live | 12836 / 2074 | 22 / 3343 | 0.393 / 51.18 | h=2404 txt=2264 | 促销条与楼层骨架接近，商品卡/图片缺失；AST 预算 |
| pinduoduo | rendered-live | 272 / 2493 | 14 / 1838 | 0.663 / 51.16 | h=5249 txt=2114 | 首屏红色下载横幅与手机图正确；下方限时秒杀等动态楼层缺失；AST 预算 |
| meituan | rendered-live | 1077 / 900 | 17 / 1697 | 0.578 / 38.70 | h=2583 txt=1278 | 仅顶部搜索骨架，右为完整列表；`push` 报错 |
| dianping | rendered-live | 58 / 916 | 244 / 143 | 0.907 / 193.85 | h=900 txt=96 | 双方均非正常首页：右为验证码/反爬页，左为空白页；244 个请求多为风控链路 |
| ctrip | rendered-live | 203 / 906 | 10 / 448 | 0.948 / 100.27 | h=900 txt=3388 | 仅顶部条骨架，右完整旅游首页；`push` 报错 |
| amap | rendered-live | 603 / 0 | 39 / 1213 | 0.467 / 22.32 | h=900 txt=798 | 内容高度为 0、局部浮层有绘制，地图主体与搜索面板缺失 |
| 12306 | rendered-live | 16 / 16 | 0 / 0 | 0.663 / 43.54 | h=1713 txt=709 | 左空白；首页仅含 `window.location="/mormhweb/"` 跳转，LiveHost 未接 `NavigationRequested`（宿主缺口） |
| zhihu | rendered-live | 277 / 900 | 28 / 2238 | 0.717 / 50.62 | h=900 txt=471 | 背景插画已正确加载，登录卡片仅骨架，二维码/输入框缺失；`localStorage`、`indexOf` |
| weibo | rendered-live | 28 / 16 | 6 / 96 | 0.997 / 203.30 | h=4342 txt=1314 | 左全白，右完整首页；左侧停在 Sina Visitor System 访客风控页，`undefined is not a function` |
| douban | rendered-live | 3432 / 5281 | 30 / 1737 | 0.628 / 39.69 | h=5955 txt=4005 | 导航与左栏条目接近，右侧海报/书影音卡缺失；`don't support localstorage`、`toLowerCase` |
| xiaohongshu | rendered-live | 1770 / **2113022** | 17 / 4519 | 0.974 / 207.47 | h=3198 txt=1871 | 内容高度异常发散至 211 万 px；`localStorage`、语法嵌套深度、200 万指令预算 |
| bilibili | **failed** | — | — | — | h=1937 txt=690 | `CSS complexity limit exceeded.` |
| iqiyi | rendered-live | 50 / 0 | 23 / 7165 | 0.576 / 43.77 | h=900 txt=1699 | 高度 0；6 个脚本重复触发 AST 131072 预算，动态内容未生成 |
| youku | rendered-live | 1923 / 3295 | 16 / 3582 | 0.988 / 205.51 | h=2404 txt=1899 | 左近乎空白骨架，右完整视频首页；AST ×7、1.17 MiB 超 1 MiB 上限 |
| kuaishou | rendered-live | 337 / 900 | 13 / 846 | 0.784 / 54.22 | h=900 txt=704 | 左深色侧栏骨架、无视频主体，右完整视频流；`instanceof` 右值非对象 ×3 |
| toutiao | rendered-live | 45 / 16 | 1 / 102 | 0.657 / 142.45 | h=2350 txt=1833 | 左近乎空白，右完整新闻流；仅 1 个子资源，脚本跳转/SSR 数据未消费 |
| csdn | rendered-live | 2866 / 900 | 40 / 3205 | 0.345 / 33.62 | h=4006 txt=7519 | 顶部导航与文章列表骨架接近，正文/推荐位缺失；`charAt`、AST、`hasFocus is not a function` ×5 |
| juejin | rendered-live | 645 / 536 | 16 / 1831 | 0.687 / 19.00 | h=2090 txt=3149 | 左接近空白，右完整信息流；AST 预算 |
| gitee | **failed** | — | — | — | h=6820 txt=3341 | `CSS variable limit exceeded.`（>512 变量） |
| aliyun | **failed** | — | — | — | h=10654 txt=10272 | `Maximum call stack depth (128) exceeded.` |

差异分桶（32 个可对照站点）：`<0.15`：baidu、sogou；`0.15–0.4`：cnblogs、jd、tmall、csdn；`0.4–0.7`：arc、ebtool、h5test、sina、netease、sohu、gov、pinduoduo、meituan、amap、12306、douban、iqiyi、toutiao、juejin；`≥0.7`：awaui、fishbowl、qq、hainan-tax、dianping、ctrip、zhihu、weibo、xiaohongshu、youku、kuaishou。

## 3. 按分类归纳问题根源

### JS / 脚本（当前第一大阻塞，影响 25+ 站点）

1. **AST 节点预算 128×1024 是新版最集中的失败点**（`src/Shone.Html5.Core/PageScript.cs:13-18`，`JsCompiler.cs:374`）。13 个站点出现 `Source exceeds the AST node budget of 131072`：ebtool、baidu、netease、sohu、tmall、pinduoduo、csdn、juejin、iqiyi（6 次）、youku（7 次）等。现代前端 bundle（含内联 hydration 数据或打包器产物）单文件轻松超过 13 万 AST 节点。第一轮提高到 1 MiB 源码上限后，AST 上限成为新的硬门槛。
2. **单脚本源码上限 1 MiB 仍被突破**（`PageScript.cs:17`、`JsCompiler.cs:200/236/435`）：`jd` 报 `Source length 1375096 exceeds the limit of 1048576`，`youku` 报 `1169269`。
3. **执行期预算与栈深不足**：`WorkLimit = 2_000_000`（`PageScript.cs:11`）、`MaxTrackedBytes = 256 MiB`（`PageScript.cs:74`、`Realm.cs:646`）、`Vm.cs:266/970` 的指令与栈深。`xiaohongshu` 命中指令预算与语法嵌套深度；`taobao` 命中 256 MiB 跟踪分配；`aliyun` 命中 128 层调用栈；`sina` 报 `Invalid timeout`。
4. **前端常用全局 API 缺失**：
   - `performance.navigationStart`（`src/Shone.Html5.Core/PageScript.Timing.cs:5-84` 仅实现 `Performance` 的 `now/mark/measure/entries`，未挂 `navigationStart` 等传统属性），导致 `arc`、`h5test` 等连续报错。
   - `localStorage`（`gov`、`douban`、`xiaohongshu`、`qq` 的 `getItem`）在 `src/Shone.Html5.Core` 无实现。
   - `document.hasFocus`（`csdn` ×5）、`HTMLScriptElement`（`arc`）、`QRCode`/`layui`/`$`（第三方库未加载或全局未暴露）。
   - `XHR credentials are unsupported`（`netease`，`PageScript.Fetch.cs:497`），现代站点带 `withCredentials` 的 XHR 会直接失败。
5. **脚本驱动导航未接入 LiveHost**：`12306.html` 全文只有 `window.location="/mormhweb/"`；引擎侧 `PageScript.Navigation.cs:43-61` 已正确调用 `host.navigate`，`HtmlDocument.Links.cs:14,78-81` 也提供 `NavigationRequested` 事件，但 `LiveHost` 未订阅该事件，导致 `0` 个子资源请求与空白页。这是测试宿主缺口，需要在宿主侧补 `NavigationRequested` 并重跑，不能据此判定引擎缺陷。
6. **反爬/访客系统导致的等价差异**：`weibo` 首屏停在 "Sina Visitor System"，`dianping` 双侧均为验证码/风控页，此类站点的像素差异不应直接归咎于渲染引擎，但脚本需能执行到访客流程末端才能进入真实首页。

### DOM / 表单语义（第一轮遗留的局部问题）

1. 第一轮定位的 `semanticTypes.form` 原型错映射已修复（`PageScript.Semantics.cs:123,136`，`form: HTMLFormElement` 与 `if (tag === 'form') return HTMLFormElement.prototype`），表单命名属性路径整体恢复。
2. 仍有残留错误集中在 `sogou`、`csdn`、`toutiao`、`zhihu`、`cnblogs`、`fishbowl`、`gov`、`sohu`：
   - `Cannot read properties of undefined (reading 'charAt' | 'focus' | 'slice' | 'indexOf' | 'value' | 'substring' | 'match' | 'push' | 'toLowerCase')`
   - `object.getAttribute is not a function`、`object.hasFocus is not a function`、`Right-hand side of 'instanceof' is not an object`
   - `Cannot set properties of undefined (setting 'innerHTML')`
   这些错误模式高度一致：疑似 `document.activeElement` / `elementFromPoint` / 表单命名属性代理返回了非 Element 对象或 `undefined`，使调用方拿到字符串/普通对象后当作节点或字符串使用。建议以 `sogou`、`csdn`、`toutiao` 的失败调用栈做定向单步复现。
3. `fishbowl` 的 `ReferenceError: Cannot access 'FileCache' before initialization` 说明绑定初始化顺序（TDZ）仍有边界问题。

### CSS / 布局（6 个致命失败中的 4 个来自 CSS）

1. **CSS 复杂度预算 131072**（`CssCascade.cs:292,457,499`、`CssCascade.Pseudo.cs:96`、`CssCascade.Responsive.cs:238`）：`bing-cn`、`bilibili` 直接失败。选择器匹配预算为全局每元素/全局共享计数，现代站点大规模 utility CSS + `:has()`/`:not()` 组合容易耗尽。
2. **CSS 变量预算 512**（`CssVariables.cs:19`）：`gitee` 失败。
3. **Float exclusion 预算**（`LayoutTree.Floats.cs:72`）：`ifeng` 失败；浮动墙场景下大量已完成 band 会吃光扫描预算。
4. **布局发散**：`xiaohongshu` 内容高度 2,113,022 px，说明存在未被有界约束的循环/百分比或脚本注入导致的布局失控，需定位具体节点。
5. 其余站点骨架（flex/grid/首屏栅格）与 WebView2 基本对齐，说明第一轮 CSS 能力基线有效；`sogou`、`baidu` 的低差异也印证了这一点。

### Media / 资源呈现

1. 解码能力较第一轮已补齐：`HtmlDocument.Raster.cs:36-96` 通过 `ImageDecoder.DetectFormat` 支持 PNG、JPEG、GIF、WebP（含动画）与自包含 SVG（`HtmlDocument.Images.cs:289-336`）。截图中 `zhihu` 背景插画、`pinduoduo` 首屏手机图、`douban` 部分海报、`fishbowl` 图标均已正确呈现，验证了解码链路生效。
2. 仍缺失：AVIF（`LiveHost` 的 `Accept` 仍声明 `image/avif`，但 `DecodeAsset` 只接受 PNG/WebP/GIF/JPEG）；`ImageDecoder.Decode` 与 `DecodeAsset` 的 4096×4096 / `MaxBytes` 限制可能拒绝大图与高清背景；WebP 要求 `RIFF` 长度严格等于 `bytes.Length-8`（`HtmlDocument.Raster.cs:57`），常见带尾部填充的 WebP 会被误拒。
3. 大量商品图、头像、视频封面仍为空，主要不是解码失败，而是承载它们的 DOM 由受预算阻塞的脚本生成（见 JS 类）；需在解除脚本预算后复查真正的图片缺口。
4. 视频/动画与 Canvas 动态画面未在静态截图中验证。

### 网络 / 宿主与验证口径

1. `LiveHost` 已覆盖重定向、Cookie、UA、字符集（含 GBK/UTF-8 BOM）、2 MiB 子资源预算与 owner-thread 同步泵（`tools/Shone.Html5View.SiteCompare/LiveHost.cs:35-242`），与 `ShoneBrowser` 宿主行为一致；首轮的"外链脚本不加载"已基本解决（`fishbowl` 136 请求、`sina` 61 请求、`csdn` 40 请求、`amap` 39 请求）。
2. 未接入 `NavigationRequested`（见 JS 类第 5 点）；`Pump` 固定 120 帧 / 1500ms settle / 总计 12s 上限，长链路 SPA 与慢站可能未充分 settle。
3. 字体、CDN 灰度、登录态与第三方追踪与真实浏览器存在环境差异；`dianping`/`weibo` 的访客风控页即属此类。
4. **测试口径限制**：第 2–6 节的 `StaticPageRenderer` 用 `TestTextEngine`（`tools/Shared/StaticPageRenderer.cs:25,41`）替代真实字体引擎，左侧文字是测试字形条，评估版面时应以区块位置、尺寸、高度、图片与 `layoutError` 趋势为主；真实字体引擎对照见第 7 节。
5. WebView2 基线中 `sina` 12s 超时、`sohu` Navigation failed: 9，分别使用了 retry4/retry2 截图，基线本身不稳定。

## 4. 修复优先级建议

**P0（解除致命失败与最大面积阻塞）**

1. 将 JS 编译预算改为"按脚本来源分层 + 可配置"：对内联 hydration 与大 bundle 放宽 `MaxNodes`（如 512K–1M）与 `MaxSourceLength`（如 4 MiB），保留单页总指令/总分配/超时硬上限，避免单脚本膨胀拖垮整页。优先覆盖 `baidu`、`ebtool`、`iqiyi`、`youku`、`tmall`、`pinduoduo`、`netease`、`sohu`、`csdn`、`juejin`。
2. 补齐高频全局 API：`performance.navigationStart` 等传统 timing 属性、`localStorage`/`sessionStorage`（有界配额）、`document.hasFocus()`、`HTMLScriptElement` 接口；按站点顺序可一次解锁 `arc`、`h5test`、`gov`、`douban`、`xiaohongshu`、`csdn`。
3. 放宽 CSS 预算或改为"截断低优先级规则而非抛异常"：CSS 复杂度 131072→至少 1M、CSS 变量 512→2048、Float exclusion 预算提升并支持跳过过期 band，先让 `bing-cn`、`bilibili`、`gitee`、`ifeng` 能进首屏。
4. 将 `MaxTrackedBytes` / 栈深 / 指令预算的"超限即整页失败"改为"脚本级隔离 + 错误事件 + 继续渲染"，避免 `taobao`、`aliyun` 整页归零。

**P1（恢复动态内容与版面）**

5. 定向修复 DOM/表单命名属性代理与非 Element 返回值：以 `sogou`、`csdn`、`toutiao`、`zhihu`、`cnblogs` 的 `charAt`/`focus`/`getAttribute`/`hasFocus`/`instanceof` 报错建立最小复现，核对 `document.activeElement`、`elementFromPoint`、表单命名属性对象类型。
6. 修 `XHR withCredentials`（`PageScript.Fetch.cs:497`）与 `Invalid scheme` 等 URL 校验边界，覆盖 `netease`、`sina`。
7. 补齐 AVIF 解码或移除 `Accept: image/avif`；放宽 WebP RIFF 长度严格校验与 4096 尺寸限制。
8. 在 `LiveHost` 中订阅 `NavigationRequested`（含 `replace` 与 POST），重测 `12306`、`toutiao`、`iqiyi` 等脚本跳转站；延长 SPA settle 窗口并做二次截图确认。

**P2（验证体系与口径）**

9. 为像素对照引入真实字体引擎或统一文本遮蔽模式，使 `changedRatio` / `layoutError` 可解释；对 `xiaohongshu` 的 211 万 px 高度发散做专项回归。
10. WebView2 基线增加重试与稳定判定（当前 `sina`、`sohu` 基线失败），并对 `weibo`、`dianping` 等风控页单独标注"非正常首页"，不纳入引擎缺陷统计。
11. 将本轮 23 个 `ScriptErrors` 站点逐一转成最小复现，纳入 `Verify-G4.cmd` 或独立 CI 检查，防止后续调整预算后回归。

## 5. 复现方式与证据

```sh
# 1) ShoneHtm live 模式（38 站）
dotnet run -c Release --project tools/Shone.Html5View.SiteCompare -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/live38 --live

# 2) WebView2 基线
dotnet run -c Release --project tools/Shone.Html5.WebViewProbe -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/webview38 --wait-ms 3000 --nav-timeout 12

# 3) 并排截图与像素指标
node artifacts/sitecompare/compare-shots.mjs
```

证据路径：

- `artifacts/sitecompare/live38/report.json`、`live38-run.log`
- `artifacts/sitecompare/webview38/report.json`、`webview38-run.log`（及 `webview-retry2/4` 的稳定基线）
- `artifacts/sitecompare/pixel-metrics.json`
- `artifacts/sitecompare/pairs/<site>.png`（左 ShoneHtm live、右 WebView2）、`pairs/sheet-1.png` … `sheet-9.png`（`sheet-10.png` 因最后两站 gitee/aliyun 均致命失败而为空）
- `artifacts/sitecompare/raw/*.html`（本轮抓取的原始首页 HTML）
- `docs/SiteCatalog首页兼容性问题分析.md`（第一轮报告）

## 6. 未验证项

- 动画、视频播放、Canvas/WebGL 与音频在真实宿主中的表现（静态截图未覆盖）。
- 登录态、Cookie 持久化、跨页导航与 SPA 路由（LiveHost 未接 `NavigationRequested`）。
- `weibo`、`dianping` 等风控站通过访客校验后的真实首页（本轮双侧均停留在验证/访客页）。
- 修复后重新运行全量 38 站的对比结果；第 2–6 节表格数据对应 `--real-fonts` 接入前、`TestTextEngine` 下的二轮代码快照，第 7 节为真实字体引擎复测结果。

## 7. 补充：真实字体引擎对照（`--real-fonts`）

左侧截图此前只有色块/黑条，是因为 `StaticPageRenderer` 传入了 `AwAUI.Text.Testing.TestTextEngine`：它用定宽占位字形（box glyph）测量与绘制文字，只用于布局验收，不加载系统字体。这不影响布局逻辑，但使并排截图中的文字不可读、像素差异被字形差异放大。

现已为 `StaticPageRenderer` 增加 `TextEngine?` 可选参数与 `CreateTextEngine()`（使用 `AwAUI.Text.DefaultTextEngine` + `FontCollection` + `DirectorySystemFontProvider`，加载 Windows 系统字体及 `Segoe UI`/`Microsoft YaHei`/`Arial` 回退），并在 `SiteCompare` 增加 `--real-fonts` 开关；默认仍保留 `TestTextEngine` 以免破坏既有确定性基线。

```sh
dotnet run -c Release --project tools/Shone.Html5View.SiteCompare -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/live38-fonts --live --real-fonts
node artifacts/sitecompare/compare-shots.mjs \
  artifacts/sitecompare/live38-fonts artifacts/sitecompare/pairs-fonts \
  artifacts/sitecompare/pixel-metrics-fonts.json
```

复测结果（`artifacts/sitecompare/live38-fonts/report.json`、`pairs-fonts/`、`pixel-metrics-fonts.json`）：

- 左侧文字、图片、背景、边框等元素均已正常同屏呈现；`cnblogs`、`baidu`、`sogou`、`h5test`、`ebtool` 等站点中文/英文排版可读，与右侧 WebView2 的版面对照具备直接可比性。
- 37/38 完成渲染（仅 `bilibili` 因 `Tracked allocation budget of 805306368 bytes exceeded` 失败）；该次运行包含设计团队在二轮报告之后提交/未提交的进一步修复（如导航、CSS 变量、调用栈、脚本预算等），因此站点通过数高于第 2 节快照。
- 37 个可对照站点平均 `changedRatio = 0.620`、`meanChannelError = 79.63`、`layoutError = 77.91`（上一版 32 站为 0.630 / 85.83 / 84.55）；`sogou` 降至 0.048 / 2.86，`baidu` 0.067 / 14.08，`cnblogs` 0.279 / 20.38，`ebtool` 0.325 / 32.10，`arc` 0.348 / 85.53。剩余差异主要来自脚本未完成的动态内容、图片缺失与视觉样式，而非文字占位字形。
# 历史快照说明

> 本文件记录的是 2026-12-25 修复前的二轮截图快照。当前代码已经接入 `NavigationRequested`、默认惰性导航与显式可信导航文档替换、外链/内联模块图、`performance` 传统 timing、Storage、`Document.hasFocus()`、`HTMLScriptElement`、XHR `withCredentials`、有界 WOFF1、CSS 复杂度/变量/float 安全降级和 import maps。文件中的 32/38 统计、旧预算错误和“宿主缺口”描述不能作为当前修复结果。最终全量网站复测会在所有修复收尾后统一执行。

