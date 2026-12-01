# 开发与构建

更新日期：2026-12-01。

## 前置环境

- Windows 11 x64 是本次目标验收平台；其他架构的构建配置存在，但运行支持未验证。
- .NET SDK 10，目标框架为 `net10.0-windows10.0.19041.0`。以仓库 `global.json` 为准选择 SDK。
- WPF 桌面开发工作负载/Windows Desktop targeting pack，以及项目所需 Windows SDK。WPF 工程使用 .NET SDK 构建，不需要 Windows App SDK 或 WinUI MSBuild targets。
- 根项目通过 `NuGet.Config` 使用 `https://api.nuget.org/v3/index.json`。
- 依赖版本以 `Directory.Packages.props` 为准；不要从旧文档推断版本。

## 构建

从仓库根目录在 PowerShell 执行。为每次构建选择新的根目录 `build/` 子目录；`ArtifactsPath` 将中间产物放在该目录中。

```powershell
$buildRoot = Join-Path (Get-Location) 'build\wpf-rewrite\development-01'
$artifacts = Join-Path $buildRoot 'artifacts'
if (Test-Path -LiteralPath $buildRoot) { throw '构建目录已存在，请选择新目录' }
New-Item -ItemType Directory -Path $buildRoot | Out-Null
dotnet build popotranslation.slnx --configuration Debug --property:Platform=x64 "--property:ArtifactsPath=$artifacts"
if ($LASTEXITCODE -ne 0) { throw '解决方案构建失败' }
```

发布 profile 不设置 `ArtifactsPath`：profile 在 SDK props 已导入后加载，写入该属性可能无法影响 `obj` 和早期输出目录。使用 profile 时应在命令行显式传入，命令行属性会在项目求值前生效：

```powershell
$buildRoot = Join-Path (Get-Location) 'build\wpf-rewrite\publish-x64-01'
$artifacts = Join-Path $buildRoot 'artifacts'
$publish = Join-Path $buildRoot 'publish'
if (Test-Path -LiteralPath $buildRoot) { throw '发布目录已存在，请选择新目录' }
New-Item -ItemType Directory -Path $buildRoot | Out-Null
dotnet publish popotranslation.csproj --configuration Release --property:Platform=x64 --property:PublishProfile=win-x64 "--property:ArtifactsPath=$artifacts" --output $publish
if ($LASTEXITCODE -ne 0) { throw '发布失败' }
```

x64 发布 profile 为 `Properties/PublishProfiles/win-x64.pubxml`；x86 与 ARM64 profile 分别映射对应 Platform/RID，仅保留构建配置，未完成对应架构运行验收。

## 运行

在 Visual Studio 中打开 `popotranslation.slnx`，选择 `x64`，启动 `popotranslation` 项目。程序启动后从托盘打开设置，填写服务类型、模型、API Key、目标语言，保存后在输入框中连续按三次空格。可在设置页通过按键录制备用选区和整框快捷键。WPF 重写的桌面运行、真实服务连接和目标应用兼容性仍须按发布检查清单验收。

首次运行前应确保：

- 已保存至少一个服务配置和密钥；没有密钥时不会发起翻译。
- 备用快捷键被占用不会阻止保存；连续三次空格仍可使用。
- 输入框是支持的焦点控件。密码框、只读控件、无法确认身份的控件会被拒绝。
- QQ、微信、Discord、Telegram 使用剪贴板兼容路径时会短暂占用剪贴板；剪贴板含图片/文件时会保存并尝试恢复。
- 终端中三次空格被禁用；请选中文本后使用选区备用快捷键。

## 测试

以下命令分别执行，失败时停止并检查对应退出码。每条命令均为独立运行示例，创建全新的根目录并传入 `ArtifactsPath`。

```powershell
$buildRoot = Join-Path (Get-Location) 'build\wpf-rewrite\tests-core-01'
$artifacts = Join-Path $buildRoot 'artifacts'
if (Test-Path -LiteralPath $buildRoot) { throw '测试目录已存在，请选择新目录' }
New-Item -ItemType Directory -Path $buildRoot | Out-Null
dotnet test tests/PopoTranslation.Core.Tests/PopoTranslation.Core.Tests.csproj --configuration Debug "--property:ArtifactsPath=$artifacts"
if ($LASTEXITCODE -ne 0) { throw 'Core 测试失败' }
```

Infrastructure、Providers 测试分别将项目路径替换为对应的 `tests/PopoTranslation.Infrastructure.Tests/PopoTranslation.Infrastructure.Tests.csproj`、`tests/PopoTranslation.Providers.Tests/PopoTranslation.Providers.Tests.csproj`，并为每次执行改用新目录。

WPF 契约检查是独立 STA 可执行检查。先构建，再运行本次 `ArtifactsPath` 下生成的 exe；不要假设 `dotnet run` 会选择自定义路径中的产物。`tests/PopoTranslation.Windows.Tests` 会使用生产日志路径并可能轮转日志；完整执行只放在隔离测试账户或 CI runner。本机默认仅编译该工程。所有自动检查都不能代替真实桌面、输入法、服务和目标应用验收。

Python 检查不产生项目构建产物：

```powershell
python -I -B -m unittest discover -s scripts -p 'test_*.py' -v
python -I -B -m unittest discover -s tests -p 'test_*.py' -v
```

Providers 测试使用本机模拟 HTTP 传输，不会发送真实 AI 请求。Windows 测试是零 NuGet 依赖的可执行检查，不是 `dotnet test` 项目。

## 当前限制

- 自动回填仅保守支持标准 Win32 单行、可写、非密码 `Edit` 控件；其他控件转手动复制。
- 选区可以读取，但选区替换仍转手动；多行和富文本控件通常只能读取，不能自动写回。
- 输入法组合状态无法通用确认；中文输入法、管理员窗口、浏览器、Electron、微信/QQ 等目标需要逐个实测。
- 托盘通知可能被系统抑制；结果可从设置页的结果区复制。
- 修改配置与密钥不是跨文件事务；保存失败时不会覆盖旧设置，但极端情况下可能需要重新输入密钥。
- 真实 AI 调用、WPF 桌面行为和干净机器发布尚未完成验收；发布前需按 `docs/release-checklist.md` 人工验证。
- 参考：[Microsoft .NET SDK 文档](https://learn.microsoft.com/dotnet/core/deploying/)、[WPF 桌面 SDK MSBuild 属性](https://learn.microsoft.com/dotnet/core/project-sdk/msbuild-props-desktop)。发布参数已于 2026-12-01 通过 Context7 `/dotnet/sdk` 查证；本项目固定使用 .NET 10。
