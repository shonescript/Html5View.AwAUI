# Html5View 集中补全记录（WP3、WP7）

本页记录按开发方案 v0.7 整理的代码范围和剩余限制。编号沿用[测试逐项追踪](Html5View测试逐项追踪.csv)，测试状态以当前追踪表和 VerifyCoverage 结果为准。

## WP1 与脚本接口的衔接

H-0139–0143 的命名访问由 `DomTree.NamedProperties.cs`、`PageScript.Documents.cs`、`PageScript.Collections.cs` 实现。主文档沿用 ID 链，只额外登记可参与命名访问的 HTML 元素及 iframe。单一名称使用节点句柄，重名集合按树序返回。窗口先解析数字帧下标及具名帧，再解析元素的 ID 和允许的 name。文档仅按指定元素的 name、object 的 ID 及有 name 的 img 的 ID 暴露，单独的 form ID 不成为文档属性。表单按实际归属查找内外控件，按 DOM 修订号共享名称、下标和 elements 缓存。子文档名称独立，最近访问的一个子文档按修订号缓存索引。

脚本增删、改名及整段替换会同步登记或撤销窗口访问器，帧列表缩短时回收多余数字下标。宿主写入在进入下一次脚本调用时发布。已有原生属性和用户设置的属性优先，只撤销仍由绑定持有的访问器。窗口自动属性限 4096 个名称及 4096 个数字下标，名称限 256 个 UTF-16 码元，保留内部前缀。超过额度的名称仍可用 DOM API 查询。窗口通过访问器实现，没有实现浏览器的完整 WindowProxy 反射与枚举行为。

## WP3 脚本、Web API 与异步生命周期

| 对照线索 | 实现位置 | 已补行为及边界 |
| --- | --- | --- |
| H-0286–0287、H-0369–0376、H-0445–0446、H-0451 | `PageTasks.cs`、`PageScript.cs`、`PageScript.Timers.cs`、`PageScript.Modules.cs` | 定时任务按截止时间及入队顺序取快照，每次调用后经过 Jaunt 微任务检查点，定时器和网络回复各有 8 ms 协作让出窗口。脚本计时器与内部任务分开取消，合计至多 4096 个。RAF 仍按帧快照逐项检查取消。经启用的内联模块先编译注册再导入，以局部标识登记未完成模块，结算后推进文档事件。 |
| H-0198、H-0373、H-0445、H-0460、H-0507–0510 | `PageScript.Events.cs`、`PageScript.cs`、`PageScript.Observers.cs`、`DomMutations.cs` | 校验事件接收者，区分组合事件越过 ShadowRoot 时的宿主目标阶段。文档就绪状态变化先发 readystatechange，元素 load 路径排除 Window。属性变更记录捕获写入时命名空间，属性过滤器跳过带命名空间的属性。禁用的 IndexedDB 通过请求对象异步报告 UnknownError，不创建存储。 |
| H-0486–0488、H-0495–0497 | `PageScript.Messaging.cs`、`PageScript.Documents.cs`、`DomTree.Frames.cs`、`PageScript.Environment.cs` | 消息快照使用内部任务，MessagePort.close 清除待执行任务并退还队列额度。同页空白 iframe 独立接收消息，投递前再次核对连接、来源和代次。远程、sandbox、srcdoc 不开放此消息入口。 |
| H-0164–0168、H-0195–0196、H-0253、H-0448 | `PageScript.Data.cs`、`PageScript.Capabilities.cs`、`PageScript.Streams.cs` | Headers 及只读响应头、URL 相对寻址及查询参数同步、Blob 字节切片和当前页面专属的可撤销对象 URL。流支持异步迭代、带信号的管道取消、串行写、等待转换器启动、UTF-8 分块和有界 gzip。对象 URL 的本地 GET 仅查本页登记表。 |

## WP7 宿主授权、安全拒绝与导航

- H-0323、H-0338–0344、H-0447–0450、A-0612–0615 涉及 `PageNetworkContracts.cs`、`HtmlDocument.Network.cs` 和 `PageScript.Fetch.cs`。可信文档默认允许脚本网络请求，宿主通过 `SetRequestHandler` 接收请求意图并可逐项拒绝。脚本请求仅接受无用户信息的 HTTP(S) 目标，拒绝危险方法和脚本伪造的宿主管理头。XHR 忽略受限请求头。脚本请求和响应各限 2,000,000 字节，至多 32 个头和 16,384 个头字符。宿主活动请求与待交付回复合计上限 64，脚本侧也限制待结算请求及回复。
- `HtmlFetchPolicy` 给出页面来源、按文档或请求策略缩减的 referrer、同源及禁止重定向要求。宿主负责每一跳的目标授权、预检、CORS、重定向和 referrer 再计算。宿主应在发生重定向时传回 `FinalUrl`，可传入 `StatusText`。核心复核最终来源及禁止重定向要求，排除 Set-Cookie 类头，跨源仅暴露安全列表与宿主响应明确暴露的头。未提供最终 URL 时只能以初始地址为准。
- 请求支持字符串、URL 编码参数、字节视图、Blob 和有界 FormData 编码。Fetch 传递 omit、same-origin、include 凭据模式意图，宿主负责凭据存取、传输与 CORS 校验，Html5View 不维护 Cookie jar 或认证存储。Request 与 Response 支持一次性正文、锁定检查、克隆及常用解码。XHR 按打开、收到头、加载与完成推进，响应体一次交付，支持文本、JSON、数组缓冲区、Blob、进度、超时、终止和复用。重复完成、任务取消、文档卸载及旧代次回复不会交给新请求。
- H-0067、H-0070、H-0072、H-0344、H-0481 涉及 `HtmlDocument.Links.cs`、`HtmlDocument.History.cs`、`PageScript.Navigation.cs`。同文档片段历史保存双轴滚动位置并排队完整 URL 的 hashchange。宿主批准的 HTML 按请求身份一次提交，保留地址及显示环境，按禁脚本模式解析。新窗口缺少宿主支持时返回 null，当前窗口导航复用已有授权入口。

- `HtmlDocument.Embedded.cs` 和 `PageScript.Images.cs` 让父窗口 load 等待已发出的 iframe 宿主请求。宿主收到 `FrameRequested` 后应在文档线程调用 `CompleteFrame` 或 `FailFrame`。未结算的请求会延迟 load。替换和卸载触发 `HtmlFrameRequest.Cancellation`，旧请求不能提交结果。子页相对地址按父文档地址解析，超出输入预算的子文档触发元素 error。

## 限制和后续核验

- 内联模块需显式启用。未接入外链脚本、Blob 脚本或 Blob 模块执行、独立 Worker、第二 JS 引擎。Jaunt 硬预算故障会使当前引擎失效，8 ms 让出窗口不能抢占正在运行的回调。WebGL 保持原有空上下文回退。
- 无内建公网传输、代理、账号认证或 Cookie 管理；携带凭据的跨源 Fetch 仅向宿主传递所请求的凭据模式，是否具备凭据及是否通过 CORS 由宿主决定。未实现同步 XHR、no-cors 不透明响应、手动重定向、网络分块读取、BYOB 读取器、完整 multipart 响应解码、任意文件上传、跨文档历史回放及 pushState/replaceState。URL 实现限于受控 HTTP(S) 子集。Blob 单对象 1 MiB，较大的合法网络正文仍可能超出 Blob 或 Jaunt 字符串预算。
- 本阶段已执行两套 Release 测试程序和 VerifyCoverage，947 个编号执行已核对，Html5View 核心程序 926 项通过，AwAUI 程序 36 项通过。追踪表 660 条已全部登记，其中 363 条标记 Passed、297 条标记 Partial，Partial 项目的宿主边界和能力限制已逐项写入 Result。G1 校准、G2 13 组离线配对快照、G3 实现切片预检及 G4 表格/Grid/flow/嵌套预检均通过。G2 性能门和 G3/G4 发布级性能验收仍需独立测量。
