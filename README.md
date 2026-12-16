# 归屿 · AppIsle

Windows 11 原生应用库。把常用软件整理进不同工作空间，按用途找到开发者官网，保留原来的文件位置。

## 下载和使用

从 [GitHub Releases](https://github.com/xrf64668/AppIsle/releases) 选择对应版本。Intel 和 AMD 电脑选择 win-x64，ARM 电脑选择 win-arm64。选择 Setup.exe 获取安装版和应用内更新，或解压 Portable.zip 后运行 AppIsle.exe。预览版暂未使用代码签名证书，发布页提供 SHA-256 文件摘要。

- 单击应用查看详情，双击或用右侧按钮打开。Ctrl+K 搜索，F5 刷新，加号添加本地 EXE。支持 `vscode`、`7zip`、`jsq` 等常用写法。在应用库中搜索后转到「找软件」会保留关键词，前进和后退也会恢复搜索内容。
- 右键分组或点击分组页的「…」可重命名、换色、调整顺序或删除。删除分组后应用回到「未分组」，文件、快捷方式和固定的磁贴均保留。
- 右键应用可固定到日常、工作或娱乐。切到磁贴视图，单击可打开应用，按住或直接拖动即可排序。磁贴随指针浮起，相邻磁贴提前滑开，浅蓝框表示落点。靠近视图上下边缘可滚动，松手保存，Esc 取消。进入「编辑布局」后，单击磁贴可调整尺寸和颜色，也可用面板中的前移和后移按钮。筛选时只调整可见磁贴。工作空间旁的「…」支持改名和删除，至少保留一个工作空间。
- 在「找软件」里搜索“解压文件”等用途，核对域名再前往开发者页面。清单不收录付费排名。开发者仍可能提供第三方组件，请核对安装选项。
- 「安装管理」在第一版提供目标目录规划和路径复制。是否能指定位置取决于实际安装器，归屿不会拦截进程、运行安装包或移动现有应用。
- 「目录整理」只读查看根目录，「环境变量」只读检查用户及系统 PATH。目录说明按名称推断。

## 数据与更新

应用列表由 Windows AppsFolder 提供，必要时回退到开始菜单快捷方式。部分程序不会公开实际安装位置。重复启动会唤回当前会话的原窗口。保存前会核对布局版本，发现其他窗口改动时重新载入并提醒重试。分组、从归屿打开的次数、布局及偏好保存在本机 `%LOCALAPPDATA%\AppIsle\UserData\library.db`。可在设置中关闭记录并清空次数。归屿不会上传应用清单和路径。

安装版可在启动时或手动向 GitHub Releases 检查更新。预览版包含预发布更新，正式版仅接收正式更新。用户确认后由 Velopack 下载本机架构的更新并重启。更新使用 GitHub 分发，目前没有独立的发行者签名。可在设置中关闭启动检查。

## 开发

Windows 11、.NET 10 SDK、PowerShell 7。依赖使用项目级 NuGet 引用和本地工具清单。无需全局安装 vpk。构建、自检、打包按需执行。

```powershell
dotnet restore AppIsle.slnx
dotnet tool restore
dotnet build AppIsle.slnx -c Release
dotnet run --project tests/AppIsle.Tests -c Release
dotnet run --project src/AppIsle -c Release
./scripts/Pack.ps1 -Version 0.1.1-preview.0 -Runtime win-x64
```

可将 `--smoke-test` 传给桌面应用，在独立的临时数据目录内启动、遍历视图并退出。`--test-ui` 使用独立的临时库进行交互测试，关闭更新检查，并与普通窗口隔离。仅在显式指定 `APPISLE_CAPTURE` 目录时生成本机截图，截图可能包含本机应用和路径，请勿提交。发布产物位于 `artifacts/release`。

## 发布

推送到 main 后 GitHub Actions 先执行行为测试，再构建 x64 和 ARM64 安装包、便携包与更新索引。两个架构都通过才发布预览版。推送 vX.Y.Z 标签发布正式版。拉取请求只验证和打包，不发布。发布正式版后应递增 Directory.Build.props 中的 VersionPrefix，再生成下一轮预览版。

[MIT 许可证](LICENSE)
