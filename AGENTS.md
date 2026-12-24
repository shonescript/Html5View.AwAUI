# Shone.Html5View 开发规则

按[开发方案](docs/Html5View开发方案.md)执行。v0.6 已批准补全Html5View的功能差距，再逐项建立兼容测试断言并进行问题修复，另含 v0.5 四个测试和网页对比项目，未达标停止扩面。变更阶段、项目边界、依赖范围、架构主路径、安全模式或验收门槛，须先修订方案并获负责人明确批准。

## 仓库与依赖

- 只改本仓库。ShoneScript、ShoneHtml 仅供参考兼容Html5的完整度，不复制、移植、链接或引用其代码、二进制及测试资产。AwAUI、SimdCodecs 源码目录只读。
- 控件 `Shone.Html5View` 位于 `Shone`，示例为 `Shone.Html5View.Demo.exe`。其余自有类型统一用 `Shone.Html5`，不设子命名空间。
- 除 .NET SDK/BCL 和平台工具，仅允许 AwAUI、`Sdcb.SimdCodecs.*` NuGet、`external/Jaunt.X` 子模块及其 Acornima 1.9.1、Roslyn 生成器构建链和必要传递依赖。锁定版本，审查还原图、发布物及许可。禁用本地 DLL 和额外测试框架。子模块单独验证、提交，不擅自推送。
- 唯一源码例外是 `src/Shone.Html5View/Canvas2D/` 已导入的六个文件，源自 `D:\AwAUI\src\AwAUI.Canvas2D`（`b1b76f4f038c5f11fefbbfb2c3bd939cbf821c68`）。本地维护，不自动同步或引用原包、原工程；发布保留 MIT 声明。

## 实现与验证

- 保持 Jaunt.X 单引擎、单一 DOM、增量布局和保序 GPU 合批。WebView 仅用于独立对照。默认拒绝脚本及外部访问，保持裁剪和 NativeAOT 兼容。
- 每项行为覆盖正例、反例和动态变更。热点改动报告影响范围、分配、尾延迟、断批原因、实际 draws、像素差分及同条件 WebView 屏显结果。未测写明未验证。
- 从仓库根目录执行，首条仅首次检出需要：

```sh
git submodule update --init --recursive
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
```

Windows x64（硬件 GPU、系统 WebView2）运行 `Verify-G4.cmd`，含 G1–G3 回归，结果见 `artifacts/g4-*/`。单项用 `dotnet run -c Release --project tests/Shone.Html5.Checks -- --g4-grid` 等，不用空的 `dotnet test` 代替。NativeAOT 在隔离副本验证，避免改写锁文件。
