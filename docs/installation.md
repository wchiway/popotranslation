# Windows EXE 安装包构建

更新日期：2026-12-01。项目的主要安装器是 Inno Setup 生成的 x64 EXE；WiX MSI 项目是尚未验收的替代链路，不代表可分发或升级兼容。WPF 分支的自动构建与安装/启动/卸载 CI 门禁已配置，尚未完成真实干净机器或旧版升级验收。

Inno Setup 的安装默认按当前用户安装，安装对话框仍允许选择所有用户。安装完成页提供启动选项。安装器使用固定 AppId；自启动卸载清理和更新器 `/UPDATE=1` 等契约保留。安装路径、升级行为、卸载和旧数据兼容仍需按发布检查清单实测。

用户数据不由安装器管理：首次使用时默认位于 `%USERPROFILE%\.PopoTranslation`；若 `%LOCALAPPDATA%\PopoTranslation` 已存在，则继续使用旧目录，即使新目录也存在。安装、卸载不会主动迁移或删除这两处数据。不要将个人数据放进应用安装目录。

## 构建

需要 Windows、.NET 10 SDK、Windows Desktop targeting pack/Windows SDK、NuGet 依赖和 Inno Setup 7.1.0 编译器。官方 [Inno Setup 下载页](https://jrsoftware.org/isdl.php)提供安装器及签名验证说明。编译器自身可按官方文档使用 `/PORTABLE=1 /CURRENTUSER /NOICONS /TASKS=` 部署到独立目录；商业使用请查看官方许可。

以下命令从仓库根目录执行。发布和中间产物写入 `build/` 下的新目录；目录已存在时请使用新名称。不要把安装器生成的 exe 安装到当前生产环境作为验收。

```powershell
$buildRoot = Join-Path (Get-Location) 'build\wpf-rewrite\publish-01'
$publish = Join-Path $buildRoot 'publish'
$artifacts = Join-Path $buildRoot 'artifacts'
if (Test-Path -LiteralPath $buildRoot) { throw '构建目录已存在，请选择新目录' }
New-Item -ItemType Directory -Path $buildRoot | Out-Null
dotnet publish popotranslation.csproj --configuration Release --runtime win-x64 --self-contained true --property:Platform=x64 --property:PublishSingleFile=false --property:PublishTrimmed=false "--property:ArtifactsPath=$artifacts" --output $publish
if ($LASTEXITCODE -ne 0) { throw '发布失败' }
```

该命令针对 .NET 10 使用 `dotnet publish`、`win-x64` 和 .NET 自包含发布；不设置 Windows App SDK 自包含选项。应用保持非单文件且不裁剪。项目当前启用 ReadyToRun；业务 SDK 和 JSON 程序集排除在 ReadyToRun 编译之外。产物内容、运行时依赖和安全文件须在打包前检查。

准备新的安装包输出目录，再调用 Inno Setup 编译器：

```powershell
$iscc = '<Inno Setup 安装目录>\ISCC.exe' # 替换为本机编译器路径
$output = Join-Path $buildRoot 'setup-output'
$version = '1.0.2'
if (Test-Path -LiteralPath $output) { throw '输出目录已存在，请选择新目录' }
New-Item -ItemType Directory -Path $output | Out-Null
& $iscc /NI "/DPublishDir=$publish" "/DAppVersion=$version" "/O$output" .\installer\PopoTranslation.iss
if ($LASTEXITCODE -ne 0) { throw '安装包构建失败' }
```

安装包命名为 `PopoTranslation.{version}.Setup.x64.exe`。发布版本应与 `popotranslation.csproj` 中版本一致；实际发布时不要直接沿用示例版本。脚本会排除常见设置、数据库、日志、证书、环境文件及调试符号，但不能识别所有私密文件或重解析点。务必人工确认发布目录不含凭据、个人数据和其他非分发文件。

WiX 项目默认读取 `build/wpf-rewrite/publish-01`，也可显式传入 `PublishDir`。该 MSI 使用每机安装范围且目前没有完成真实验证；不要将其描述为与 Inno 安装器功能等同或支持现有安装的自动升级。

构建成功不代表可正式分发。WPF 应用与安装包尚未完成真实干净机器上的安装、运行、升级、卸载和重启验收。自包含配置也不能证明所有系统前提均已满足，仍需在目标系统验证 Visual C++ 运行库及实际 Windows API 依赖。发布门禁中的 CI 安装冒烟仅代表隔离 runner 上的自动检查，不能替代人工验收。

参考资料：

- [Inno Setup 下载和签名验证](https://jrsoftware.org/isdl.php)、[目录常量](https://jrsoftware.org/ishelp/topic_consts.htm)、[编译器参数](https://jrsoftware.org/ishelp/topic_compilercmdline.htm)、[便携安装脚本](https://github.com/jrsoftware/issrc/blob/is-7_1_0/isportable.iss)。
