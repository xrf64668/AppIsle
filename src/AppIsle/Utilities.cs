using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Reflection;
using System.Runtime.InteropServices;
using Velopack;
using Velopack.Sources;
using Windows.Storage.Pickers;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    const string Repo = "https://github.com/xrf64668/AppIsle";
    static string VersionName => Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];
    static bool Preview => VersionName.Contains('-');
    bool updating;
    Product plan = Catalog.All[0];
    string drive = Path.GetPathRoot(Environment.SystemDirectory)!;
    EnvironmentVariableTarget scope = EnvironmentVariableTarget.User;

    static ComboBox Choice(IEnumerable<string> values, string selected, Action<string> change, string label)
    {
        var box = new ComboBox { ItemsSource=values.ToArray(), SelectedItem=selected, HorizontalAlignment=Stretch };
        AutomationProperties.SetName(box,label);
        box.SelectionChanged += (_,_) => { if (box.SelectedItem is string next && next!=selected) change(next); };
        return box;
    }

    Grid Switch(string label, bool initial, Action<bool> change)
    {
        var toggle = new ToggleSwitch { IsOn=initial, OnContent="",OffContent="",MinWidth=0,Width=52 };
        AutomationProperties.SetName(toggle,label);
        toggle.Toggled += (_,_) => Try(()=>change(toggle.IsOn));
        return Pair(Text(label,14),toggle);
    }

    async Task<bool> Confirm(string title,object body,string yes)
    {
        var dialog=new ContentDialog {Title=title,Content=body,PrimaryButtonText=yes,CloseButtonText="取消",
            XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme};
        try {return await dialog.ShowAsync()==ContentDialogResult.Primary;}
        catch(COMException) {return false;}
    }

    async Task NewGroup(bool workspace)
    {
        var input = new TextBox {MaxLength=12,PlaceholderText=workspace?"例如  视频剪辑":"例如  摄影工具"};
        if(!await Confirm(workspace?"新建工作空间":"新建分组",input,"创建")) return;
        var name=input.Text.Trim();
        var reserved=State.Groups.Concat(State.Spaces.Select(w=>w.Name)).Concat(Destinations.Select(d=>d.Name))
            .Concat(["未分组","设置"]);
        if(name.Length==0 || reserved.Contains(name,StringComparer.OrdinalIgnoreCase))
        {Notify("名称为空或已被使用，请换一个名称。",true);return;}
        if(workspace)
        {
            State.Spaces.Add(new Workspace{Name=name});
            State.SpaceIndex=State.Spaces.Count-1;
        }
        else State.Groups.Add(name);
        Save();
        if(workspace) Render(); else Navigate(name);
    }

    void Intro(string title, string description)
    {
        Bar.Children.Add(Text(title,18,true));
        Bar.Children.Add(Text(description,14,false,Muted));
    }

    void Info(string title,string caption,FrameworkElement? action=null,string? glyph=null)
    {
        var line = new StackPanel {Spacing=5};
        line.Children.Add(Text(title,15,true));
        line.Children.Add(Text(caption,13,false,Muted));
        FrameworkElement content = action==null ? line : Pair(line,action);
        if (glyph!=null)
        {
            var grid = new Grid { ColumnSpacing=16 };
            grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            grid.ColumnDefinitions.Add(new());
            grid.Children.Add(Glyph(glyph,21,Blue));Grid.SetColumn(content,1);grid.Children.Add(content);
            content=grid;
        }
        Page.Children.Add(new Border { Child=content,Padding=new(16,13,16,13),CornerRadius=new(13),Background=Surface });
    }

    void RenderCatalog()
    {
        Intro("按用途找软件","试试「解压文件」「聊天」「写代码」。点击官网按钮会在浏览器中打开开发者页面。");
        var results = Catalog.All.Where(p=>p.Matches(Query)).ToList();
        foreach(var p in results)
        {
            var site=ButtonOf(Row(Text("去官网",14),Glyph("\uE8A7",14)),()=>ShellLibrary.OpenSite(p.Site),p.Site.AbsoluteUri);
            var preview=IconButton("\uE8B7","规划安装位置",()=>{plan=p; Navigate("安装管理");});
            Info(p.Name,$"{p.Terms}  ·  {p.Site.Host}",Row(preview,site),"\uE774");
        }
        if(results.Count==0) Page.Children.Add(Text("清单中暂未收录。换个关键词试试。",15,false,Muted));
        Foot.Text=$"收录 {results.Count} 款  ·  无付费排名，无第三方安装包";
    }

    void RenderInstall()
    {
        Intro("规划安装位置","选择根目录和应用，为安装向导准备目标路径。此页不会创建目录或运行安装包。");
        Info("默认应用目录",string.IsNullOrEmpty(State.InstallRoot)?"尚未选择":State.InstallRoot,
            ButtonOf("选择文件夹",()=>_ = PickRoot()),"\uE8B7");
        var pick = Choice(Catalog.All.Select(p=>p.Name),plan.Name,name=>
        {
            plan=Catalog.All.First(p=>p.Name==name); RenderContent(false);
        },"应用");
        pick.Width=210;
        Info("目标应用",plan.Site.Host,pick);
        if(Directory.Exists(State.InstallRoot))
        {
            var folder=Path.Combine(State.InstallRoot,plan.Folder);
            Info("建议路径",folder,ButtonOf("复制路径",()=>Copy(folder),primary:true),"\uE72E");
        }
        else if(State.InstallRoot.Length>0)Page.Children.Add(Text("该目录当前不可用，请重新选择。",14,false,Muted));
        Info("在官方安装向导中确认","部分软件不支持自定义位置。若必须使用指定目录，请在向导中确认后再安装。配置和缓存可能仍保存在用户目录。",ButtonOf("去官网",()=>ShellLibrary.OpenSite(plan.Site)));
        Foot.Text="仅规划路径，尚未接管安装进程";
    }

    async Task PickRoot()
    {
        try
        {
            var picker=new FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var folder=await picker.PickSingleFolderAsync();
            if(folder==null) return;
            _=Catalog.Plan(folder.Path,plan);
            State.InstallRoot=folder.Path; Save();RenderContent(false);
        }
        catch(Exception ex){Notify(ex.Message,true);}
    }

    void RenderDirectories()
    {
        Intro("根目录概览","按用途查看盘符或用户目录。仅列出第一层文件夹，不扫描文件内容。");
        var options=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed && d.IsReady).Select(d=>d.Name)
            .Append(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .Append(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!)
            .Distinct().ToList();
        Bar.Children.Add(Choice(options,drive,path=>{drive=path;RenderContent(true);},"查看目录"));
        try
        {
            var paths=Directory.GetDirectories(drive).Where(p=>Path.GetFileName(p).Contains(Query,StringComparison.OrdinalIgnoreCase))
                .OrderBy(p=>p).ToList();
            foreach(var path in paths)
            {
                string description=Path.GetFileName(path).ToLowerInvariant() switch
                {
                    "windows" or "system volume information" or "$recycle.bin" or "perflogs" => "通常由系统管理，建议保留",
                    "program files" or "program files (x86)" or "programdata" or "appdata" => "通常用于程序或共享数据，建议保留",
                    "users" or "default" or "public" => "可能包含账户数据，建议保留",
                    _ => "用途待确认"
                };
                Info(Path.GetFileName(path), description,IconButton("\uE8C8","复制完整路径",()=>Copy(path)),"\uE8B7");
            }
            Foot.Text=$"{paths.Count} 个文件夹  ·  根据名称提示用途，仅供参考";
        }
        catch(Exception e) when (e is UnauthorizedAccessException or IOException){Page.Children.Add(Text("无法访问所选位置。"));}
    }

    void RenderEnvironment()
    {
        Intro("PATH 检查","按搜索顺序列出目录，标记重复项和当前无法访问的位置。此页只读。");
        Bar.Children.Add(Choice(["当前用户","系统"],scope==EnvironmentVariableTarget.User?"当前用户":"系统",name=>
        {
            scope=name=="系统"?EnvironmentVariableTarget.Machine:EnvironmentVariableTarget.User;
            RenderContent(true);
        },"作用范围"));
        var segments=(Environment.GetEnvironmentVariable("Path",scope)??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
        int total=0;
        for(int i=0;i<segments.Length;i++)
        {
            var raw=segments[i];
            var value=Environment.ExpandEnvironmentVariables(raw.Trim('"'));
            var duplicate=!seen.Add(Path.TrimEndingDirectorySeparator(value));
            if(!value.Contains(Query,StringComparison.OrdinalIgnoreCase))continue;
            var status=duplicate?"重复路径":value.StartsWith(@"\\")?"网络路径，未检查":
                !Path.IsPathFullyQualified(value)?"相对路径，需确认":Directory.Exists(value)?"可访问":"当前不可访问";
            Info($"{i+1:D2}   {raw}",status,IconButton("\uE8C8","复制路径",()=>Copy(raw)));
            total++;
        }
        Foot.Text=$"{total} 个匹配项  ·  未改动任何环境变量";
    }

    void RenderSettings()
    {
        Intro("外观与偏好","布局、分组和使用次数保存在这台电脑的当前用户下。");
        var theme=Choice(["跟随系统","浅色","深色"],State.Theme,value=>
        {State.Theme=value;Save();SetTheme();Render();},"外观");
        theme.Width=160;
        Info("外观","切换整个窗口的配色",theme,"\uE790");
        Page.Children.Add(Switch("根据从归屿启动的次数显示常用应用",State.RecordLaunches,enabled=>
        {
            State.RecordLaunches=enabled; if(!enabled)State.Launches.Clear();
            Save();Notify(enabled?"已开始在本机记录启动次数":"已停止记录并清空启动次数");
        }));
        Page.Children.Add(Text("关闭后清空启动次数，手动分组与磁贴保持不变。",13,false,Muted));
        Page.Children.Add(Rule());
        Page.Children.Add(Switch("启动时检查新版本",State.CheckUpdates,on=>{State.CheckUpdates=on;Save();}));
        Info("归屿 · AppIsle",$"{VersionName}  ·  {(Preview?"预览版":"正式版")}  ·  {RuntimeInformation.ProcessArchitecture}",
            ButtonOf("检查更新",()=>_ = CheckUpdates(true),primary:true));
        Info("GitHub Releases","版本记录和安装包",ButtonOf("查看发布",()=>ShellLibrary.OpenSite(new Uri(Repo+"/releases"))));
        Info("应用数据",App.DataPath,IconButton("\uE8C8","复制数据目录",()=>Copy(App.DataPath)));
    }

    async Task CheckUpdates(bool manual)
    {
        if(updating){if(manual)Notify("正在检查更新…");return;}
        updating=true;
        try
        {
            var arch=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var manager=new UpdateManager(new GithubSource(Repo,null,Preview),
                new UpdateOptions { ExplicitChannel="win-"+arch });
            if(!manager.IsInstalled)
            {
                if(manual) Notify("当前为开发版本，请从 GitHub Releases 安装后使用在线更新。");
                return;
            }
            if(manual)Notify("正在检查 GitHub Releases…");
            var update=await manager.CheckForUpdatesAsync();
            if(update==null){if(manual)Notify("当前已是最新版本。");return;}
            if(!await Confirm("发现新版本 "+update.TargetFullRelease.Version,
                "从 GitHub Releases 下载更新，完成后将重新启动归屿。","下载并重启")) return;
            Notify("正在下载，完成后会重启归屿。");
            await manager.DownloadUpdatesAsync(update);
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
        }
        catch(Exception ex)
        {
            if(manual)Notify("更新未完成，请检查网络或前往 GitHub Releases。",true);
            App.Log(ex);
        }
        finally {updating=false;}
    }
}
