# SiteCompare 与 conformance.html 第五轮复测报告（ShoneHtm vs WebView2）

## 0. 快照与口径

- 代码快照：`HEAD d4c5bb5` + 工作区未提交改动（10 个文件，+63/−19；含 CSS `zoom`、`DOMStringList/ancestorOrigins`、内嵌文档/样式链接与布局边界修正）。`dotnet build Html5View.slnx -c Release --no-restore` 通过（0 警告 0 错误）。
- 快照说明：本轮批量测试期间/结束后，仓库于 16:16 新增提交 `80e2623 Fix qq.com pages rendering bugs`（在相同 10 个文件基础上额外改动了 `LayoutTree.Fragments.cs` 的内联浮动/绝对定位包装处理）。本报告数据均来自提交前快照，`80e2623` 的额外改动未纳入本轮批量结果；`qq` 等受影响站点建议在下一轮或小范围补测中复核。
- SiteCompare 第五轮：`--live --real-fonts --dump-html`，输出 `artifacts/sitecompare/live38-r5/`，右侧仍沿用既有 WebView2 基线（`webview38/` 等）。批量运行退出码 1（2 站失败，见 2.2/2.4）。
- HtmlDiff 第五轮：`conformance.html --real-fonts --full-page --settle-ms 1500 --report-id report`，输出 `artifacts/htmldiff/conformance-r5/`，右侧沿用 `artifacts/htmldiff/conformance-webview/` 基线。
- **口径修正（工具问题）**：四轮使用的 `artifacts/sitecompare/compare-shots.mjs` 将 1600×1125 的 WebView 基线直接按 1280×900、按 1280 行跨距送入 `metrics`，没有先缩放到 1280×900，导致基线行错位；该指标会随页面内容量/滚动位置漂移，并放大了“内容增多”站点的像素差。本轮同时保留旧口径（历史可比）并新增正确缩放口径 `artifacts/sitecompare/metrics-corrected.mjs` 生成 `pixel-metrics-r{3,4,5}-corrected.json`；**结论以修正口径为主**。
- 说明：本轮仍未重采 WebView2 基线；`conformance.html` 的 1px 边框/画布在 DPR 1.25 基线下会吸附为 0.8 CSS px，相关 0.4px 差值属基线/环境噪声，下文单独标注。

## 1. 结论摘要

- **SiteCompare**：批量 **36/38 渲染成功**（四轮 38/38），失败 2 站：`sohu`（必现，延迟脚本 `Source=null` 致 `ArgumentNullException`）、`jd`（批跑失败于 Shadow 样式表 1MiB 预算，单站重跑可渲染，属运行间波动）。另有 **17 站 / 26 条脚本错误**（四轮同口径 14 站 / 21 条）。
- **修正口径下真实站点渲染质量整体改善**：三轮均成功的 35 站共同集合 `changedRatio 0.5693→0.5425`、`meanChannelError 73.30→65.20`（五轮 vs 四轮）；四/五轮共同 36 站 `0.5667→0.5406`、`71.72→63.85`。旧口径会把 `changed 0.6624→0.6837` 误判为变差。
- **已确认修复**：
  - 动态插入 `<script>`：`hainan-tax` 由 35 节点/h=0/无错误 → **9342 节点/h=900/无错误**，修正口径 `0.779→0.043`（视觉接近基线）。
  - 高度发散：`qq` `43,528→6,766px`；`xiaohongshu` `2,563,333→1,148px`；`youku` `14,621→3,474px`。
  - 只读属性赋值错误：四轮的 `currentTarget`（jd）、`style`（csdn）不再出现；`csdn` 由错误页恢复到 **3184 节点/h=4034/无错误**（修正口径 `0.663→0.634`）。
  - 分配预算错误：`bilibili`、`gitee` 本轮均无 `Tracked allocation budget` 错误并渲染完成（3620/3175 节点）。
  - `Worker is not defined`、`IDBIndex is not defined` 消失；`bing-cn` 由 367 节点/有错 → **16710 节点/2914px/无错**；`weibo` 由 81 节点/16px/有错 → **3288 节点/3096px/无错**（`0.998→0.729`）；`fishbowl` `0.972→0.797`、`h5test` `0.282→0.159`、`arc` `0.453→0.312`。
- **SiteCompare 新/残留问题**：
  - P0：`sohu` 延迟脚本空源码崩溃；`jd` Shadow 样式表预算超限导致整页失败。
  - P1：`document.execCommand` 缺失（netease/ifeng iframe，5 条）；新 Web API 缺口（`Navigator`、Worker transfer、ServiceWorker、相对 URL、storage.queryUsageAndQuota）；预算/超时（pinduoduo/xiaohongshu 20M 指令预算、ctrip/juejin 512 调用栈、youku 5s 超时）；`iqiyi [risc]Promise is null` 仍存但页面已出内容，`amap` 弹“未开启 WebGL”遮罩。
  - `taobao`/`tmall`/`meituan` 节点涨到 1.0–1.2 万，像素差随内容加载量上升；属加载完成度差异而非单纯渲染退化。
- **conformance.html**：接近持平并在主要项上改善。页面高度 `11962→11894`（WebView 11871，差 +90→**+23**，report 的 `pageHeight` 差 +82→**+14**）；用例内 `changedRatio 0.0515→0.0513`、`err 5.36→5.29`；±1px 对齐后 `0.0510→0.0495`、`5.32→5.18`；900px 窗口口径 `0.0660→0.0595`、`6.21→5.63`。
- **conformance 确认修复**：`pre` 69.53→**63**；`font-mono` 23.18→**21**；`cjk-ruby` 31.5→**21**；`details-open` 50→**46**；`in-text` 22→**21.2**、`textarea` 54.93→**53.93**（基准53.8）、`button` 24.69→**23.64**（基准23.6）；`img.width/height` 语义全部与基准一致（image diffs **4→0**）；样式差异探针 **7→5**（属性差 8→7）。
- **conformance 残留问题**：多选 `select` 64×78 vs 60.79×79.2（高度行高与列表宽度公式）；`fieldset` +1.62（含 0.8px DPR 边框吸附，余约 0.82 来自 legend/行盒）；`d-inline` 18.48 vs 19.2（−0.72，已从 21 大幅收窄）；表单内联基线/行盒致各 case 仍 +0.8~2.9px；`img-broken` case +5.53、`c-css-float` case −3.8 未变；`canvas` 320×80 vs 321.6×81.6；`aspect-ratio` 序列化 `1.777778 / 1` vs `16 / 9`。
- **口径噪声**：四轮 `排版` 4 个用例（align/ellipsis/wrap/spacing）在五轮名义指标回退，经 ±1px 垂直平移验证均为用例裁剪切相/subpixel 偏移造成（如 ellipsis `0.0573→best 0.0247`、align `0.0792→0.0621` 回到四轮值），非渲染回归。

## 2. SiteCompare 第五轮复测（38 站）

### 2.1 通过率与总体指标

| 指标 | 三轮（live38-r3） | 四轮（live38-r4） | 五轮（live38-r5） |
| --- | --- | --- | --- |
| 渲染成功 | 37/38 | 38/38 | **36/38** |
| 失败站 | juejin | 无 | **sohu、jd**（jd 单站重跑成功） |
| 含脚本错误站点 / 条目 | 20 / 45 | 14 / 21（四轮报告记 20） | **17 / 26** |
| 旧口径（全部成功站） changed / err | 0.6222 / 78.26 | 0.6480 / 78.35 | 0.6837 / 76.96 |
| 修正口径（全部成功站） changed / err | 0.5656 / 73.47 | 0.5571 / 70.18 | **0.5406 / 63.85** |
| 修正口径·三轮共同 35 站 changed / err | 0.5751 / 75.17 | 0.5693 / 73.30 | **0.5425 / 65.20** |
| 修正口径·四/五轮共同 36 站 changed / err | — | 0.5667 / 71.72 | **0.5406 / 63.85** |

修正口径下 36 个共同站点：`changed` 改善 15 站、恶化 11 站、基本持平 10 站（阈值 ±0.005）。节点数增加 15% 以上的站点有 16 个，减少 15% 以上的仅 2 个，说明大量站点从“只渲染骨架/报错中止”变为“继续执行并加载更多内容”。

### 2.2 站点级变化

明显改善/修复（修正口径 changed）：

| 站点 | 四轮 | 五轮 | 判定 |
| --- | --- | --- | --- |
| `hainan-tax` | nodes 35，h=0，0.779 / 98.61 | **nodes 9342，h=900，0.043 / 3.21，无错误** | 动态插入 `<script>` 修复生效，首屏完整 |
| `csdn` | nodes 3072，h=900，`style` 只读赋值错误，0.663 | **nodes 3184，h=4034，无错误，0.634** | 只读赋值错误消除，恢复正常内容流 |
| `bilibili` | nodes 3124，h=4959，768MiB 分配预算错误，0.665 | **nodes 3620，h=4816，无错误，0.624** | 分配预算错误本轮未复现 |
| `gitee` | nodes 2981，h=900，768MiB 分配预算错误，0.859 | **nodes 3175，h=900，无错误，0.859** | 分配预算错误未复现 |
| `bing-cn` | nodes 367，h=900，2 条错误，0.940 | **nodes 16710，h=2914，无错误，0.890** | `controller`/`Feedback` 错误消失，完整渲染 |
| `weibo` | nodes 81，h=16，2 条错误，0.998 | **nodes 3288，h=3096，无错误，0.729** | 从极简壳页恢复正常信息流 |
| `qq` | nodes 2546，h=43528，无错误，0.953 | **nodes 5823，h=6766，新增 Promise 错误，0.879** | 高度发散修复，视觉接近基线；仍有 `undefined is not a function` |
| `xiaohongshu` | nodes 1864，h=2563333，0.962 | nodes 1948，**h=1148**，新增 20M 指令预算错误，0.986 / 156.12（err 降） | 高度发散修复；脚本预算截断，登录弹窗未出现，左为占位卡片 |
| `youku` | nodes 2506，h=14621，无错误，0.969 / 109.94 | nodes 2455，**h=3474**，3 条新错误，0.978 / 76.65（err 降） | 高度回落，但 URL/预算/超时错误中断后续渲染 |
| `fishbowl` | 0.972 / 143.51 | **0.797 / 131.47**，无错误 | 明显改善 |
| `h5test` | nodes 267，h=1762，0.282 / 22.51 | **nodes 5131，h=6392，0.159 / 15.68** | 完整渲染 |
| `arc` | nodes 2266，0.453 / 74.77 | **nodes 2272，0.312 / 68.79** | 改善 |
| `ifeng` | nodes 3781，h=808，0.443 | nodes 4722，h=9178，新增 execCommand 错误，0.366 / 45.80 | 内容加载增多、误差下降，但 iframe 脚本报错 |
| `iqiyi` | nodes 6982，h=900，画面均匀深色，0.557 / 45.10 | nodes 2908，h=900，**画面出现真实首页与弹窗**，0.626 / 46.96 | 视觉大幅改善，但 `[risc]Promise is null` 与 CSS chunk 加载失败仍在 |
| `sina` | nodes 7450，h=6439，无错误，0.299 | nodes 10054，h=7199，3 条新错误，0.271 / 37.35 | 内容更多、误差降；新暴露全局变量与 timer 语义错误 |
| `zhihu` | nodes 496，h=919，无错误，0.438 / 29.30 | nodes 969，h=1200，`Worker transfer unavailable`，0.446 / 30.24 | 登录页视觉基本一致；新增 Worker transfer 错误 |
| `pinduoduo` | nodes 326，h=4547，fetch 20M 预算，0.676 / 55.82 | nodes 326，h=4134，fetch 20M 预算（带 #4326 上下文），0.238 / 13.53 | 首屏头部布局已接近基线，但脚本仍被预算截断 |
| `baidu` | nodes 1205，h=900，`__page_moduleDone` 错误，0.062 | nodes 1266，h=900，`Navigator is not defined`，0.059 | 模块宿主错误消失，换成全局 `Navigator` 缺口 |

明显回退/失败/波动：

| 站点 | 四轮 | 五轮 | 原因 |
| --- | --- | --- | --- |
| `sohu` | nodes 2690，h=7326，1 条 `value` 错误 | **failed**，`ArgumentNullException(source)`，req=0 | 延迟脚本空源码进入执行；单站重跑必现，见 2.4 |
| `jd` | nodes 3499，h=2320，5 条 `currentTarget` 错误 | 批跑 **failed**：`Shadow stylesheet budget exceeded`；单站重跑 **rendered 10348 节点 / h=3125**，错误变为 `Expected a reference node` | Shadow 1MiB 预算/运行间页面差异；只读错误已不再出现 |
| `amap` | nodes 603，h=0，0.314 / 19.39 | nodes 1761，h=900，0.991 / 90.44 | 新增 `queryUsageAndQuota` 错误；页面弹出“当前浏览器未开启 WebGL”遮罩，地图未渲染（右侧正常地图） |
| `kuaishou` | nodes 1241，h=900，`Worker is not defined`，0.299 | nodes 1341，h=900，`Service worker registration is unavailable`，0.625 | 从 Workers 缺失变为 ServiceWorker 注册不可用，页面停在深色占位 |
| `taobao` | nodes 1086，h=2269，0.416 | nodes 12812，h=3005，0.482 | 内容加载量跃增；与右侧 WebView 动态内容不同步 |
| `tmall` | nodes 1036，h=2339，0.435 | nodes 11624，h=3029，0.504 | 同上 |
| `meituan` | nodes 1259，h=900，0.228 | nodes 1305，h=900，0.294 | 内容/布局差异增大，无 JS 错误 |
| `ctrip` | nodes 207，h=600，0.910 | nodes 231，h=900，新增 512 调用栈错误，0.910 | 仍为风控页，错误发生在风险脚本加载后 |
| `juejin` | nodes 1556，h=565，无错误，0.475 | nodes 810，h=565，新增 512 调用栈错误，0.474 | 与四轮高度一致，但新错误中断部分脚本 |
| `aliyun` | nodes 5422，h=11407，无错误，0.622 | nodes 6091，h=10577，新增 `reading 'bind'` Promise 错误，0.622 | fetch 链异常 |
| `gov` | nodes 1952，h=900，0.340 | nodes 1954，h=2477，`wd_paramtracker` 仍在，0.347 | 错误持续，内容高度变化 |

注：`toutiao` 仍为 50 节点/h=16，但 `IDBIndex is not defined` 本轮未复现；`dianping` 由 58 节点增至 2960，仍属引导/风控页。`ebtool` 仍报 `QRCode is not defined`（0.307→0.321），`sogou`/`12306`/`douban`/`juejin` 等基本持平。

### 2.3 脚本错误分布（17 站 / 26 条，按 `ScriptErrors` 以 ` | ` 分隔计）

| 错误 | 次数 | 站点 | 备注 |
| --- | --- | --- | --- |
| `document.execCommand is not callable at 7:301`（iframe） | 5 | netease、ifeng | 新增；缺失 API |
| `Execution exceeded the instruction budget of 20000000` | 2 | pinduoduo(fetch #4326)、xiaohongshu(async script) | pinduoduo 持续；xiaohongshu 新增 |
| `Maximum call stack depth (512) exceeded` | 2 | ctrip、juejin | 新增 |
| `Unhandled Promise rejection: TypeError: Cannot read properties of undefined (reading 'queryUsageAndQuota' / 'bind')` | 2 | amap、aliyun | 新增；storage/绑定 API 缺口或 Promise 行为 |
| `NotSupportedError: Worker transfer unavailable` | 2 | zhihu | 新增；替代原 `Worker is not defined` |
| `Only absolute HTTP(S) URLs are supported` | 1 | youku | 新增；相对 URL/Request 构造 |
| `Execution exceeded its timeout of 00:00:05`（frame timer） | 1 | youku | 新增 |
| `Service worker registration is unavailable` | 1 | kuaishou | 替代 `Worker is not defined` |
| `ReferenceError: Navigator is not defined` | 1 | baidu | 替代 `__page_moduleDone` |
| `Unhandled Promise rejection: [risc]Promise is null` + `Loading CSS chunk 7274 failed` | 2 | iqiyi | 持续（视觉已改善） |
| `Unhandled Promise rejection: TypeError: undefined is not a function` | 1 | qq | 新增（高度修复后脚本继续执行） |
| `ReferenceError: collegelist / sinaSSOController / TypeError: Expected a timer callback` | 3 | sina | 新增 |
| `ReferenceError: QRCode is not defined` | 1 | ebtool | 持续 |
| `ReferenceError: wd_paramtracker is not defined` | 1 | gov | 持续 |
| `ReferenceError: CashierUniversal is not defined` | 1 | youku | 新增 |
| 单站复跑：`TypeError: Expected a reference node` | 1 | jd | 单站重跑新增 |

错误站点由 14 升至 17，并非既有错误恶化，而是 `hainan-tax`/`csdn`/`bilibili`/`gitee`/`bing-cn`/`weibo`/`toutiao`/`jd` 的旧错误消失后，更多页面执行到更深的脚本层（sina/netease/ifeng/zhihu/youku/amap/aliyun/juejin 等）新暴露了 API 与预算错误。

### 2.4 异常站点根因定位

| 站点 | 现象 | 诊断证据 | 根因/入口 |
| --- | --- | --- | --- |
| `sohu` | 批跑与单站重跑均 failed，req=0，无输出 | 批跑/单跑栈一致：`PageScript.Evaluate` line 358 `ArgumentNullException(source)` ← `HtmlDocument.EvaluateParserScript` line 184 ← `DrainDeferredScripts` line 385；`diag-r5-sohu/sohu.html` 含 `<script src="data:text/javascript..."> defer` 与大量 defer 脚本 | `DrainDeferredScripts` 中排队脚本的 `Source` 为 null 仍进入执行（第 362 行只跳过 `Source==null && !ResponseBytes.HasValue` 的分支），未对空源码做保护；可疑触发源为非 HTTP(S)（`data:`）延迟脚本/完成状态被清空。应在执行前判空、按失败脚本触发 error 事件并继续后续脚本 |
| `jd` | 批跑 failed `Shadow stylesheet budget exceeded`（nodes/req 均为空）；单站重跑 rendered 10348 节点 h=3125，错误 `Expected a reference node` | 批跑栈：`DomTree.ShadowStyles` `DomTree.Shadow.cs:70` ← `LayoutTree.ShadowCascade` ← `Resolve` ← `Ensure`；`diag-r5-jd/report.json` | Shadow root 内 `<style>` 文本累计超过 1MiB 时直接抛异常中断整帧渲染。应改为可截断/丢弃超限样式并上报诊断，而非让布局/渲染抛出致命异常；同时说明站点内容/A-B 版本存在运行间差异（req 0 vs 607） |
| `amap` | h 由 0 恢复 900，但修正口径 `0.314→0.991`，左侧整屏灰底+“当前浏览器未开启WebGL”弹窗，右侧正常地图 | `pairs-r5/amap.png`；错误 `fireyejs.js ... reading 'queryUsageAndQuota'` | ① 页面渲染已非空白，但 WebGL 能力判定失败导致遮罩覆盖；② `navigator.storage.queryUsageAndQuota` 等 Storage API 缺失导致监控脚本 Promise 拒绝。需补 WebGL 能力/降级或明确不阻塞地图加载；补 Storage 接口 |
| `kuaishou` | 1440px 级深色占位，右侧有视频卡片；新错误 `Service worker registration is unavailable` | `pairs-r5/kuaishou.png`、`live38-r5/report.json` | `Worker` 从 undefined 变为可用后进入 ServiceWorker 注册路径；注册/容器不可用被包装为未处理 Promise 拒绝并中断后续初始化，需要可用性探测与降级 |
| `zhihu` | 登录页外观接近基线，但报 `Worker transfer unavailable`（2 条） | `pairs-r5/zhihu.png`、`script: NotSupportedError: Worker transfer unavailable`（`PostMessage`） | Worker `postMessage` 的 transfer 参数不支持的异常未按规范降级/拷贝，导致 SDK 初始化中断；补齐结构化克隆/transfer 语义或捕获后降级 |
| `youku` | h 14621→3474，错误 3 条 | `Only absolute HTTP(S) URLs are supported`（URL 构造/相对地址）、`CashierUniversal is not defined`、`Execution exceeded its timeout of 00:00:05` | ① 脚本使用相对 URL 构造或 `new URL(relative)`/Request，当前 URL 解析要求绝对 HTTP(S)；② 5s 脚本超时中断后续脚本。应按页面 base 解析相对 URL，并给出可定位超时上下文 |
| `iqiyi` | 画面从均匀深色变为真实首页（含占位图/弹窗），但 `[risc]Promise is null` 与 `Loading CSS chunk 7274 failed` 仍在 | `pairs-r5/iqiyi.png`、`live38-r5/report.json` | `[risc]` SDK 的 Promise polyfill/空引用问题仍在；另样式 chunk 请求失败导致视觉缺图，需要排查 CSS 动态加载失败（404/超时）与 Promise 拒绝链 |
| `xiaohongshu` | 高度由 2.56M 降至 1148，但报 20M 指令预算；左侧为模糊占位卡片、右侧有登录弹窗 | `pairs-r5/xiaohongshu.png`、`fetch`/async script 错误 `Execution exceeded the instruction budget of 20000000` | 高度发散已修；脚本在单个任务中触发 20M 指令预算，后续渲染/弹窗被截断。需定位热点（首屏注入/加密脚本）并优化或分段执行 |
| `pinduoduo` | 顶部布局与基线接近（修正口径 0.238），但脚本仍在 fetch 回调耗尽 20M 指令 | `fetch response #4326 (... turnBytes=10046568, executions=52)` | 单次 fetch 响应处理执行 1005 万字节/52 次执行后触发 20M 指令上限；需定位 fetch 包装或站点回调死循环/大字符串处理 |
| `baidu` | 首页布局基本正常，但 `Navigator is not defined` | `timer: Unhandled Promise rejection: ReferenceError: Navigator is not defined` | 四轮模块宿主错误已解耦；新暴露 `Navigator` 全局构造器缺失（或 `navigator` 相关类未定义），补 `Navigator`/`navigator.userAgentData` 等兼容属性 |
| `netease`、`ifeng`、`ctrip`、`juejin`、`sina`、`aliyun` | 多个站点内容加载更多后新增错误 | 见 2.3 | 共同特征：缺失 DOM API（`document.execCommand`）、单个任务指令/调用栈超限、相对 URL/Worker 等新 Web API；应优先补齐高频 API，并为预算/递归/超时提供非致命降级与诊断 |

## 3. HtmlDiff 第五轮复测（conformance.html，70 用例）

### 3.1 总览

| 口径 | 三轮 | 四轮 | 五轮 |
| --- | --- | --- | --- |
| 用例内 changed / err（70 用例） | — | 0.0515 / 5.36 | **0.0513 / 5.29** |
| ±1px 垂直对齐后 changed / err | — | 0.0510 / 5.32 | **0.0495 / 5.18** |
| 既有 900px 窗口 changed / err | 0.0660 / 6.13 | 0.0660 / 6.21 | **0.0595 / 5.63** |
| 页面高度（report `pageHeight` / 截图高 / 内容高） | — | 11953 / 11962 / 11961.24 | **11885 / 11894 / 11893.14** |
| WebView2 基线页面高 | 11871 | 11871 | 11871 |
| 样式不一致探针（属性数） | 9/141 | 7 / 8 | **5 / 7** |
| 计算样式缺失探针 | 0 | 0 | 0 |
| 图片语义差异（image diffs） | — | 4 | **0** |
| 独立几何残差（排除 DPR/canvas） | — | pre/details/fieldset/ruby/d-inline 等 | **select-multi、fieldset、d-inline**（及表单行盒） |

分类指标（用例内裁剪，`changed / meanChannelError`；五轮另列 ±1px 对齐）：

| 分类 | 用例数 | 四轮 | 五轮 | 五轮对齐 |
| --- | --- | --- | --- | --- |
| 文档 | 10 | 0.0342 / 3.05 | 0.0333 / 2.80 | 0.0319 / 2.73 |
| 表单 | 8 | 0.0504 / 4.17 | 0.0500 / 3.87 | 0.0491 / 3.81 |
| 排版 | 10 | 0.0503 / 4.52 | 0.0534 / 4.65 | **0.0449 / 4.12** |
| CSS | 17 | 0.0383 / 2.55 | 0.0364 / 2.48 | 0.0351 / 2.40 |
| SVG | 11 | 0.0621 / 8.41 | 0.0621 / 8.41 | 0.0621 / 8.41 |
| 图片 | 3 | 0.0731 / 10.37 | 0.0724 / 10.30 | 0.0724 / 10.30 |
| Canvas | 5 | 0.0764 / 9.08 | 0.0764 / 9.08 | 0.0764 / 9.08 |
| 动态 | 6 | 0.0710 / 8.97 | 0.0710 / 8.97 | 0.0710 / 8.97 |
| **总计** | 70 | 0.0515 / 5.36 | **0.0513 / 5.29** | **0.0495 / 5.18** |

注：`排版` 四轮五轮名义差异来自用例 `rect.y` 小数相位变化（1px 裁剪窗口截到不同亚像素行）；±1px 平移后 `c-type-align 0.0621`、`c-type-ellipsis 0.0247`、`c-type-wrap 0.0441`、`c-type-spacing 0.0463` 均优于或等于四轮。后续工具应以子像素对齐或背景定位裁剪，避免把相位噪声计为回归。

### 3.2 本轮确认修复

| 项目 | 四轮 | 五轮 | 证据 |
| --- | --- | --- | --- |
| 等宽/衬线字体行盒 | `pre` 69.53（+6.53）、`font-mono` 23.18（+2.18）、`font-serif` 21.22（+0.22） | **`pre` 63、`font-mono` 21、`font-serif` 21（全部 dh=0）** | `report-diff.json`；`c-html-block` 用例内 `0.0504→0.0453`（err 4.66→3.58） |
| `<ruby>` 行盒回归 | `cjk-ruby` 31.5（+10.5），后续用例整体下移 12.5px | **`cjk-ruby` 21（dh=0）** | `report.element.json`；`c-type-cjk` 用例高 142→131.5 |
| `details` 底外边距折叠 | `details-open` 50（+4） | **46（dh=0）** | `c-html-details` h 148.5；dh 0.2 |
| 表单控件 UA 尺寸 | `in-text` 22（+0.8）、`textarea` 54.93（+1.13）、`button` 24.69（+1.09） | **`in-text` 21.2（dh=0）、`textarea` 53.93（vs 53.8）、`button` 23.64（vs 23.6）** | 样式差异探针中三者移除；`c-form-text` `0.0534→0.0444`、`c-form-range` `0.0590→0.0461`、`c-form-fieldset` `0.0768→0.0678` |
| `img.width/height` 语义 | `fit-*` 96×64 vs 94×62；`img-broken` 141×23 vs 139×21（4 处差异） | **`fit-*` 94×62、`img-broken` 139×21，image diffs=0** | `report-diff.json.images` |
| 行内盒矩形 | `d-inline` 21 vs 19.2（+1.8） | **18.48 vs 19.2（−0.72，大幅收窄但未精确）** | `report.element.json` |
| `flex-column` 对齐序列化差异 | `flex-start` vs `flow-start` | 不再报差异 | `report-diff.json` |
| `flex/grid/display/background/shadow/border` 等 CSS | 四轮已显著改善 | 继续小幅改善：CSS 用例内 `0.0383→0.0364`（err 2.55→2.48）；`c-html-anchor 0.0387→0.0274`、`c-css-shadow 0.0425→0.0311`、`c-type-decor 0.0529→0.0399` | `case-inmetrics-r5.json` |

页面高度差 +14（report 口径）分解：`pre`、字体回落、`ruby`、`details`、表单控件等四轮主要偏差已修复，偏差由 +82 收窄；当前主要剩 `canvas` 5 个各 +1.47（合计 +7.35，见 3.4）、`c-img-broken` +5.53、`c-form-select` +2.93、`fieldset` +1.82、`form-range` +1.53、`form-text` +0.81，抵消 `c-css-float` −3.8 及若干 −0.39；其余各 section 多 +0.13~0.2px 为 DPR 边框吸附与舍入。

### 3.3 残留样式差异（5 探针 / 7 属性）

| 探针（用例） | 属性 | ShoneHtm | WebView2 | 判定 |
| --- | --- | --- | --- | --- |
| `select-multi`（c-form-select） | `height` / `width` | `78px` / `64px` | `79.2px` / `60.7875px` | 真实差异：行高与列表宽度公式（见 3.4） |
| `b-solid`（c-css-border） | `border-top-width` | 3px | 2.4px | DPR 1.25 吸附（3×0.8），非缺陷 |
| `outline`（c-css-shadow） | `outline-width` | 3px | 2.4px | DPR 1.25 吸附 |
| `aspect`（c-css-aspect） | `aspect-ratio` | `1.777778 / 1` | `16 / 9` | 序列化格式差异，计算几何一致（160×90），低优先级 |
| `canvas-shapes`（c-canvas-shapes） | `width` / `height` | 320px / 80px | 321.6px / 81.6px | 替换元素 `width/height` 属性内容盒 + 边框外扩；当前 Shone 将 320×80 作为含边框盒（内容 318.4×78.4），需核对 replaced 元素 intrinsic 内容尺寸（见 3.4） |

### 3.4 残留几何/API 差异

| 项目 | 现象（Shone vs WebView） | 根因/入口 | 建议与验收 |
| --- | --- | --- | --- |
| `c-form-select` 多选列表 | `select-multi` 64×78 vs 60.79×79.2（dw +3.21，dh −1.2）；case 高 `193.43 vs 190.5`（+2.93） | `LayoutTree.Controls.cs:127` `SelectRowHeight=max(LineHeight+3, FontSize×1.425)` 得每行 19.5（基准 19.8）；第 163 行列表宽度 `longest + 6 + ScrollBarWidth(16)` 比基准宽 3.2px。多选控件高度偏小但所在行盒/底部占位偏大（inline baseline 降部多留约 4.1px） | 将 `SelectRowHeight` 校准到 19.8/行（或按 Chromium 行高公式）并校准列表水平 chrome；列表内联基线按 bottom margin edge，不叠加额外行下降。验收 `select-multi` 宽高误差 ≤0.3px、case 高 190.5±0.5 |
| `fieldset` legend/边框 | `fieldset` 92.67 vs 91.05（+1.62）；`border-top-width` 2 vs 1.6；`padding-top` 4.9 一致 | 边框 DPR 差约 0.8px（上下各 0.4）；其余约 0.82px 来自 legend 行盒/占位（子控件高度已匹配） | 统一 DPR 边框口径后拆分 legend 占位；验收 91.05±0.3（或 DPR 1 基线），先保证 legend 下沿与内容间距一致 |
| `d-inline` 行内盒高度 | 18.48 vs 19.2（−0.72，已由 21 收窄） | 字体内容盒（ascent+descent）高度仍未精确，`LayoutTree` inline rect 取行盒/字体度量混合 | 对非替换 inline 直接使用字体 ascent+descent（14px 系统字体 19.2）；验收 d-inline = 19.2±0.2 |
| `c-form-range` / 文本/按钮/杂项行盒 | `in-range` 129×16 尺寸匹配，但 dx −2、相对 case 顶 y −1.92；case 高 +1.53（form-text +0.81、button +0.24、form-misc −0.39） | `range` 缺少浏览器默认 2px 水平 margin；range/listbox 的内联基线（baseline）与行盒高度仍与 Chromium 有差 | 给 `input[type=range]` 默认水平 margin 2px；校准 inline replaced 控件的基线位置与行盒贡献（按控件类型分解）。验收 form-range case 高差 ≤0.5px、dx=0 |
| `c-img-broken` 行盒/case | 探针 140.96×23 vs 140.57×22.6（+0.39/+0.4）；case 高 `105.43 vs 99.9`（+5.53，未变） | 破图 alt 文本行高/内联图片基线及末尾 margin/line box 仍有累计差；`img-broken-nosize` 位置相对首图下移 +1.2px | 检查 broken image 作为 inline replaced 的 alt 行盒、vertical-align baseline；验收 case 高 99.9±0.5 |
| `c-css-float` case 容器 | 探针 `float-wrap` 91×1240 完全一致，但 case 高 166.5 vs 170.3（−3.8） | 差在 case/stage 容器底边或最后一个 p 的 margin 折叠，不影响 float 内容盒 | 低优先级；核对 `float-wrap` 所在 stage 末子外边距折叠/容器底 padding |
| Canvas 盒尺寸（5 个） | 320×80 vs 321.6×81.6（2×0.8px 边框） | `canvas` 的 `width/height` 属性应为内容尺寸，边框外扩；当前 Shone 将总框定为 320×80，内容少 1.6px；同时相对基线偏移、case 高 +1.47 | 按 replaced 元素 intrinsic content box + border 计算（或明确 `box-sizing` 对属性映射的语义）；在 DPR 1 基线复测 322×82（总框），消除 5×1.47 页面高度差 |
| Canvas 绘制残差 | 5 个 canvas 仍 lit 数不同：`text 1574 vs 2031`（差最大）、`shapes 9074 vs 9036`、`transform 7268 vs 7250`；gradient/composite 采样仅 1 个通道差 1 | 文本字体度量/抗锯齿与描边栅格化差异；无 error | 若要追像素级，优先 `canvas text` 字体基线/字形回退；其余可接受 |
| DPR 1.25 噪声项 | `hr`/`table`/`semantic`/`ellipsis` 等 +0.4；边框 3 vs 2.4、1 vs 0.8 | 基线在 DPR 1.25 下将 1 CSS px 吸附为 0.8 CSS px，Shone 使用 1px | 建议重采 WebView 于 DPR=1 作为主基线，或在报告中排除该类 0.4px 项 |

## 4. 根因分类归纳与改进意见

### 4.1 SiteCompare（真实站点）

| 类别 | 问题 | 影响 | 建议（优先级） |
| --- | --- | --- | --- |
| 脚本执行致命错误 | `sohu` 延迟脚本 `Source=null` → `ArgumentNullException`；`jd` Shadow 样式表 1MiB 预算超限抛异常 | 整页无法输出（req=0 / nodes 空） | **P0**：`DrainDeferredScripts`/`EvaluateParserScript` 判空并跳过、上报脚本错误而非抛出；`ShadowStyles` 超限截断/降级不抛致命异常；列表化空源码、`data:` 延迟脚本、超限 shadow 为回归用例。验收 sohu 可渲染（即使部分脚本失败），jd 不因预算整页失败 |
| Shadow/样式预算 | JD 单页 shadow `<style>` 文本累计超 1MiB | 页面随机/版本性失败（运行间波动） | **P0/P1**：分离“安全上限”与“可用预算”，按 shadow root 限额并记录触发 root/节点/字节，超限时保留已解析样式 |
| DOM API 缺口 | `document.execCommand`（netease/ifeng 5 条）；`Navigator`（baidu）；`navigator.storage.queryUsageAndQuota`（amap）；`URL` 相对解析/`Request`（youku）；`Worker.postMessage transfer`（zhihu）；ServiceWorker 注册（kuaishou） | iframe/应用初始化中断、地图遮罩、监听报错 | **P1**：优先补 `document.execCommand` 兼容桩、`Navigator` 全局、Storage 估算 API；URL 构造支持相对地址与 base；Worker/ServiceWorker 做能力探测并把不支持场景降级为可用状态，不抛未处理拒绝。补齐后复测对应站点 |
| 预算/超时/递归 | `pinduoduo`(fetch) 与 `xiaohongshu`(async script) 20M 指令；`ctrip`/`juejin` 512 调用栈；`youku` 5s timer 超时 | 首屏内容被截断或整段脚本中断 | **P1**：记录触发脚本/URL/字节/调用栈（pinduoduo 新上下文已有效）；区分站点死循环与引擎包装分配；为合法长任务优化热点或按任务分段让出；栈深度/超时错误应可恢复且后续脚本继续执行 |
| Promise/模块事件 | `iqiyi [risc]Promise is null` 持续（但页面已出现内容）；`iqiyi` CSS chunk 加载失败；`qq`/`sina`/`aliyun` unhandled rejection | 个别模块/样式缺失、图片占位 | **P1**：保留原始错误与来源；对齐 Promise/微任务语义及 polyfill；动态 CSS chunk 失败应向页面触发 `error` 事件并重试/降级；避免未处理拒绝淹没有效错误 |
| 能力差异（WebGL） | `amap` 显示“未开启 WebGL”遮罩，地图/交互不可用 | 地图类站点核心能力缺失 | **P1/P2**：明确 WebGL 支持策略与能力探测（不要误判阻塞主内容），给出降级地图/静态图方案；在报告中单列 WebGL 站点 |
| 加载完成度差异 | `taobao`/`tmall`/`meituan` 节点大量增加后像素差上升；`zhihu`/`xiaohongshu` 登录弹窗/占位卡片差异 | 像素指标混入内容异步加载差异 | **P2**：为每站记录资源完成/稳定条件（网络空闲+DOM 稳定+N 帧），必要时多次采样取中位；将“内容加载差异”和“布局/绘制差异”分列 |
| 运行间波动 | `jd` 批跑失败单跑成功；`amap` 之前 h=0/52/900 波动 | 单次样本误判 | **P2**：站点异常至少复跑 2 次并保留输出；报告标注波动；采样脚本记录请求数/帧数/最终 URL 与错误集合 |
| 风控/引导页 | `ctrip`/`dianping`/`toutiao` 仍为引导/风控页，脚本错误多来自风控脚本 | 指标参考价值有限 | **P2**：双侧确认风控/引导页时单列，不计入引擎缺陷统计 |

### 4.2 conformance.html（自包含一致性）

| 类别 | 问题 | 建议（优先级） |
| --- | --- | --- |
| 控件尺寸与内联基线 | 多选 `select` 64×78 vs 60.79×79.2；`fieldset` +1.62；`range` 缺 2px margin；表单 case 高 +0.8~2.9px | **P1**：校准 `SelectRowHeight`/列表宽度公式、listbox 基线、range 默认 margin、fieldset legend 占位；验收 select-multi 尺寸、form-range/form-select/fieldset case 高度误差 ≤0.5px（扣除 DPR） |
| 行内盒几何 | `d-inline` 18.48 vs 19.2（−0.72）；`img-broken` 探针 +0.4、case +5.53；`c-css-float` case −3.8 | **P1**：inline 非替换使用字体 ascent+descent；broken image alt 行盒与容器 margin 折叠核对 |
| Canvas/替换元素 | canvas `width/height` 属性含边框导致 320×80 vs 321.6×81.6，5 个 case 各 +1.47px | **P2**：canvas intrinsic 内容盒 + 边框外扩；DPR 1 基线复测；补充该场景回归用例 |
| 序列化/环境 | `aspect-ratio` 输出 `1.777778 / 1` vs `16 / 9`；DPR 1.25 边框 3 vs 2.4 | **P2**：同步 Chromium 新序列化格式；报告自动标注 DPR 1.25 吸附项 |
| 对照工具 | 1600×1125 基线未缩放、跨距错位使旧 SiteCompare 指标失真；conformance 用例裁剪受 1px/亚像素相位影响；WebView 基线未重采 | **P0（工具）**：修复 `compare-shots.mjs` 为先按 DPR 缩放至 1280×900 再比较（已提供 `metrics-corrected.mjs` 验证）；conformance 改用子像素对齐/内容背景定位或同时报告最佳 ±1px 对齐；Dpr=1 重采 WebView 基线 |

### 4.3 建议加入回归检查的最小页面

- `defer` + `data:text/javascript` 脚本、空/失败外部脚本与多个 defer 顺序执行：不得因 `Source=null` 抛致命异常，后续脚本继续执行。
- Shadow DOM 内多个 `<style>` 超过阈值：采取截断/降级并输出诊断，不中断布局（jd 型）。
- `document.execCommand` 存在且返回可预期值；`Navigator` 全局、`navigator.storage.queryUsageAndQuota`、相对 URL `new URL(relative, base)`/`new Request(relative)`、Worker `postMessage(msg, transfer)` 不支持时不抛未处理拒绝。
- 多个动态加载脚本/大响应 fetch：预算/超时/栈深超限时保留后续执行与错误上下文。
- 多选 `select` 尺寸与 listbox 行盒；`fieldset/legend`；`input[type=range]` 默认 margin；`canvas width/height` + border；`img-broken` 行盒。
- conformance 行内盒 `d-inline`、字体内容盒与基线（上述最小页可并入现有 `conformance.html`）。

## 5. 复现命令与证据路径

```sh
# 编译（HEAD d4c5bb5 + 工作区改动）
dotnet build Html5View.slnx -c Release --no-restore

# SiteCompare 第五轮（38 站，真实字体，导出 HTML；退出码 1 表示有失败站点）
dotnet run -c Release --no-build --project tools/Shone.Html5View.SiteCompare -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/live38-r5 --live --real-fonts --dump-html \
  > artifacts/sitecompare/live38-r5-run.log 2>&1

# 旧口径并排图/指标（历史可比，存在基线未缩放缺陷）
node artifacts/sitecompare/compare-shots.mjs \
  artifacts/sitecompare/live38-r5 artifacts/sitecompare/pairs-r5 \
  artifacts/sitecompare/pixel-metrics-r5.json

# 修正口径指标（r3/r4/r5 一并重算）
node artifacts/sitecompare/metrics-corrected.mjs

# HtmlDiff 第五轮
dotnet run -c Release --no-build --project tools/Shone.Html5View.HtmlDiff -- \
  --html tools/Shone.Html5View.HtmlDiff/conformance.html \
  --real-fonts --full-page --settle-ms 1500 --report-id report \
  --output artifacts/htmldiff/conformance-r5

node artifacts/htmldiff/compare-reports.mjs \
  artifacts/htmldiff/conformance-r5 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/conformance-r5/report-diff.json

node artifacts/htmldiff/compare-cases.mjs \
  artifacts/htmldiff/conformance-r5 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/cases-r5 artifacts/htmldiff/case-metrics-r5.json

node artifacts/htmldiff/inmetrics-r5.mjs
```

证据路径：

- SiteCompare：`artifacts/sitecompare/live38-r5/report.json`、`live38-r5-run.log`、`live38-r5/*.ppm|*.html`、`pairs-r5/*.png` 与 `sheet-*.png`、`pixel-metrics-r5.json`
- SiteCompare 修正口径：`pixel-metrics-r3/r4/r5-corrected.json`、`metrics-corrected.mjs`
- SiteCompare 单站复跑：`artifacts/sitecompare/diag-r5-sohu/`（report + sohu.html）、`diag-r5-jd/`（report + jd.ppm/html）与 `diag-r5-sohu.log`、`diag-r5-jd.log`
- HtmlDiff：`artifacts/htmldiff/conformance-r5/html5view.ppm`、`report.json`、`report.element.json`、`report-diff.json`、`cases-r5/*.png`、`case-metrics-r5.json`
- 对齐/用例内口径：`artifacts/htmldiff/case-inmetrics-r4.json`、`case-inmetrics-r5.json`、`case-inmetrics-r4-bestshift.json`、`case-inmetrics-r5-bestshift.json`
- 基线：`artifacts/sitecompare/webview38/`、`artifacts/htmldiff/conformance-webview/`、四轮 `live38-r4/`、`conformance-r4/`

## 6. 未验证项与口径限制

- WebView2 基线本轮仍未重采（沿用历史截图），真实站点与 WebView2 的页面内容/登录态/版本变化会混入像素差；conformance 的 DPR 1.25 基线使 1px 边框/画布产生系统性 0.4/1.6px 几何差。
- `jd` 批跑失败与单跑成功结果不同，页面/资源存在运行间波动；`sohu` 两次均失败。`taobao`/`tmall`/`meituan` 等动态站点加载完成度不一致，节点数和像素指标不能单独代表渲染质量。
- SiteCompare 修正口径的 `changed/err` 仍受截图时机、图片加载完成度、字体可用性影响；旧 `compare-shots.mjs` 结果仅保留作历史对照，不建议继续作为主指标。
- conformance 的 900px 窗口口径仍受后续用例整体位移影响；用例内名义指标也受 `rect.y` 小数相位/1px 裁剪影响，正式对比建议同时使用 ±1px 对齐指标（`case-inmetrics-r5-bestshift.json`）。
- `Canvas 文本`、`select` 多选、`fieldset/legend`、`img-broken`、`c-css-float` case 高度的精确根因仍需逐项源码级定位后复测；列表已给出证据与入口，未作为已修复项。
- 交互态、动画、滚动、音视频、登录态、WebGL/Service Worker 真实能力仍未覆盖。
