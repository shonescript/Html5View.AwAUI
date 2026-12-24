# Html5View 集中补全记录

本轮按[功能差距补全方案](Html5View与ShoneHtml功能差距补全方案.md)的 WP1–WP7 组织。当前按已批准的开发方案 v0.7 记录，可信网络默认权限调整已纳入本轮成果。

[差距账本](Html5View差距账本.csv)保留全部 660 个编号及参考文件、案例顺序。静态复核后有 626 项实现存在待核验、19 项部分实现、15 项受约束不适用。这里的分类只反映源码路径和实现限制。新增约束项 H-0275、H-0317–0321 对应公网传输或连接策略，本轮传输仍由宿主决定。[测试逐项追踪](Html5View测试逐项追踪.csv)当前标记 140 项 Passed、33 项 Partial、487 项 Pending。VerifyCoverage 已核对 257 个编号执行，Html5View 核心程序通过 236 项，AwAUI 程序通过 36 项。

| 工作包 | 记录与复核重点 |
| --- | --- |
| WP1 | 下文列出树操作、解析和子文档边界。[脚本记录](Html5View集中补全-WP3-7.md)补充名称解析和消息交付。 |
| WP2 | 下文列出样式资源、颜色、Shadow、字体及媒体。[背景图片记录](Html5View集中补全-WP6.md)补充选源和绘制。 |
| WP3、WP7 | [任务、脚本与宿主合同](Html5View集中补全-WP3-7.md)涵盖事件、微任务、定时器、模块、观察器、流、Fetch、XHR、导航与取消。 |
| WP4、WP5 | [布局和动效](Html5View集中补全-WP4-5.md)涵盖固有尺寸、浮动、定位、表格、矩阵、命中、动效时钟和图层。下文补充生成盒、文字效果与滚动条。 |
| WP6 | [Canvas、SVG、位图和媒体](Html5View集中补全-WP6.md)列出读回方式、解码与播放上限、宿主后端和释放时机。 |

## WP1 文档、解析器与子页

| 追踪编号 | 源码入口 | 实现与边界 |
| --- | --- | --- |
| H-0042–0045、H-0137–0138、A-0553–0556 | `PageScript.Tree.cs`、`PageScript.Attributes.cs`、`PageScript.Documents.cs`、`DomTree.Detached.cs` | 插入或替换前检查最终子节点顺序、根元素与 doctype 数量。循环检查包含 Shadow 和模板宿主。导入、接管、克隆、移除及重挂区分节点和 Attr 的身份、归属和命名空间。DOMImplementation 创建的文档单独持有根节点。 |
| H-0139–0140 | `DomTree.NamedProperties.cs`、`PageScript.Collections.cs` | 文档、窗口和表单各用相应候选集，按实际表单归属和树序返回控件。增删、改名和窗口用户属性覆盖会更新可见名称。自动发布至多 4096 个名称和 4096 个帧下标，未仿真实浏览器完整 WindowProxy。 |
| H-0141–0143 | `DomTree.Frames.cs`、`HtmlParser.cs`、`HtmlDocument.Embedded.cs` | 同源空白 iframe 共享节点池，单独维护视口、布局、样式、滚动和命中。数字下标、具名帧、contentWindow、contentDocument、defaultView 关联当前代次。换源或移除后旧窗口失效。带 sandbox、srcdoc 或远程来源的帧不向父脚本公开子文档。 |
| H-0144–0148、H-0303–0304 | `DomTree.Detached.cs`、`DomFragments.cs`、`PageScript.Documents.cs` | DOMParser 区分 HTML、XML、XHTML 和 SVG。XML 单遍解析，保留限定名、大小写、命名空间、注释和 CDATA 文本。禁用 DTD 及外部解析器。格式错误撤销未发布树并生成 parsererror。未知类型和资源超限向脚本报告 TypeError。片段解析与独立文档共用失败回滚，恢复节点、属性、名称和值预算。 |

在拥有页面的 `HtmlDocument` 首次布局前，宿主可用 `SetDomParserLimits(maximumBytes, maximumNodes, maximumDepth)` 下调 DOMParser 的单次限额。默认上限为 1 MiB UTF-8、1,000,000 个节点和 256 层。节点数包含文档根。多次解析仍共享整页节点池，独立文档累计最多 256 个，同时登记的空白 iframe 文档最多 16 个。

子文档和独立 HTML 文档支持 `open/write/writeln/close`，脚本保持惰性。每条写入流限 1 MiB UTF-8，跨调用保留打开元素的栈。单个属性或原始文本结束标记被拆到不同调用时，分词仍有局限。主文档只沿用解析期间的写入位置，拒绝用 `open()` 替换活动页面。远程帧的宿主请求应以 `CompleteFrame` 或 `FailFrame` 结算，换源和卸载会取消旧请求。

## WP2 样式与资源

| 追踪编号 | 源码入口 | 实现与边界 |
| --- | --- | --- |
| H-0136、H-0149–0158 | `HtmlDocument.StyleLinks.cs`、`DomTree.StyleSheets.cs`、`CssSheetUrls.cs`、`PageScript.Sheets.cs` | link 传输按地址合并，元素各自持有代次、CSSOM 和事件。按 DOM 顺序应用，使用最终 URL 解析相对资源。换源和移除同步撤销旧表，旧响应不能向新元素派发完成事件。跨源或无法确认同源的样式表拒绝读写规则，脚本得到 SecurityError。 |
| H-0259、H-0262、H-0423、A-0589 | `MediaQuery.cs`、`CssBackground.cs`、`HtmlDocument.Backgrounds.cs` | 视口、DPR、宽高比、减弱动态效果、配色偏好、显示模式与 sRGB 查询。背景支持单层 URL、image-set、偏移、平铺与尺寸，复用文档图片缓存。 |
| H-0279–0280、H-0386–0391、A-0586 | `CssColors.cs`、`CssComputed.cs`、`CssValues.cs`、`CssCascade.Pseudo.cs` | 嵌套 color-mix 保留 currentColor 直到计算阶段。前景使用继承色，逐边边框、装饰、轮廓和阴影使用最终前景。生成文字识别 CSS 十六进制转义。字间距与词间距进入继承、测量与文字缓存。 |
| H-0377–0379、H-0392–0399 | `CssCascade.cs`、`CssVariables.cs`、`DomTree.Shadow.cs`、`PageScript.Sheets.cs` | 支持 :host 条件及后代、直接子代组合。宿主普通声明外层优先，important 声明内层优先。宿主变量进入作用域，默认 slot 的分配节点参与 Flex/Grid。样式表和分配变化更新计算样式。复杂组合选择器、动态 CSSOM 和缓存复用仍待核验。 |
| H-0380–0385、H-0281–0284 | `CssCascade.Responsive.cs`、`CssAnimation.cs`、`LayoutTree.Transitions.cs` | 有界 @supports 与 CSS.supports 支持逻辑条件、selector 和部分属性查询。起始样式、运动路径和独立变换使用文档帧时间，详见 WP5 记录。 |
| A-0656–0660 | `CssFonts.cs`、`HtmlDocument.Fonts.cs` | 可信页面私有字体管理和整形缓存，Canvas 共用。按媒体、字重、样式和 unicode-range 选择字体，按需读取 TTF/OTF。字体到达后清理匹配的测量缓存并使相关排版失效。无消费者时撤销请求。仅支持部分 font-src/default-src 条件，未实现 WOFF、WOFF2、完整 CSP 或 FontFaceSet。 |

### 宿主接入和额度

1. v0.7 下 `HtmlDocument.Parse` 作为可信入口默认启用脚本。可信文档的外站资源、导航和跨域请求由宿主请求处理器承接，未配置宿主传输时不会自行连接公网。`ParseUntrusted` 保持脚本关闭并阻止外部资源，宿主可在可信文档首次布局前调用 `DisableScripts()` 收紧脚本权限。内联模块仍由 `enableInlineModules` 控制。
2. 外链 CSS 默认随可信文档启用。首次 `Layout` 前设置文档 `Address` 作为相对地址和同源判定依据，并设置 `SetRequestHandler` 提供宿主传输。宿主若需收紧样式访问，可在布局前调用 `DisableStyleResources()`。宿主逐跳授权，重定向后在 `HtmlHostResponse.FinalUrl` 提供最终地址，在文档线程调用 `CompleteHostRequest` 或 `FailHostRequest`。样式异步加载，初始内联脚本和 DOMContentLoaded 不等待外链样式，window.load 等待已登记的样式、图像和帧请求结算。
3. `SetMediaPreferences(reducedMotion, darkColorScheme)` 在下次布局或宿主帧更新样式、媒体查询和图片选择。宿主控制的导航保留显示偏好。复杂 Canvas 读回可在首次布局前通过 `SetCanvasReadbackBackend` 提供离屏重放后端。媒体会话由 `SetMediaHandler` 提供播放器，缺少后端时播放请求被拒绝。

| 资源 | 本轮代码中的限制 |
| --- | --- |
| 样式表 | 同时 4 个传输，页面最多 128 次元素登记，命中缓存也计入。单个响应最多 512 KiB，累计 2 MiB，严格 UTF-8。已交付的过期响应仍计入字节数。 |
| 背景图片 | 同时 4 个外部传输，累计 128 次及 16 MiB，另受图片解码预算限制。 |
| 字体 | 最多 64 条字体规则、16 个来源、128 次请求，单个字体最多 1 MiB，累计 4,000,000 字节。 |
| 脚本请求 | 请求和响应正文各限 2,000,000 字节，最多 32 个头、16,384 个头字符。活动宿主请求及待交付结果合计最多 64 个。 |
| Canvas | ImageData 单次 4096 像素，PNG 导出及复杂回放限 131072 像素，复杂回放最多 32768 条历史指令。读回同步，可能阻塞调用线程。 |

## WP4–WP6 补充的绘制路径

- H-0177–0178、H-0182 的空 `::before`、`::after` 生成块在普通块流内使用宿主的浮动排斥区，独立计算宽高、外边距和 clear 位置。生成盒没有额外 DOM 节点。暂未扩展为任意 Flex、Grid、分栏或复杂内容的独立格式化上下文。
- A-0529、A-0653–0655 的 `LayoutTree.Effects.cs` 和 `LayoutTree.Paint.cs` 支持单组盒阴影或文字阴影、内阴影、轮廓偏移及实线、双线、虚线、点线、波浪文字装饰。阴影偏移和扩张限 128 CSS 像素，模糊限 64，点线以方点绘制。行内可见范围考虑阴影和轮廓外溢，绘制阴影不扩大布局或命中区域。空定位生成盒也复用阴影、轮廓和裁剪。
- A-0530–0532 的横纵 overflow 分开计算，滚轮按方向检查可滚动性。竖向覆盖条在元素的内边距区域裁剪，auto 随溢出显示，scroll 保留轨道。隐藏容器和伪元素不重复绘制宿主滚动条。当前为覆盖式绘制，未实现原生滚动条拖动、横向外观和全部单轴裁剪组合。

## 开销和验证边界

空白子页布局按需分配稀疏节点页。名称索引、样式请求、字体、图像及效果各保留有上限的缓存。字体到达可能扫描已连接节点，折叠边框需要对边段排序。行内阴影扩大会增加可见行数。波浪线构建路径，连续同阴影文本共用模糊层。变换、硬裁剪、阴影、滤镜、遮罩和离屏读回可能引发批次提交或额外图层。没有新增引擎、DOM 镜像、运行时 WebView 或依赖。

本轮已运行两套逐项程序并完成 VerifyCoverage，当前 257 个编号执行已核对，140/660 个参考方法标记 Passed。G1、G2、G3、G4 完整回归及验收仍待全部测试补全后执行。实际分配、尾延迟、GPU 断批原因与次数、实际 draws、像素差分、同条件 WebView 屏显、长稳、裁剪发布和 NativeAOT 均未验证。
