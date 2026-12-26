# Html5View.AwAUI

Html5View.AwAUI 是基于 AwAUI 的轻量化 HTML5 浏览组件，可嵌入 AwAUI 桌面应用，用于显示 HTML 文档并处理页面脚本、样式和用户交互。它包含自定义 HTML 渲染路径；仓库中的浏览器 Demo 另提供系统 WebView 对照入口。

> 本项目当前以仓库源码形式提供，项目未配置为可打包发布的 NuGet 包。集成前请先确认目标应用使用兼容的 AwAUI 版本和运行环境。
> 项目使用了扩展版Jaunt.X（https://github.com/shonescript/Jaunt.X，相对主库补充Html5兼容性），暂时需要以git submodule形式嵌入项目，后续扩展合并进Jaunt主库后将改为nuget Jaunt。

## 项目背景
最初在 ShoneScript（https://github.com/shonescript/ShoneScript）项目中，为了给各种脚本（如ShoneJs, ShonePy等）提供宿主，做了一个轻量化浏览组件 ShoneHtml，可以对接显示各种脚本，而不单单 javascript 。
随着项目进展，为了提高 javascript 解析运行能力，又接进去 ClearScript V8 和 Jaunt 引擎，还添加了 WebView 渲染模式，从而形成了轻量化浏览器原型，实现了 Html5 常用的 html + css + javascript 特性，经过测试兼容标准可达到 60% 左右。 
目前，.net 领域很少有纯托管的浏览器组件，基本上都是使用基于 WebView2 的各种 UI框架包装组件。这些组件背后，都将调用系统的 Edge 或 Chrome 等浏览器，跨进程实现网页浏览。每开一个网页就会耗几十M的内存，同时浏览过程会缓存大量临时文件。为了减少内存和硬盘，提升进程内网页的交互体验和定制扩展能力，个人感觉很有必要开发一个轻量化浏览器。
最终基于 AwAUI 和 Jaunt，对ShoneHtml 进行重构和简化，开发了支持AOT的轻量化浏览组件 Html5View.AwAUI，可以满足常规网页的快速浏览和交互。

## 运行示例

桌面 Demo 位于 `samples/Shone.DemoBrowser`。示例面向 Windows x64，使用硬件 D3D11 和 WebView2；先初始化仓库子模块，再启动：

```powershell
git submodule update --init --recursive
dotnet run --project samples/Shone.DemoBrowser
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
