# Html5View.AwAUI

Html5View.AwAUI 是基于 AwAUI 的纯C#轻量化 HTML5 浏览组件，可嵌入 AwAUI 桌面应用，用于显示 HTML 文档并处理页面脚本、样式和用户交互。它包含自定义 HTML 渲染路径；仓库中的浏览器 Demo 另提供系统 WebView 对照入口。
<img width="1001" height="890" alt="image" src="https://github.com/user-attachments/assets/4cf21d46-0cae-4419-bed3-a243080fb66f" />
> 本项目当前以仓库源码形式提供，项目未配置为可打包发布的 NuGet 包。集成前请先确认目标应用使用兼容的 AwAUI 版本和运行环境。
> 项目使用了扩展版Jaunt.X（https://github.com/shonescript/Jaunt.X，相对主库补充Html5兼容性），暂时需要以git submodule形式嵌入项目，后续扩展若合并进Jaunt主库后将改为nuget Jaunt。

## 项目背景
最初在 ShoneScript（https://github.com/shonescript/ShoneScript）项目中，为了给各种脚本（如ShoneJs, ShonePy等）提供宿主，做了一个轻量化浏览组件 ShoneHtml，可以对接显示各种脚本，而不单单 javascript 。
随着项目进展，为了提高 javascript 解析运行能力，又接进去 ClearScript V8 和 Jaunt 引擎，还添加了 WebView 渲染模式，从而形成了轻量化浏览器原型，实现了 Html5 常用的 html + css + javascript 特性，经过测试兼容标准可达到 60% 左右。 
目前，.net 领域很少有纯托管的浏览器组件，基本上都是使用基于 WebView2 的各种 UI框架包装组件。这些组件背后，都将调用系统的 Edge 或 Chrome 等浏览器，跨进程实现网页浏览。每开一个网页就会耗几十M的内存，同时浏览过程会缓存大量临时文件。为了减少内存和硬盘，提升进程内网页的交互体验和定制扩展能力，个人感觉很有必要开发一个轻量化浏览器。
最终基于 AwAUI 和 Jaunt，对ShoneHtml 进行重构和简化，开发了支持AOT的轻量化浏览组件 Html5View.AwAUI，可以满足常规网页的快速浏览和交互。

## 性能提升
经过架构和实现的优化，相比原型项目ShoneHtml已有大幅性能提升。
开发者本机测试，Html5View DEBUG版(JIT)在渲染鱼缸测试页时帧率可达 20 帧左右，比原型 4 帧左右提升了数倍。
Html5View 还支持AOT版，带 WebView 双渲染引擎模式的 DemoBrowser 发布大小为 27M，在渲染鱼缸测试页时帧率可达 60 帧。

## Html5View 系列组件关系

当前源码中的类名是 `Html5View`、`Html5Viewer`；桌面示例组件名为 `DemoBrowser`，没有单独的 `DemoViewer` 类。

| 组件 | 功能与用途 | 跨平台 | 双引擎 | 弹出窗口 | 工具栏／菜单 |
| --- | --- | --- | --- | --- | --- |
| `Html5View` | 基础视图，嵌入 AwAUI 界面以渲染 HTML 并处理页面交互 | 可嵌入兼容的 AwAUI 宿主，不绑定 Windows | 否，仅自研引擎 | 不负责创建窗口 | 无 |
| `Html5Viewer` | 内部使用 `Html5View`，提供文档加载和导航请求事件 | 同 `Html5View` | 否，仅自研引擎 | 仅通知宿主，由宿主决定是否打开 | 无 |
| `WebViewer` | 在 `Html5Viewer` 上增加浏览器界面和引擎切换；自研模式的外部导航由宿主处理 | 仓库中的浏览器项目面向 Windows | 是，自研引擎／系统 WebView | 自研模式仅通知宿主，不自动开窗 | 默认有，可关闭；含地址栏和常用网站菜单 |
| `WebDialog` | 承载弹出页面的非模态窗口，内容区使用 `Html5Viewer` | 随浏览器项目，面向 Windows | 否，仅自研引擎 | 本身就是弹窗，也可处理子弹窗请求 | 无 |
| `WebBrowser` | 在 `WebViewer` 上接入页面加载和弹窗处理，用于浏览本地示例及受信任的网页 | 随浏览器项目，面向 Windows | 是，继承自 `WebViewer` | 自研模式下通过 `WebDialog` 打开符合宿主策略的弹窗 | 继承自 `WebViewer`，默认开启 |
| `DemoBrowser`（示例组件） | 在 `WebBrowser` 上加入内置示例页，用于演示页面渲染和交互 | 示例面向 Windows x64 | 是，自研引擎／WebView2 | 继承 `WebBrowser` 的自研模式弹窗处理 | 有，额外提供示例页切换按钮 |

下图中，空心三角表示继承，实心菱形表示内部组合，虚线箭头表示间接使用。

```mermaid
classDiagram
    Component <|-- Html5View
    Component <|-- Html5Viewer
    Html5Viewer <|-- WebViewer
    WebViewer <|-- WebBrowser
    WebBrowser <|-- DemoBrowser
    Html5Viewer *-- Html5View : 渲染文档
    WebDialog *-- Html5Viewer : 承载弹窗内容
    WebBrowser ..> WebDialog : 通过 BrowserPageHost 创建
```

## 主题与自定义样式

`Html5View`、`Html5Viewer`、`WebViewer` 和 `WebBrowser` 默认随 AwAUI 宿主切换浅色、深色和高对比度。设置实例的 `ThemeStyle` 可以局部覆盖 AwAUI CSS 变量，也可以通过 `color-scheme` 固定配色。运行时修改立即应用，当前页面无需重新加载。

```csharp
using Shone;

// 只调整圆角和间距，配色继续跟随系统。
var browser = new WebBrowser { ThemeStyle = "--html5-radius:8px;--html5-gap:8px;" };

// 固定深色，并成对指定页面底色和文字色。
browser.ThemeStyle = "color-scheme:dark;--html5-canvas:#182334;--html5-text:#eef5ff;";
browser.ThemeStyle = null; // 恢复宿主主题
```

| 区域 | 可覆盖的 CSS 变量 |
| --- | --- |
| 页面和滚动条 | `--html5-canvas`、`--html5-text`、`--html5-scroll-track`、`--html5-scroll-thumb` |
| 工具栏和状态栏 | `--html5-chrome`、`--html5-chrome-text`、`--html5-gap`、`--html5-padding`、`--html5-status-size` |
| 按钮和输入框 | `--html5-control`、`--html5-control-text`、`--html5-field`、`--html5-field-text`、`--html5-hover`、`--html5-pressed` |
| 菜单和对话框 | `--html5-surface`、`--html5-surface-text`、`--html5-muted`、`--html5-error` |
| 边框和强调色 | `--html5-border`、`--html5-radius`、`--html5-accent`、`--html5-accent-text` |

菜单使用当前实例的样式。`WebDialog` 和配套对话框在创建时继承打开它们的实例设置。自研引擎把页面配色用作默认值，并保留网页明确指定的颜色。页面可使用 `color-scheme: light dark`、`Canvas`、`CanvasText`、`light-dark()` 和 `prefers-color-scheme` 响应主题变化。系统 WebView2 内的网页配色由 WebView2 管理。

## 运行示例

桌面 Demo 位于 `samples/Shone.DemoBrowser`。示例面向 Windows x64，使用硬件 D3D11 和 WebView2；先初始化仓库子模块，再启动：

```powershell
git submodule update --init --recursive
dotnet run --project samples/Shone.DemoBrowser/Shone.DemoBrowser.csproj
```

Demo 包含本地 HTML 页面和浏览器界面，可用于体验页面渲染与交互。界面中的网络页面加载由 Demo 自身的宿主实现负责；它不是可直接用于生产环境的通用网络策略配置。

## 在 AwAUI 应用中显示 HTML

### 使用 Html5View

将 `Html5View` 放入 AwAUI 组件树，并通过 `Html` 提供初始文档：

```csharp
using AwAUI.UI;
using Shone;

var view = new Html5View
{
    Html = """
        <!doctype html>
        <html lang="zh-CN">
          <body>
            <h1>你好，Html5View</h1>
            <button onclick="this.textContent = '已点击'">点击</button>
          </body>
        </html>
        """
};

// 将 view 作为 AwAUI 界面中的一个组件使用。
```

`Html5View` 适合由应用直接提供 HTML 或 `HtmlDocument` 的场景。这里的 HTML 按可信内容处理，页面脚本会在应用进程中执行。

### 使用 Html5Viewer

`Html5Viewer` 提供文档装载入口以及导航和弹窗请求事件，适合由宿主接入自身的页面与窗口策略：

```csharp
var viewer = new Html5Viewer();
viewer.LoadHtml("<h1>应用提供的内容</h1>");

viewer.NavigationRequested += request =>
{
    // 按应用策略处理 request.Address、request.Method 和 request.Body，
    // 获取并验证内容后，再由宿主决定是否装载。
};

viewer.PopupRequested += address =>
{
    // 由应用决定是否创建新视图或拒绝弹窗。
};

// 将 viewer 作为 AwAUI 界面中的一个组件使用。
```

宿主若要处理外部导航，需要自行提供网络传输、重定向及内容安全策略。不要因为页面能发出导航请求，就将其视为已具备完整的通用浏览器网络能力。

## 可信与非可信内容

- `Html5View.Html` 和 `Html5Viewer.LoadHtml(html)` 默认按可信 HTML 处理；`LoadHtml` 也可显式传入 `trusted` 参数。
- 可信文档可执行脚本，并可触发资源、导航等请求；请求的传输和放行策略由宿主负责。脚本在应用进程中运行，**不构成安全沙箱**。只对可信来源启用此模式。
- 对不可信 HTML，可使用 `Html5Viewer.LoadUntrustedHtml(html)`；也可通过 `HtmlDocument.ParseUntrusted(html)` 创建惰性文档后交给 `Html5View.Document`。非可信模式不启用脚本或资源访问。
- 弹窗通过 `PopupRequested` / `NamedPopupRequested` 通知宿主；是否打开以及如何打开由宿主决定。

## 相关目录

- `src/Shone.Html5View/`：可嵌入的 HTML 视图实现。
- `src/Shone.Html5/`：HTML 文档与页面基础能力。
- `src/Shone.WebBrowser/`：仓库浏览器宿主实现。
- `samples/Shone.DemoBrowser/`：桌面示例应用。

更多设计与项目约束参见 [开发方案](docs/Html5View开发方案.md)。
