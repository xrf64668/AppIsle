# 智能安装适配说明

[内置清单](../src/AppIsle.Core/InstallerCatalog.cs)保存 x64 与 ARM64 文件、SHA-256、允许跳转的域名和安装参数。Git 通过官网核对稳定版，其他内置安装规则固定版本。更换安装包时要同时复核两个架构、授权范围、安装器选项和预期主程序。客户端不会执行用户输入的下载链接或命令行。

| 软件 | 版本和文件摘要依据 | 指定位置 | 核对文件 |
|---|---|---|---|
| Git for Windows | [官网](https://gitforwindows.org/)和 [2.56.1.windows.2 基准发布页](https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2) | [无人值守安装](https://gitforwindows.org/silent-or-unattended-installation.html)的 `/DIR` 与 `/o:PathOption=BashOnly` | `git-bash.exe` |
| 7-Zip | [26.06 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml) | [EXE 的 /D 选项](https://www.7-zip.org/faq.html) | `7zFM.exe` |
| SumatraPDF | [3.6.1 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/s/SumatraPDF/SumatraPDF/3.6.1/SumatraPDF.SumatraPDF.installer.yaml) | [当前用户安装和 -d 参数](https://www.sumatrapdfreader.org/docs/Installer-cmd-line-arguments) | `SumatraPDF.exe` |
| Python | [3.14.11 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/p/Python/Python/3/14/3.14.11/Python.Python.3.14.installer.yaml) | [传统 Windows 安装器的 TargetDir 和当前用户默认目录](https://docs.python.org/3.14/using/windows.html) | `python.exe` |
| VS Code | 微软用户版更新元数据 [x64](https://update.code.visualstudio.com/api/update/win32-x64-user/stable/latest) 和 [ARM64](https://update.code.visualstudio.com/api/update/win32-arm64-user/stable/latest)，本次固定 1.151.0 | [安装脚本](https://github.com/microsoft/vscode/blob/b0a88f1ae0e77a6c2f8c67a67ff4f514ab307a97/build/win32/code.iss) 和 [Inno Setup 的 /DIR 参数](https://jrsoftware.org/ishelp/topic_setupcmdline.htm) | `Code.exe` |

## 动态来源

- [Git 官网解析](../src/AppIsle.Core/GitWebsite.cs)只读取官网链接给出的正式标签和对应的 git-for-windows/git 发布信息。拒绝草稿、预发布、低于内置基准或本次会话已知版本的发布、同版本不同摘要和文件名异常的安装包。用户确认后才在目标目录或其父目录测试写权限，减少无权限时被安装器改到默认位置的风险。
- [联网查询](../src/AppIsle.Core/OnlineCatalog.cs)核对本机 winget 源标识及地址后，用 [search](https://learn.microsoft.com/windows/package-manager/winget/search) 查名称，用 [show](https://learn.microsoft.com/windows/package-manager/winget/show) 查精确 ID 和本机架构。依赖 `--output-locale en-US`。只在用户发起查询后读取资料，清单中没有的项目无法通过该渠道检索。社区条目中的发布者、网址和摘要都来自同一软件源，摘要只能校验文件一致性。
- WinGet 可能优先返回便携 ZIP。归屿会再按相同 ID、版本和架构查询 `--installer-type inno`，只在名称、发布者、主页和许可链接一致且候选项带 HTTPS EXE 和有效 SHA-256 时选用。下载和安装都固定该类型并重新比对完整发行资料。以 [Sublime Text](https://www.sublimetext.com/download) 为例，x64 的 `SublimeHQ.SublimeText.4` 可提供独立安装器，完成后按 Windows 登记及 `sublime_text.exe` 核对。其他架构取决于软件源是否提供对应包。
- 保存文件调用 [download](https://learn.microsoft.com/windows/package-manager/winget/download)，归屿再校验一次摘要。通用安装使用 [install](https://learn.microsoft.com/windows/package-manager/winget/install) 的 `--installer-type` 和 `--location`，限定精确 ID、版本、架构和源，由 WinGet 自行下载并校验。两条路径都会在执行前重新读取条目，资料变化时需重新确认。遇到需额外许可或依赖的项目请查看主页。不会运行用户事先保存的文件。

### 通用识别与本地复用

- 按 WinGet 的[已知安装类型和默认目录参数](https://github.com/microsoft/winget-cli/blob/master/src/AppInstallerCommonCore/Manifest/ManifestCommon.cpp)识别 Inno Setup、NSIS、MSI、WiX MSI 和 WiX Burn。类型须与 EXE 或 MSI 后缀对应。再次校验来源和版本后交给 WinGet 处理，不给未知 EXE 拼接静默参数。安装器支持程度各异，新增的四类需要在本次确认中明确接受目录风险。
- 只有前述内置规则会复用「下载中心」记录或手动识别的本地安装包。软件、架构、版本和当前官方 SHA-256 都要匹配，文件来自不含链接的本机目录。归屿在独立临时目录复核副本摘要，保持只读锁直到安装器退出。缺失、损坏、无法读取时从原批准来源重新下载。
- 本地格式提示只检查头部及前 8 MiB 的特征，包括 [NSIS 文件头](https://github.com/kichik/nsis/blob/master/Source/exehead/fileform.h) 和 [Inno Setup 数据标记](https://github.com/jrsoftware/issrc/blob/main/Projects/Src/Shared.Struct.pas)。特征可能缺失或被模仿，不能证明来源。文件摘要计算覆盖整个文件。识别过程不执行、不上传文件。
- WinGet 安装进程仅等待其退出码，不等待后台子程序释放输出管道。命令行查询和下载仍读取输出。安装记录使用独立阶段时间戳，已有历史缺少时间戳时不推算。

## 验证

- 进度监测在后台读取当前任务目录，检测到程序后才间隔检查系统登记。观测结果只用于展示，不写入最终状态。完成核验仍要求安装器成功退出、唯一匹配的登记信息和预期位置的程序文件。测试窗口使用隔离的临时文件模拟运行中的任务，不会启动安装器。
- `dotnet run --project tests/AppIsle.Tests -c Release` 执行离线测试。子进程只回显参数。模拟安装在临时目录中写入测试标记，检查规则、注册信息、失败状态与 SQLite 持久化。
- `dotnet run --project tests/AppIsle.Tests -c Release -- --check-installers` 是可选的联网检查，会下载并校验十个内置文件，随后释放并清理临时包。此检查不会执行安装器。
- `dotnet run --project tests/AppIsle.Tests -c Release -- --check-online` 比对 Git 当前架构的发布摘要与社区清单，在 x64 上检查微信、OBS、VLC 和 Node.js 类型，下载核验 Git 的两个架构、Notepad++ 和 x64 上的 Sublime Text 安装版，并测试 Git 本地复用。桌面应用的 `--smoke-test --check-online` 额外检查 Git、Sublime Text（x64）和 WizTree 搜索、来源和路径预览，不执行安装。
- 客户端 `--smoke-test` 和 `--test-ui` 禁止真实智能安装。前者通过隔离数据库和模拟记录检查确认弹窗、进度与结果。测试数据与截图不能作为真机安装成功的依据。
- 实机验收应使用干净的 Windows 测试环境，分别核对包含空格和中文的目录、拒绝管理员授权、重启提示、安装后登记位置与可执行文件。安装器可能忽略参数或写入额外目录，归屿会展示核对结果，不执行未经确认的修复。
