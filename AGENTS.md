# Shone.Html5View 开发规则

按 [开发方案](docs/Html5View开发方案.md) v0.7 执行。v0.7 以可信网络为默认运行环境；涉及项目边界、依赖、架构主路径或验收门槛的变更，须先修订方案并获负责人批准。

## 约束

- 只修改本仓库。`ShoneScript`、`ShoneHtml` 仅作兼容性参考，不复制、移植、链接或引用其代码、二进制、测试资产或生成物；AwAUI、SimdCodecs 源码目录只读。
- 控件位于 `Shone` 项目，控件命名空间为 `Shone.Html5View`，其他自有类型使用 `Shone.Html5`。
- 仅允许 .NET SDK/BCL、平台工具、AwAUI、`Sdcb.SimdCodecs.*`、`external/Jaunt.X` 及其锁定的必要依赖；禁用本地 DLL 和额外测试框架。审查还原图、发布物和许可。
- `src/Shone.Html5View/Canvas2D/` 中已导入的 AwAUI Canvas2D 文件是唯一源码例外，本地维护并保留 MIT 声明。

## 实现基线

- 保持 Jaunt.X 单引擎、单一 DOM、增量布局、保序 GPU 合批、裁剪和 NativeAOT 兼容；WebView 只作独立对照，不成为运行依赖。
- 面向可信网络时，脚本、外站资源与导航、跨域请求默认启用。宿主可显式收紧权限；文件系统、进程和其他原生能力仍须由宿主提供，进程内实现不宣称为安全沙箱。
- 资源、任务、缓存和嵌套文档保持有界；异步结果校验代次，卸载时取消任务并释放资源。

## 验证

每项行为覆盖正例、反例和动态变更；未测项目明确标为未验证。需要时记录像素差异、实际 GPU draws、断批原因、分配和尾延迟，并与同条件系统 WebView 对照。

从仓库根目录执行：

```sh
git submodule update --init --recursive
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
```

Windows x64 使用 `Verify-G4.cmd`，单项检查使用 `dotnet run -c Release --project tests/Shone.Html5.Checks -- --g4-grid` 等显式参数；不以空的 `dotnet test` 代替。NativeAOT 在隔离副本验证，避免改写锁文件。
