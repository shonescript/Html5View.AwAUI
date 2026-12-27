# Shone.Html5View 开发规则 v1.0

遵循[开发方案 v1.0](docs/Html5View开发方案.md)。当前阶段为 G1–G4 回归与验证。变更项目边界、依赖范围、权限基线、架构主路径或验收门槛前，先修订方案并取得负责人批准。

## 修改范围

- 只修改本仓库。AwAUI、SimdCodecs 源码只读。唯一源码例外是已导入 `src/Shone.Html5View/Canvas/` 的 AwAUI 文件，在仓库内维护并保留 MIT 声明。
- `ShoneScript`、`ShoneHtml` 仅作兼容性参考，禁止复制、移植、链接或引用其代码、二进制、测试资产及生成物。
- 仅使用 .NET SDK/BCL、平台工具、AwAUI、`Sdcb.SimdCodecs.*`、`external/Jaunt.X` 及锁定的必要依赖。仅 `Shone.Html5View` 可直接引用 `SharpH26X` 0.5.0，其必要依赖 `SharpMP4Common` 0.5.0 及下游传递引用范围见开发方案。禁用本地 DLL 和额外测试框架。核对还原图、发布物和许可。

## 构建与回归

在 Windows x64 仓库根目录执行，使用硬件 D3D11 和 WebView2。

```powershell
git submodule update --init --recursive
.\Verify-G4.cmd
```

脚本依次执行 G1–G4，包含锁定还原和 Release 构建。单独构建或定位失败时使用显式入口。

```powershell
dotnet restore Html5View.slnx --locked-mode
dotnet build Html5View.slnx -c Release --no-restore
dotnet run -c Release --no-build --project tests/Shone.Html5.Checks -- --g4-grid
```

脚本遇错即停。按 `artifacts/` 中的日志区分实现缺陷、过期预期和环境问题，修复后重跑相关检查和完整链路。记录命令、环境、证据路径及未验证项。单项通过或空的 `dotnet test` 不能替代完整回归。裁剪与 NativeAOT 在隔离副本中验证，避免改写锁文件。

Windows x64 发布预检使用 `.\Verify-G3Release.cmd`，脚本自动创建副本。无参数运行后若返回 2，核对 `STATUS.txt` 和各子命令退出码，区分预检结果与尚缺的发布验收证据。详见 [NativeAOT 验证记录](docs/Html5View%20NativeAOT验证记录.md)。
