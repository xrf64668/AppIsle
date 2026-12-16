# 智能安装适配说明

[内置清单](../src/AppIsle.Core/InstallerCatalog.cs)固定每个版本的 x64 与 ARM64 文件、SHA-256、允许跳转的域名和安装参数。更换安装包时要同时复核两个架构、授权范围、安装器选项和预期主程序。当前版本不读取用户输入的下载链接或命令行，不自动跟随新版本。

| 软件 | 版本和文件摘要依据 | 指定位置 | 核对文件 |
|---|---|---|---|
| 7-Zip | [26.06 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml) | [EXE 的 /D 选项](https://www.7-zip.org/faq.html) | `7zFM.exe` |
| SumatraPDF | [3.6.1 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/s/SumatraPDF/SumatraPDF/3.6.1/SumatraPDF.SumatraPDF.installer.yaml) | [当前用户安装和 -d 参数](https://www.sumatrapdfreader.org/docs/Installer-cmd-line-arguments) | `SumatraPDF.exe` |
| Python | [3.14.11 清单](https://github.com/microsoft/winget-pkgs/blob/master/manifests/p/Python/Python/3/14/3.14.11/Python.Python.3.14.installer.yaml) | [传统 Windows 安装器的 TargetDir 和当前用户默认目录](https://docs.python.org/3.14/using/windows.html) | `python.exe` |
| VS Code | 微软用户版更新元数据 [x64](https://update.code.visualstudio.com/api/update/win32-x64-user/stable/latest) 和 [ARM64](https://update.code.visualstudio.com/api/update/win32-arm64-user/stable/latest)，本次固定 1.151.0 | [安装脚本](https://github.com/microsoft/vscode/blob/b0a88f1ae0e77a6c2f8c67a67ff4f514ab307a97/build/win32/code.iss) 和 [Inno Setup 的 /DIR 参数](https://jrsoftware.org/ishelp/topic_setupcmdline.htm) | `Code.exe` |

## 验证

- `dotnet run --project tests/AppIsle.Tests -c Release` 执行离线测试。子进程只回显参数。模拟安装在临时目录中写入测试标记，检查规则、注册信息、失败状态与 SQLite 持久化。
- `dotnet run --project tests/AppIsle.Tests -c Release -- --check-installers` 是可选的联网检查，会下载并校验八个官方文件，随后释放并清理临时包。此检查不会执行安装器。
- 客户端 `--smoke-test` 和 `--test-ui` 禁止真实智能安装。前者通过隔离数据库和模拟记录检查确认弹窗、进度与结果。测试数据与截图不能作为真机安装成功的依据。
- 实机验收应使用干净的 Windows 测试环境，分别核对包含空格和中文的目录、拒绝管理员授权、重启提示、安装后登记位置与可执行文件。安装器可能忽略参数或写入额外目录，归屿会展示核对结果，不执行未经确认的修复。
