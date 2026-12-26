# SiteCompare 与 conformance.html 第四轮复测报告（ShoneHtm vs WebView2）

## 0. 快照与口径

- 代码快照：`HEAD 3828c1b`（含 `a7c1612`/`9e474b8`/`ad2943c`/`53928f2`/`3828c1b`）+ 工作区未提交改动（10 个文件 +207/−149，含 `CssCascade.*` 与新增 `CssCascade.Matching.cs`）。`dotnet build Html5View.slnx -c Release --no-restore` 通过（0 警告 0 错误）。
- SiteCompare 第四轮：`--live --real-fonts --dump-html`，左侧为真实系统字体的 ShoneHtm，右侧沿用 `artifacts/sitecompare/webview38/` 的 WebView2 基线。
- HtmlDiff 第四轮：`--html tools/Shone.Html5View.HtmlDiff/conformance.html --real-fonts --full-page --settle-ms 1500 --report-id report`，左侧整页 1280×11962（`contentHeight 11961.24`），右侧沿用 `artifacts/htmldiff/conformance-webview/` 基线。
- 说明：本次重跑 `WebViewProbe` 在对 `conformance.html`（file://）导航时返回 `Navigation timeout (12s)`，属本机采集环境问题，未重采 WebView2 基线；以下对比中的 WebView2 数据均来自既有基线文件。
- 基线：第三轮 `artifacts/sitecompare/live38-r3/`、`pixel-metrics-r3.json` 与 `artifacts/htmldiff/conformance-r3/`（报告见 `docs/SiteCompare与conformance第三轮复测报告.md`）。

## 1. 结论摘要

- **SiteCompare**：**38/38 全部 `rendered-live`**（三轮 37/38）。`juejin` 同址导航循环已修复（h=565、无脚本错误）；`arc` 由 h=0 恢复到 h=6377；`iqiyi` 由 52 节点恢复到 6982 节点；`zhihu` 由 h=19 恢复到 h=919；`charAt` 与 `$ is not defined` 两类错误全部消失。脚本错误站点由 20 站/45 条降至 **14 站/20 条**。
- **SiteCompare 新问题**：37 个共同可对照站点平均 `changedRatio 0.6222→0.6485`、`meanChannelError 78.26→79.94`，整体变差；主因是多个站点从“脚本中断/骨架”变为“渲染出更多内容”（`zhihu`、`cnblogs`、`qq`、`sohu`、`meituan`）以及 `csdn` 新增 `Cannot assign to read only property 'style'` 错误（0.342→0.696）。新暴露的问题集中在：**动态插入的 `<script>` 不执行**（`hainan-tax` 无报错空白）、**Promise/模块宿主回调异常**（`baidu` 的 `__page_moduleDone`、`iqiyi` 的 `[risc]Promise is null`）、**只读属性赋值抛错**（`jd`/`csdn`）、**高度发散**（`qq` 43,528px、`xiaohongshu` 2.56M px）与 **分配/指令预算**（`bilibili`/`gitee`/`pinduoduo`）。
- **HtmlDiff**：接近持平并存在真实改善。按既有 900px 窗口口径平均 `changedRatio 0.0660→0.0660`、`meanChannelError 6.13→6.21`；按用例自身高度裁剪（排除窗口内后续用例位移）为 **0.0527→0.0515、5.43→5.36**，其中 CSS 分类 **0.0440→0.0383**。
- **已确认修复**：`hr` UA 默认边框（`border-top-width` 0/0→1px/1.6px 口径一致）与 `float-wrap` 高度（99→91，dh 8→0）；CSS 分类 `background/display/position/var/shadow/border/flex/transform/box/z-index` 全面下降，以 `c-css-background 0.104→0.0726`、`c-css-display 0.1062→0.0779` 最显著。
- **新回归**：`<ruby>` 行盒高度 21→31.5（`cjk-ruby` +10.5px），使 `c-type-cjk` 窗口指标 0.0511→0.106 并令后续全部用例整体下移约 12.5px；根因在 `src/Shone.Html5.Core/LayoutTree.Ruby.cs:52-54` 把注音高度 `over` 计入行内盒高度。
- **残留差异根因**：`pre +6.53`/`font-mono +2.18` 同源（等宽字体混排 CJK 时每行在指定 `line-height` 上叠加 2.18px 回落字体度量）；表单控件默认高 +0.8~1.13px（原生控件默认行高与尺寸公式）；`details-open +4`（末子元素底外边距未折叠）；`d-inline` 21 vs 19.2（行内盒 rect 取行盒而非字体内容盒）；`img.width/height` 返回边框盒而非内容盒；`fieldset +4.42` 为控件高度与 legend 的复合偏差。

## 2. SiteCompare 第四轮复测（38 站）

### 2.1 通过率与总体指标

| 指标 | 第三轮（live38-r3） | 第四轮（live38-r4） |
| --- | --- | --- |
| 渲染成功 | 37/38 | **38/38** |
| 失败站 | juejin（导航循环） | 无 |
| 可对照像素指标 | 37 | 38（覆盖全部站点） |
| 含脚本错误站点 | 20 站 / 45 条 | **14 站 / 20 条** |
| 37 站共同均值 changed / err / layout | 0.6222 / 78.26 / 76.81 | 0.6485 / 79.94 / 79.12 |
| 38 站整体均值 changed / err / layout | —（juejin 失败） | 0.6480 / 78.35 / 77.48 |

注：37 站共同集合包含三轮失败、四轮恢复的 `juejin`；四轮像素均值上升主要来自 2.2 表中所列“内容增多”和 `csdn` 新错误，而非整体渲染质量下降。

### 2.2 站点级变化

明显改善/修复：

| 站点 | 三轮 | 四轮 | 原因判定 |
| --- | --- | --- | --- |
| `juejin` | failed（导航循环） | rendered，nodes 1556，h=565，无 JS 错误；0.632 / 19.37 | 同址导航循环已修复；左侧为骨架/占位（feed 未填充），右侧有内容卡片，剩余差异为动态内容加载时机 |
| `arc` | nodes 2199，h=0（body 仅 SCRIPT） | nodes 2266，h=6377，无 JS 错误；0.363 | 首屏脚本已能完成并挂载内容（像素略高于空白期的 0.342，属真实布局差异） |
| `iqiyi` | nodes 52，h=0，`Unsupported encoding` | nodes 6982，h=900；`Unsupported encoding` 消失；0.578 | UTF-8 解码已修复并加载完整资源（244 请求/14.3MB），但见 2.4 新错误 |
| `zhihu` | nodes 461，h=19，有构造器错误 | nodes 496，h=919，无 JS 错误；0.592→0.733 | 内容已挂载；像素差上升因左侧真实内容与右侧基线排版/内容不同 |
| `cnblogs` | nodes 2141，2 条 JS 错误 | nodes 2920，无 JS 错误；0.306→0.381 | 错误消除、渲染更多内容；像素差上升 |
| `qq` | nodes 774，h=6897，有 `charAt` | nodes 2546，h=43528，无 JS 错误；0.918→0.973 | 错误消除但高度爆炸到 43,528px（见 2.4） |
| `sohu` | nodes 1104，h=1714 | nodes 2690，h=7326；仍有 `value` 错误 | 渲染内容显著增多；像素 0.509→0.504（误差 57.59→64.13） |
| `fishbowl` | 0.993 / 203.77（`$` 等错误） | 0.975 / 151.44，无 JS 错误 | 明显改善 |
| `xiaohongshu` | 0.973 / 196.69，`charAt` | 0.962 / 191.99，无 JS 错误，h 仍 2.56M | 错误消除、误差略降；高度发散未解 |
| `pinduoduo` | 无错误 | 新增 `fetch: Execution exceeded the instruction budget of 20000000`；h 2489→4547 | 新触发 `fetch` 路径的 2000 万指令预算 |

明显回退/恶化：

| 站点 | 三轮 | 四轮 | 直接原因 |
| --- | --- | --- | --- |
| `csdn` | 0.342 / 40.38 | **0.696 / 91.68** | 新增 `TypeError: Cannot assign to read only property 'style' of object`，节点 2879→3072 |
| `zhihu` | 0.592 / 40.71 | 0.733 / 54.06 | 内容由近空白变为正常挂载（h 19→919），与右侧基线差异扩大 |
| `meituan` | 0.561 / 29.97 | 0.660 / 75.63 | 节点 1077→1259，无 JS 错误；内容/布局差异增大（待拆分） |
| `kuaishou` | 0.782 / 54.94 | 0.873 / 48.41 | 新增 `ReferenceError: Worker is not defined`（未处理 Promise 拒绝），节点 340→1241 |
| `cnblogs` | 0.306 / 26.02 | 0.381 / 37.97 | 无 JS 错误后内容增多 |
| `bing-cn` | 0.927 / 98.21 | 0.987 / 89.79 | 仍有 `controller` 错误，节点 362→367 |
| `qq` | 0.918 / 141.93 | 0.973 / 175.89 | 无 JS 错误后页面高达 43,528px |
| `awaui` | 0.947 / 192.78 | 0.975 / 158.30 | h 900→4901，内容变化（误差反而下降） |
| `youku` | 0.942 / 111.03 | 0.966 / 110.30 | 节点 2342→2506，误差持平 |
| `jd` | 0.252 / 29.12 | 0.274 / 32.13 | 新增 `Cannot assign to read only property 'currentTarget'`（×5 帧） |
| `gitee` | 无错误 | 新增 768MiB 分配预算错误；h 900，节点 2981 | 新触达 `Tracked allocation budget` |
| `baidu` | 0.072 / 10.31 | 0.079 / 10.72 | 新增 `Unhandled Promise rejection: Error: Host function '__page_moduleDone' failed` |
| `bilibili` | 分配预算错误 | 仍为分配预算错误 | 未解 |
| `hainan-tax` | nodes 35，h=0 | nodes 35，h=0，无 JS 错误 | 动态脚本不执行（见 2.4） |
| `amap` | nodes 603，h=0 | nodes 603，h=0，无 JS 错误 | 高度/加载时序问题（见 2.4） |

### 2.3 脚本错误分布（14 站 / 20 条）

| 错误 | 次数 | 站点 | 与三轮对比 |
| --- | --- | --- | --- |
| `TypeError: Cannot assign to read only property 'currentTarget' of object` | 5 | jd | 新增 |
| `TypeError: Cannot assign to read only property 'style' of object` | 1 | csdn | 新增 |
| `Tracked allocation budget of 805306368 bytes exceeded` | 2 | bilibili、gitee | gitee 新增，bilibili 持续 |
| `Execution exceeded the instruction budget of 20000000`（fetch） | 1 | pinduoduo | 新增 |
| `Unhandled Promise rejection: Error: Host function '__page_moduleDone' failed` | 1 | baidu | 新增（原 `object.getAttribute is not a function` 已消失） |
| `Unhandled Promise rejection: [risc]Promise is null` + `127.0.0.1:16422 ... 504` | 2 | iqiyi | 替代原 `Unsupported encoding` |
| `Unhandled Promise rejection: ReferenceError: Worker is not defined` | 1 | kuaishou | 新增 |
| `ReferenceError: IDBIndex is not defined` | 1 | toutiao | 替代原 `charAt` |
| `ReferenceError: QRCode is not defined` | 1 | ebtool | 持续 |
| `ReferenceError: wd_paramtracker is not defined` / `toolbar is not defined` / `Feedback is not defined` | 3 | gov、bing-cn 等 | 持续/减少 |
| `TypeError: Cannot read properties of undefined (reading 'controller')` | 1 | bing-cn | 持续 |
| `TypeError: Cannot read properties of undefined (reading 'value')` | 1 | sohu | 持续 |
| `TypeError: undefined is not a function` | 1 | weibo | 持续（风控页） |

三轮的两大错误族已清零：`reading 'charAt'`（13→0）、`$ is not defined`（7→0），同时 `innerHTML`/`slice`/`getAttribute` 等零散错误也消失。新出现的错误几乎全部集中在 **DOM 属性写入语义**、**Promise/模块宿主回调** 与 **新 Web API 缺口（Worker/IDBIndex）**。

### 2.4 异常站点根因定位

| 站点 | 现象 | 诊断证据 | 根因/入口 |
| --- | --- | --- | --- |
| `hainan-tax` | 无 JS 错误，nodes 35，h=0（空白） | 单站 `--live --eval`：`window.STATIC_ENV_CONFIG` 存在；`document.scripts.length=4`；`document.body.innerHTML=2546`，其中 3 个 `<script src="/assets_res/js/*.js">` 已连接到 body；`performance.getEntriesByType('resource')` 为空；`req=8`，`/assets_res/js/*.js` 从未发起请求 | **动态插入的 `<script>` 不会执行。** 站点逻辑先在游离 `div` 中 `createElement('script')` + 设置 `src`，再把该 `div` 整体 `appendChild` 到 `body`。`src/Shone.Html5View/HtmlDocument.cs:362` 只在节点已连接时处理 `src` 属性变化；`src/Shone.Html5View/HtmlDocument.Scripts.cs` 的 `_scheduledScripts`/`_deferredScripts` 只来源解析器产出的 `DomTree.Scripts`。离线下设置 `src`、随后随祖先子树连接时没有任何 prepare/execute 路径。 |
| `iqiyi` | 节点 6982，h=900，首页截图整屏为均匀深色 `rgb(17,18,20)`，无内容 | `--eval`：`#root` 仅 2 个子节点；`div.app_AppPlayer__axZKa` 的 `innerHTML` 仅 77 字节；`elementFromPoint(640,450)` 命中 900px 高、无子节点、背景透明的 `div.app_App__K8HqS`；`html/body` 背景 `rgb(17,18,20)`；脚本错误为 `[risc]Promise is null` 与 `GET http://127.0.0.1:16422/get_client_id... 504` | 解码修复后资源已加载，但应用挂载失败：Promise 链/polyfill 抛出未处理拒绝，只留下播放器空壳与空容器；需排查 `[risc]` SDK 使用的 Promise 语义与 rejected Promise 行为（另见 504 风控请求的失败处理）。 |
| `baidu` | 新错误 `Host function '__page_moduleDone' failed` | 来自外链模块 `ms.bdstatic.com/se/pcindex/assets/index-Dtjp8SEh.js`；节点 833→1205 | 模块图完成回调 `__page_moduleDone` 的宿主函数执行失败；应把模块脚本异常与宿主回调失败解耦，避免包装成兜底的 `Unhandled Promise rejection` 丢失原始原因。 |
| `jd` / `csdn` | `Cannot assign to read only property 'currentTarget'`（jd，5 帧）/ `'style'`（csdn）；csdn 像素差 0.342→0.696 | csdn 节点 3072，h=900；jd 节点 1907→3499 | 站点脚本对 DOM/事件对象的只读访问器赋值。Chromium 下 `element.style = "..."` 会走 setter（相当于设置 `cssText`），`Event.currentTarget` 在非严格脚本中的赋值应静默失败；当前引擎直接抛 TypeError 中断脚本。入口：`src/Shone.Html5.Core/PageScript.Semantics.cs`/`PageScript.cs:720` 的事件/元素描述符未提供 `style` setter，且对只读属性赋值在非严格模式下未按 Web 语义忽略。 |
| `amap` | 批量运行 nodes 603，h=0，无错误；单站运行 h=52、nodes 605，`document.body.innerHTML=136416`，首个可见块 `div#search-map-slot` 900×1280，但 `document.body.getBoundingClientRect().height=0`、`scrollHeight=900` | `artifacts/sitecompare/diag-r4/amap-out/report.json` 与 `--eval` 结果 | ① 两次运行节点/错误差异大（先前诊断出现过 `object is not a constructor`），说明依赖外部脚本加载时序；② 高度度量不一致：可见块高 900、`scrollHeight=900`，但报告 `ContentHeight` 在批量运行取 0（单站 52），疑似 body 自身盒高为 0 时未用后代溢出/滚动高度兜底。 |
| `qq` | 节点 774→2546，h 6897→43528px（无 JS 错误） | `live38-r4/report.json` | 错误修复后脚本完成，页面高度暴涨到 4.35 万 px；与 `xiaohongshu` 2,563,333px 同属高度发散，需要定位被撑开的容器并评估高度上限/延迟布局。 |
| `xiaohongshu` | 高度 2,563,333px（三轮 2,570,594px） | 同上 | 未解；`charAt` 错误消除但高度不变。 |
| `gitee`/`bilibili` | 768MiB 跟踪分配预算 | 同上 | `gitee` 三轮无错误、四轮新触发；与 `bilibili` 一样在 `frame` 回调中耗尽预算。 |
| `pinduoduo` | `fetch: Execution exceeded the instruction budget of 20000000` | 同上 | `fetch` 路径中单次脚本执行超过 2000 万条指令；需定位是站点脚本死循环还是引擎 `fetch` 包装逻辑。 |
| `kuaishou`/`toutiao`/`weibo` | `Worker is not defined`（Promise 拒绝）/`IDBIndex is not defined`/`undefined is not a function`，仍停留风控/跳转页 | 同上 | Web API 缺口与风控页逻辑；补齐 `Worker`/`IDBIndex` 后再评估真实首页。 |
| `dianping`/`ctrip` | nodes 58/207，h=351/600，无错误 | 同上 | 与三轮一致，停留引导/风控页。 |

## 3. HtmlDiff 第四轮复测（conformance.html，70 用例）

### 3.1 总览

| 口径 | 第三轮 | 第四轮 |
| --- | --- | --- |
| 既有 900px 窗口 changed / err | 0.0660 / 6.13 | 0.0660 / 6.21 |
| 按用例自身高度裁剪 changed / err（新增对照） | 0.0527 / 5.43 | **0.0515 / 5.36** |
| 页面高度（Shone / WebView2） | 11939 / 11871（+68） | 11953 / 11871（**+82**） |
| 样式不一致探针 | 9/141 | **7/141** |
| 计算样式缺失探针 | 0 | 0 |
| 独立几何 `dh>1.2px` 探针 | 7（含 DPR 项） | 7（含 DPR 项） |

页面高度 +14px 可完整归因：`hr` UA 边框/外边距修复使 `c-html-block` +12，`float-wrap` 修复 −8，`ruby` 回归 +10.5，其余为舍入。第四轮 `c-html-block` 窗口差异 0.0417→0.0478（用例内 0.0374→0.0504）并非 `hr` 变差，而是 `pre` 比基准高 6.53px 导致 `hr` 横线画在比基准低约 6.5px 的位置；`pre` 修正后该用例会同步回落。

900px 窗口口径会受窗口内“后续用例整体位移”影响，第四轮 4 个排版用例的“回退”均由 `ruby` 下移引起，按用例自身高度裁剪后实际不变：

| 用例 | 窗口口径 三轮→四轮 | 用例内口径 三轮→四轮 |
| --- | --- | --- |
| `c-type-cjk` | 0.0511→0.1060 | 0.0437→0.0439 |
| `c-type-columns` | 0.0536→0.0864 | 0.0866→0.0866 |
| `c-type-transform` | 0.0555→0.0710 | 0.0385→0.0385 |
| `c-type-ellipsis` | 0.0549→0.0664 | 0.0415→0.0415 |
| `c-type-wrap` | 0.0495→0.0562 | 0.0499→0.0499 |

分类对比（用例内口径，括号为窗口口径）：

| 分类 | 用例数 | 三轮 changed / err | 四轮 changed / err |
| --- | --- | --- | --- |
| 文档 | 10 | 0.0329 (0.0454) / 4.02 | 0.0342 (0.0469) / 4.20 |
| 表单 | 8 | 0.0504 (0.0738) / 6.48 | 0.0504 (0.0740) / 6.51 |
| 排版 | 10 | 0.0503 (0.0555) / 4.52 | 0.0503 (0.0676) / 5.67 |
| CSS | 17 | 0.0440 (0.0629) / 4.86 | **0.0383 (0.0548)** / 4.40 |
| SVG | 11 | 0.0621 (0.0660) / 8.65 | 0.0621 (0.0660) / 8.65 |
| 图片 | 3 | 0.0731 (0.0745) / 9.03 | 0.0731 (0.0745) / 9.03 |
| Canvas | 5 | 0.0764 (0.0890) / 7.81 | 0.0764 (0.0890) / 7.81 |
| 动态 | 6 | 0.0710 (0.0932) / 7.98 | 0.0710 (0.0932) / 7.98 |

### 3.2 本轮确认修复

| 项目 | 三轮 | 四轮 | 证据 |
| --- | --- | --- | --- |
| `hr` UA 默认样式 | `border-top-width 0px`、`height 0px`（缺失） | 已有 `1px inset` 边框与上下 `7px` 外边距（计算值 1px vs WebView 0.8px 属 DPR 吸附，不再判为差异）；样式差异探针中移除 | `report-diff.json`、独立诊断页 `diag-font.html`（`hr`：h=2、btw=1px、mt=7px） |
| `float-wrap` 高度 | 99 vs 91（+8） | **91 vs 91（dh=0）**，样式差异移除 | `report-diff.json`；`c-css-float` 0.0649→0.0599（用例内 0.0807→0.0557） |
| CSS 背景/显示/定位/变量/阴影/边框/flex/transform/box/z-index | — | 全面下降：`background 0.104→0.0726`、`display 0.1062→0.0779`、`position 0.0737→0.0585`、`var 0.0509→0.0411`、`shadow 0.0855→0.0762`、`border 0.0701→0.0608`、`flex 0.0392→0.0306`、`transform 0.0378→0.0310`、`box 0.0555→0.0505`、`z-index 0.0629→0.0579` | `case-metrics-r4.json` / 用例内指标 |

### 3.3 新回归：`<ruby>` 行盒高度

- 现象：`cjk-ruby` 探针高 21→**31.5**（WebView 21），`dh=+10.5`；`c-type-cjk` 用例高 131.5→142，并使其后全部用例整体下移 12.5px（叠加 `c-html-block` 的 +12，中段累计 dy 转为 +22.5 后回落 +2.5）。
- 根因：`src/Shone.Html5.Core/LayoutTree.Ruby.cs` 中 `MeasureRuby` 以 `new Size(x, over + under)` 返回行内盒高度（第 54 行），并以 `FinishFragments(flow, over + under, over + under)` 设置 fragment 高度（第 52 行），将注音 `over`（10.5px）叠加到正文 `under`（21px）之上；浏览器对 `display:ruby` 行内盒按正文行高（21px）参与行盒，注音允许向上溢出。
- 修复建议：`MeasureRuby` 的盒高只取 `under`（或指定的行高），注音继续以负 Y 偏移绘制/命中；`FinishFragments` 的高度同步改为正文高度（可额外保留 ink/overflow 上界），验收 `cjk-ruby` 高 = 21（±0.5）、`c-type-cjk` 用例高回到 131.5。

### 3.4 残留样式差异（7 条）

| 探针（用例） | 属性 | ShoneHtm | WebView2 | 判定 |
| --- | --- | --- | --- | --- |
| `in-text`（c-form-text） | `height` | 22px | 21.2px | 原生控件默认高 +0.8px |
| `textarea`（c-form-textarea） | `height` | 54.93px | 53.8px | +1.13px |
| `button`（c-form-button） | `height` | 24.69px | 23.6px | +1.09px |
| `b-solid`（c-css-border） | `border-top-width` | 3px | 2.4px | DPR 1.25 吸附，非引擎缺陷 |
| `outline`（c-css-shadow） | `outline-width` | 3px | 2.4px | DPR 1.25 吸附 |
| `flex-column`（c-css-flex） | `align-items` | `flex-start` | `flow-start` | Chromium 新序列化值；视觉一致，低优先级 |
| `canvas-shapes`（c-canvas-shapes） | `width` / `height` | 320px / 80px | 321.6px / 81.6px | DPR 1.25 吸附 |

#### 表单控件默认高度 +0.8~1.13px

- 根因定位：UA 将原生控件默认 `line-height` 设为 `font × 1.2`（`textarea` 为 `× 1.1`），见 `src/Shone.Html5.Core/CssComputed.cs:111`；控件尺寸再由 `src/Shone.Html5.Core/LayoutTree.Controls.cs:134-187` 计算（input/textarea：`rows × LineHeight`；单行 select：`max(LineHeight, FontSize×1.26)`；多行 select 行高 `LineHeight+3.4`）。以 13.333px 默认字体计：引擎 input 内容行高 16px + 上下 padding 1px×2 + 边框 2px×2 = 22px，而 Chromium 为 21.2px（内容行高约 15.2px）。`textarea`/`button` 同理偏大 1.1px 左右；`select` 高 +0.4px、宽 +0.6px 来自 `SelectRowHeight`/宽度公式。
- 修复建议：将原生控件默认行高比例按控件类型校准（input/button/select 约 1.14，textarea 另按 Chromium 行高与内边距拟合），并同步校准 `SelectRowHeight` 的 3.4px 常量；验收 `in-text=21.2`、`button=23.6`、`textarea=53.8`（±0.3px），以及 `c-form-text` 用例级高度差（当前 336.5 vs 314.76）收窄到控件累计误差内。

#### 等宽字体混排 CJK 行高叠加（`pre +6.53` 与 `font-mono +2.18` 同源）

- 独立诊断页 `artifacts/htmldiff/diag-line.html`（ShoneHtm 实测）：

| 标记 | 样式 | 计算 `line-height` | 实测盒高 | 差值 |
| --- | --- | --- | --- | --- |
| `a` | `font-family:monospace` + 中文 | 21px | 23.18 | **+2.18** |
| `b` | 同上 + `line-height:40px` | 40px | 42.18 | **+2.18** |
| `c` | 同上 + `line-height:10px` | 10px | 12.18 | **+2.18** |
| `j` | 同上 + `font-size:28px` | 42px | 46.35 | **+4.35**（0.1554em） |
| `d` | `monospace` 仅 ASCII | 21px | 21 | 0 |
| `f`/`g` | `'Courier New'`/`Consolas` + 中文 | 21px | 22.85 / 23.18 | +1.85 / +2.18 |
| `h`/`i` | `sans-serif`/`serif` + 中文 | 21px | 21.22 | +0.22 |

- 结论：指定 `line-height` 并未约束行盒，等宽族（无拉丁字形）回落到 CJK 字体时，每行在指定行高上额外叠加回落字体度量（14px 时 2.18px）；`pre` 为 3 行（3×2.18=6.54，实测 +6.53），`font-mono` 为 1 行（+2.18），`font-serif` 的 +0.22 属同一路径。
- 修复入口：`src/Shone.Html5.Core/LayoutTree.cs` 的 `Formatting`（1319-1330）与 `BuildRuns`（1441-1483）将 `LineHeight.Pixels(style.LineHeight)` 交给 `AwAUI.Text` 段落布局；回落字体的 run 度量参与了行高。需确保行盒高度严格取 CSS `line-height`（或 `normal` 时只取主字体度量），回落 run 仅影响基线/墨迹溢出；若需在 AwAUI 侧规避，可为回落字体/分段传入一致的行高或显式约束行盒高度。验收：`pre` 高 63（±1）、`font-mono` 21、`font-serif` 21（±0.3）。

#### 其他几何/API 差异

| 项目 | 现象 | 根因/入口 | 建议 |
| --- | --- | --- | --- |
| `details-open` +4 | 50 vs 46 | `<details open>` 内最后一个 `<p class="row">` 的 `margin-bottom:4px` 未折叠出 `details` 底边；Chromium 高度 = summary 21 + p 上外边距 4 + p 21 = 46 | 检查 `src/Shone.Html5.Core/LayoutTree.cs:538` 的 `HasDefaultSummary` 分支是否把 details 当作独立格式化上下文；允许末子块底外边距与 details 折叠（无 padding/border 时） |
| `fieldset` +4.42 | 95.47 vs 91.05 | 复合偏差：内部 2 个 input 各 +0.8px（1.6px）+ legend 行盒/UA 内边距约 2.8px；未见单一 bug | 先修控件高度后复测；如仍 >2px，再拆分 legend 占位与 fieldset 上下内边距 |
| `d-inline` 21 vs 19.2 | 行内 `<span>` 的 `getBoundingClientRect().height` 为行盒高 21，Chromium 返回字体内容高 19.2（14px 字体的 ascent+descent） | 行内元素 `Local` 取自段落选区矩形（`src/Shone.Html5.Core/LayoutTree.cs:1484-1498`），选区矩形按行盒高度输出 | 对 `display:inline` 的非替换行内盒，几何矩形改用字体内容高度（ascent+descent），不影响行盒/绘制 |
| `img.width/height` 语义 | `fit-*` 布局 96×64 与基准一致，但报告 `im.width/height`：Shone 96×64 vs WebView 94×62；`img-broken` 布局仅差 +0.39/+0.4，但报告 141×23 vs 139×21 | `src/Shone.Html5.Core/PageScript.Semantics.cs:128,130`：`width` getter 使用 `offsetWidth`（边框盒），Chromium 返回内容盒（扣 1px 边框） | 已连接图片改为内容盒（`clientWidth`/扣边框的布局宽高并取整）；验收 `fit-*` 报 94×62、`img-broken` 报 139×21；布局本身无需调整 |
| `c-html-block` 像素差 | 窗口 0.0417→0.0478（用例内 0.0374→0.0504） | `hr` 已绘制但受 `pre +6.53` 影响与基准错位约 6.5px；`pre` 行高修复后应回落 | 修 `pre` 后复测 |

## 4. 根因分类归纳与改进意见

### 4.1 SiteCompare（真实站点）

| 类别 | 问题 | 影响 | 建议（优先级） |
| --- | --- | --- | --- |
| DOM/JS 执行 | 动态插入 `<script>` 不抓取、不执行（`hainan-tax` 无报错空白） | SPA/按需加载脚本类站点首屏空白 | **P0**：在连接子树插入（含祖先 append）与已连接 script 的 `src` 变化时扫描子树中的 `script`，按 HTML “prepare the script element” 执行经典/模块脚本（`already started` 幂等、async/defer、type 过滤、并发有界）；入口 `HtmlDocument.cs:362`、`HtmlDocument.Scripts.cs`。验收：`hainan-tax` 发起 `/assets_res/js/*.js` 请求且 h>0。 |
| JS 语义 | 只读属性赋值抛 TypeError：`currentTarget`（jd）、`style`（csdn） | 脚本中断、页面内容缺失 | **P0**：非严格脚本对无 setter 的属性赋值应静默忽略；同时为 `element.style` 提供兼容 setter（字符串写入 `cssText`）；核对 `Event`/`Element` 属性描述符（`PageScript.cs:720`、`PageScript.Semantics.cs`、`PageScript.TypedStyles.cs`）。验收：jd/csdn 无此类错误，csdn 指标回到 0.34 量级。 |
| 模块/Promise | `Host function '__page_moduleDone' failed`（baidu）；`[risc]Promise is null`（iqiyi）；`Unhandled Promise rejection` 包装掩盖原始原因 | 应用初始化失败但页面“看似加载完成” | **P0/P1**：修复模块图完成回调的异常传递（保留原始错误栈，不让宿主回调失败变成兜底 rejection）；排查 Promise 内部槽/null 检查与 polyfill 兼容；未处理 rejection 应上报真实错误但不应中断后续脚本；同时为 `iqiyi` 这类应用排查 `Promise` API 差异。验收：baidu/iqiyi 不再出现宿主/内部空引用错误，iqiyi 首屏不再均匀深色。 |
| 高度/布局发散 | `qq` 43,528px、`xiaohongshu` 2.56M px | 布局耗时、截图与内存风险 | **P1**：定位被撑开节点；对单页最大文档高度与布局成本加可诊断上限（记录触发节点），先保证不失控再追求像素一致。 |
| 运行时预算 | `gitee`/`bilibili` 768MiB 分配预算；`pinduoduo` `fetch` 20M 指令预算 | 首屏脚本截断 | **P1**：定位分配/指令热点（`frame`/`fetch` 回调），区分脚本死循环与正常库初始化；预算超限时给出可定位的错误上下文；必要时优化对象/字符串分配。 |
| Web API 缺口 | `Worker is not defined`（kuaishou）、`IDBIndex is not defined`（toutiao）、`File` 等 | 部分站点首屏/风控页异常 | **P1/P2**：按站点依赖优先补 `Worker`（可最小实现或明确降级）、IndexedDB 常用接口；补齐后复测。 |
| 高度度量/时序 | `amap` 批量 h=0、单站 h=52 而可见块 900px、`scrollHeight=900`；`arc` 此前 h=0 本轮恢复 | 截图/指标不稳定、误报空白 | **P1**：统一 `ContentHeight` 计算（body 盒高为 0 时用布局溢出/滚动高度兜底）；固定资源加载完成判定（script/模块/字体/首屏帧），记录每站点稳定所需帧数与资源数。 |
| 动态内容时机 | `juejin` 骨架、`zhihu`/`cnblogs` 内容增多后像素差上升 | 像素指标偏离“引擎差异” | **P2**：对照时区分“加载完成度”与“渲染质量”，为每站记录首屏资源完成与 DOM 稳定条件；必要时增加 settle 采样（多帧取稳定）。 |
| 风控/引导页 | `weibo`/`toutiao`/`dianping`/`ctrip` 停留风控/引导页 | 指标参考价值有限 | **P2**：明确标注“双侧均风控/引导页”，不计入渲染缺陷统计。 |

### 4.2 conformance.html（自包含一致性）

| 类别 | 问题 | 建议（优先级） |
| --- | --- | --- |
| 行内布局 | **`ruby` 注音把行盒撑高 10.5px（新回归）** | **P0**：`LayoutTree.Ruby.cs:52-54` 只以正文高度参与行盒，注音溢出绘制；验收 `cjk-ruby` 高 21。 |
| 行高/字体回落 | 等宽族 + CJK 每行叠加 2.18px（`pre`、`font-mono`），serif +0.22 | **P1**：行盒严格按 CSS `line-height`（或主字体 `normal` 度量）截断，回落字体只影响墨迹；验收 `pre=63`、`font-mono=21`。 |
| 表单 UA 尺寸 | input/button/textarea 默认高 +0.8~1.13px，select +0.4px，`fieldset` 复合 +4.42 | **P1**：校准原生控件默认行高与尺寸公式（`CssComputed.cs:111`、`LayoutTree.Controls.cs:134-187`），先修控件再复测 fieldset（含 legend 拆分）。 |
| 块布局 | `details-open` 末子 `<p>` 底外边距未折叠（+4） | **P1**：`LayoutTree` details/summary 分支允许外边距折叠；验收 46。 |
| DOM 几何/属性 | 行内盒 rect 高 21 vs 19.2；`img.width/height` 边框盒 vs 内容盒 | **P1**：内联盒矩形用字体内容盒；`PageScript.Semantics.cs:128,130` 改内容盒；验收 `d-inline=19.2`、`fit-*` 94×62、`img-broken` 139×21。 |
| 计算样式/DPR | `align-items` 序列化 `flex-start` vs `flow-start`；DPR 1.25 边框/画布吸附 | **P2**：仅当以 Chromium 计算值对照时同步新序列化；DPR 项在指标中标注为环境噪声（建议重采 WebView 于 DPR=1 或在对照脚本里减免） |
| 对照口径 | 900px 窗口会因后续用例位移放大差异 | **P1（工具）**：建议主指标改用“用例自身边界盒裁剪”，同时保留 900px 窗口作为参考；报告同时给出两种口径，避免把全局位移误判为用例回归 |

### 4.3 建议加入回归检查的最小页面

- `hainan-tax` 型：`createElement('script')` → 离线下设 `src` → 插入游离 `div` → `div` 追加到 body，断言请求发生且脚本执行。
- 非严格脚本对 `event.currentTarget`、`el.style` 赋值不抛错；`el.style = "color:red"` 等价 `cssText`。
- `ruby`/`rt` 行盒高度 = 正文行高；`monospace/Consolas/Courier New + 中文` 在指定 `line-height` 下盒高不变；`serif` 同理。
- `details` 末子块底外边距折叠；`fieldset`/`legend` 高度；`img.width/height` 内容盒语义（含 1px 边框）。
- 动态插入脚本的 onload/onerror 事件与 `document.scripts` 顺序。

## 5. 复现命令与证据路径

```sh
# 编译（HEAD 3828c1b + 工作区改动）
dotnet build Html5View.slnx -c Release --no-restore

# SiteCompare 第四轮（38 站，真实字体，导出 HTML）
dotnet run -c Release --no-build --project tools/Shone.Html5View.SiteCompare -- \
  --sites artifacts/sitecompare/sites-catalog.json \
  --output artifacts/sitecompare/live38-r4 --live --real-fonts --dump-html

# 并排截图与像素指标
node artifacts/sitecompare/compare-shots.mjs \
  artifacts/sitecompare/live38-r4 artifacts/sitecompare/pairs-r4 \
  artifacts/sitecompare/pixel-metrics-r4.json

# HtmlDiff 第四轮（注意显式 --html，bin 下的 conformance.html 是旧样例）
dotnet run -c Release --no-build --project tools/Shone.Html5View.HtmlDiff -- \
  --html tools/Shone.Html5View.HtmlDiff/conformance.html \
  --real-fonts --full-page --settle-ms 1500 --report-id report \
  --output artifacts/htmldiff/conformance-r4

node artifacts/htmldiff/compare-reports.mjs \
  artifacts/htmldiff/conformance-r4 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/conformance-r4/report-diff.json

node artifacts/htmldiff/compare-cases.mjs \
  artifacts/htmldiff/conformance-r4 artifacts/htmldiff/conformance-webview \
  artifacts/htmldiff/cases-r4 artifacts/htmldiff/case-metrics-r4.json
```

证据路径：

- SiteCompare：`artifacts/sitecompare/live38-r4/report.json`、`live38-r4-run.log`、`live38-r4/*.ppm|*.html`、`pairs-r4/*.png` 与 `sheet-1..10.png`、`pixel-metrics-r4.json`
- SiteCompare 诊断：`artifacts/sitecompare/diag-r4/`（`hainan-out/`、`amap-out/`、`iqiyi-out/`、`iqiyi-out2/`、`*-r4.png`）
- HtmlDiff：`artifacts/htmldiff/conformance-r4/html5view.ppm`、`report.element.json`、`report.json`、`report-diff.json`、`cases-r4/*.png`、`case-metrics-r4.json`
- 用例内口径对照：`artifacts/htmldiff/case-inmetrics-r4.json`（`r3`/`r4` 两轮按用例高度裁剪的指标）
- 独立诊断页：`artifacts/htmldiff/diag-font.html`、`diag-line.html`、`diag-font-shone/`、`diag-line-shone/`
- 基线：`artifacts/sitecompare/webview38/`、`pixel-metrics-r3.json`、`artifacts/htmldiff/conformance-webview/`、`conformance-r3/`

## 6. 未验证项与口径限制

- WebView2 基线未重采（本次 `WebViewProbe` 对 file:// 页面导航超时），真实站点与 conformance 的右侧数据为历史基线；线上页面内容变化会与引擎改动混在像素差中。
- 代码快照包含工作区未提交改动（CSS 级联匹配与新增 `CssCascade.Matching.cs`），第四轮结果对应“当前工作区”而非单一提交。
- `amap`、`hainan-tax`、`arc`、`iqiyi` 等脚本/资源驱动站点存在运行间波动（节点数、高度、错误集合），已用单站重跑取证但未固定资源加载完成条件；本节诊断结论以对应证据路径为准。
- `qq` 43,528px 与 `xiaohongshu` 2.56M px 的高度发散仅定位到“脚本完成后被撑开”，未定位具体节点；`csdn`/`jd` 只读属性抛错的精确触发语句未逐行还原。
- 排版类 900px 窗口指标受全局位移影响；正式汇总请优先采用用例内口径（`case-inmetrics-r4.json`）并保留窗口口径作历史对比。
- 交互态、动画、滚动、音视频与真实登录态仍未覆盖；`WebViewProbe` 重采与 DPR=1 基线建议在下一轮前恢复。
