# Html5View 大页面（新浪首页）性能分析报告

**结论：** 滚动比 WebView 慢，原因在渲染架构，不在 CPU 绘制本身。每一帧滚动都会让整个视口失效，所有图块重新录制，再整帧交给 GPU 重画，完全不复用上一帧的结果。浏览器则只画新露出的那一条，其余部分直接搬移已有像素。首屏慢主要是样式计算：一次全量重算中样式匹配占约 75%，而且每到一张样式表就会触发一次全量重算。

## 一、实测数据

测试条件：新浪首页实时加载，1280×900，真实字体。页面有 7,450 个节点，内容高 6,439，共 127 个请求。

| 场景 | 结果 |
|---|---|
| 全量重算，连测 3 次 | 每次 81 / 115 / 87 ms，其中样式 61 / 92 / 57 ms，布局只有 6–14 ms。共 7,343 次样式计算、1,267 次布局、863 个段落，分配约 5 MB |
| 静止 180 帧 | 62 帧有局部失效（轮播、动画），没有全屏失效；约 712 条命令/帧，绘制约 0.38 ms |
| 滚轮向下 60 帧 | 56 帧全屏失效，平均 5.6 个图块/帧，约 4,308 条命令/帧。CPU 总耗时平均 3.4 ms（p95 8.4），其中绘制 2.6 ms；分配约 216 KB/帧 |
| 滚轮回滚 | 与向下基本一致（4,372 条命令/帧，平均 3.3 ms） |
| 不分块录制整视口 | 2.0 ms，1,909 条命令   软件光栅首次 42 ms，预热后 37 ms |

从这些数字可以看出三点：
1. **CPU 录制不是瓶颈。** 每帧约 3 ms，远低于 16.7 ms 的帧预算。
2. **分块让命令量翻倍以上**：4,300 对 1,900。跨越 512 图块边界的段落和盒子，在每个图块里都要录一遍。
3. **滚动时每帧都要整帧重绘。** 软件光栅要 37–42 ms 一帧。GPU 端的实际耗时还**未验证**，测量工具已写好但没能运行，见第四节。

## 二、根因

1. **每次滚动都全屏失效。** `LayoutTree.Scroll()` 会设置 `_fullDamage = true`，于是 `ConsumeDamage` 返回整个屏幕，所有图块的 DisplayList 都被丢弃重录。
2. **图块固定在视口上，而不是文档上。** AwAUI 的 `DrawingSurface` TileCache 按控件坐标切块。内容一滚动，所有图块内容都变了，缓存因此完全失效。
3. **用不上 AwAUI 的滚动位移（scroll shift）。** AwAUI 的 GPU 目标已经支持这个能力：`CanUseScrollShift` / `TryApplyScrollShift` 会把上一帧像素按滚动量搬移，只重画新露出的区域，最多 8 个矩形。但它只对 AwAUI 自己的 ScrollController 滚动容器生效。Html5View 在一个 DrawingSurface 里自己处理滚动，所以拿不到这个能力。
4. **fixed / sticky 元素和轮播没有独立成层。** 它们和正文画在同一份列表里，所以任何局部变化都会连带重画所在的图块，也用不上 `GpuLayerCache` 的保留纹理。
5. **首屏样式计算偏重。**
   - 每张样式表到达都会触发 `StyleSheetsChanged`，进而全量重算（`_all = true`）。新浪有很多样式表，会反复重算整棵树。
   - 选择器匹配占全量重算的约 75%。
   - 首次布局几乎会对所有文本立即排版。目前只对 ≤128 字符的定高单文本块做了延迟。

## 三、优化措施（按收益/成本排序）

**P0：滚动合成，收益最大**
- **方案 A（推荐，需 AwAUI 配合）：** 请 AwAUI 给 `DrawingSurface` 增加"内容滚动偏移"接口，或者让 Html5View 的文档根挂到 AwAUI 的滚动层上，从而直接用上 scroll shift。这样每帧只重绘新露出的一条，GPU 负载预计可降一个数量级（**未验证**）。AwAUI 源码只读，所以要么向上游提需求，要么修订方案。
- **方案 B（只改本仓库）：** 在 Html5View 内部按**文档坐标**缓存图块 DisplayList，绘制时用 `Translate(-scroll)` 合成。fixed / sticky 元素单独画在一层覆盖层上。滚动时只录新进入视口的图块和真正失效的区域，同时不再在 `Scroll()` 里设置 `_fullDamage`。这能省掉 CPU 重录，也省掉分块重复录制；GPU 仍要整帧回放，但命令量会少很多。
- 两个方案都改变渲染主路径，按 AGENTS.md 需先修订方案并获批准。

**P1：图层和失效精度**
- 把 fixed / sticky 元素、`will-change` / transform 动画、轮播提升为独立层，走 `GpuLayerCache` 保留纹理。
- 静止帧的动画只上报自身的失效矩形，避免把整块重画。
- 加大图块尺寸，或者按行或段落录制，减少跨边界的重复录制。现在的命令量是不分块时的 2.3 倍。

**P1：首屏**
- **合并样式表到达：** 在同一帧期限内批量处理到达的样式表，只做一次全量重算。
- **选择器匹配提速：**
  - 规则按 id / class / tag 建哈希桶。
  - 用祖先 Bloom 过滤器剪掉后代选择器。
  - 结构相同的兄弟节点共享样式。
- **视口外内容延迟排版和布局：** 把现有的 DeferredExtent 推广到一般块，再加上分时布局，先出首屏再补全。
- **尽早出第一帧：** 资源全部到达之前就先绘制一次，并对关键 CSS 优先发请求。

**P2：其他**
- **滚动路径减少分配**（216 KB/帧）：复用 DrawingContext / 缓冲，减少 `BoxStyle` 大结构的拷贝和比较。
- **滚轮事件：** 页面没有 wheel 监听时跳过命中测试和 JS 派发，默认按 passive 处理。

## 四、未完成与未验证
- **GPU 实际耗时（未验证）：** 分块和不分块两种方式下，每帧滚动的 draw calls、提交时间和 GPU 时间都还没测。
  - 已经在 `tools/Shone.Html5.GpuProbe` 加了 `--site-profile <url>` 模式（新文件 `SiteProfile.cs`，并在 csproj 里链接了 LiveHost、StaticPageRenderer、PageProfile 三个源文件），但没有编译成功。
  - 原因是 `LayoutTree.cs` 正在被你同时修改，编译时 `MeasureRuby` 等还未定义。
  - 另外，按原计划 `Shone.Html5.Core.csproj` 还需要加一条 `InternalsVisibleTo Shone.Html5.GpuProbe`，这一步还没做，编译可能还会因此报错。
- **加载全过程的累计样式/布局耗时（未验证）：** 统计已经加上，但还没跑过。
- **与系统 WebView 同条件对照（未验证）：** 没有做。

## 五、对仓库的改动（均未提交）
- **`Program.cs` 被我误还原后重建：** 我曾误用 `git checkout` 还原了 `tools/Shone.Html5View.SiteCompare/Program.cs`，丢掉了你未提交的改动，随后按之前读到的内容重建：
  - 恢复了 `using Jaunt;`；
  - 恢复了 `JsException` 的 JS 堆栈输出。

  重建后行数统计与原来一致，但 `using` 的位置可能和原来不同，**请核对这个文件**。
- **`LayoutTree.cs` 诊断计时：** 加了 `StyleTicks`、`LayoutTicks`、`RevealTicks` 三个计时字段，并把 `RevealViewport` 拆成计时包装加 `RevealViewportCore`。不改变行为。
- **`Shone.Html5.Core.csproj`：** 加了 `InternalsVisibleTo Shone.Html5View.SiteCompare`。
- **`tools/Shared/StaticPageRenderer.cs`：** `RenderLive` 新增一个可选的 `inspect` 回调参数。
- **SiteCompare 剖析工具：**
  - 新文件 `tools/Shone.Html5View.SiteCompare/PageProfile.cs`；
  - 新增 `--profile` 参数，在 `Program.cs` 里；
  - 新增测试站点配置 `artifacts/profile/sina.json`。
- **GpuProbe：** `SiteProfile.cs`、对 `Program.cs` 和 csproj 的改动，同上一节。

不需要这些诊断代码时可以删掉。如果要继续，我的建议是：等 `LayoutTree.cs` 改完、补上那条 `InternalsVisibleTo` 后，先跑通 GPU 测量，再决定走方案 A 还是方案 B。