using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    LibraryQuery libraryQuery = new();
    List<Entry> visibleRows = [];
    static readonly string[] scopes = ["全部","已安装","可启动"];
    static readonly string[] orders = ["默认排序","名称 A–Z","最近安装或维护","最近启动","估算大小","启动次数"];
    static readonly string[] statuses = ["全部状态","未分组","近 30 天安装或维护","超过 30 天未从归屿启动","路径失效","已固定磁贴","仅安装记录"];

    void SetQuery(LibraryQuery value)
    {
        StopSelecting();
        libraryQuery=value;
        RenderContent(true);
    }

    string LastOpened(Entry app) => State.LastLaunch.TryGetValue(app.Key,out var value)
        ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "暂无记录";

    string RowSubtitle(Entry app)
    {
        return string.Join("  ·  ",new[]{State.Origin(app).Label(),app.Publisher,app.Version,app.Source,app.Drive}
            .Where(part=>!string.IsNullOrWhiteSpace(part)));
    }

    string RowValue(Entry app) => libraryQuery.Order switch
    {
        AppOrder.Size => Installation.FormatSize(app.Install?.Bytes),
        AppOrder.Installed => app.Install?.Installed?.ToString("yyyy-MM-dd") ?? "未提供",
        AppOrder.Frequency => $"{State.Launches.GetValueOrDefault(app.Key)} 次",
        AppOrder.LastLaunch => LastOpened(app),
        _ => app.Missing ? "路径失效" : app.InstallOnly ? "仅安装记录" : State.Group(app)
    };

    void LibraryToolbar()
    {
        if (selectMode) return;
        var q = libraryQuery;
        bool compact = LibraryWidth < 590;
        AppOrigin?[] origins=[null,AppOrigin.Personal,AppOrigin.System,AppOrigin.Unknown];
        var segment=Tabs(origins.Select(x=>x?.Label()??"全部").ToArray(),Array.IndexOf(origins,q.Origin),
            index=>SetQuery(q with { Origin=origins[index] }));
        Button Tool(string glyph,string title,bool active=false)
        {
            if (compact) return IconButton(glyph,title,()=>{},active);
            var row=Row(Glyph(glyph,15,active?Blue:null),Text(title,13,false,active?Blue:null));
            row.Spacing=5;
            var b=ButtonOf(row,()=>{},title,flat:true);
            b.Padding=new(8,5,8,5); return b;
        }

        var filter=Tool("\uE71C","筛选",q.Filtered);
        filter.Flyout=FilterMenu();
        var sort=Tool("\uE8CB","排序",q.Order!=AppOrder.Default);
        var orderMenu=new MenuFlyout();
        foreach(var order in Enum.GetValues<AppOrder>())
            orderMenu.Items.Add(Option(orders[(int)order],order==q.Order,()=>SetQuery(q with { Order = order })));
        sort.Flyout=orderMenu;
        var select = Tool("\uE762","选择");
        select.IsEnabled = visibleRows.Count > 0;
        select.Click += (_,_) => StartSelecting(null);
        var more = IconButton("\uE712","更多应用操作",()=>{});
        var actions = new MenuFlyout();
        actions.Items.Add(MenuAction("刷新应用库    F5",()=>_ = Scan()));
        actions.Items.Add(MenuAction("导出当前列表…",()=>_ = Export(visibleRows),visibleRows.Count>0));
        more.Flyout=actions;
        var tools=Row(filter,sort,select,more); tools.Spacing=1;
        if (LibraryWidth < 442)
        {
            Bar.Children.Add(segment);
            Bar.Children.Add(tools);
        }
        else Bar.Children.Add(Pair(segment,tools));
        if (q.Filtered || q.Order!=AppOrder.Default)
        {
            string?[] values=[q.Scope==AppScope.All?null:scopes[(int)q.Scope],q.Source,q.Drive,q.Status==AppStatus.All?null:statuses[(int)q.Status],
                q.Order==AppOrder.Default?null:orders[(int)q.Order]];
            var caption=Text(string.Join("  ·  ",values.Where(v=>v!=null)),13,false,Blue);
            caption.Margin=new(5,0,0,0);
            Bar.Children.Add(Pair(caption,ButtonOf("重置",()=>SetQuery(new()),flat:true)));
        }
    }

    static MenuFlyoutItem Option(string title,bool selected,Action change)
    {
        var item=MenuAction(title,change);
        if(selected) item.Icon=new FontIcon {Glyph="\uE73E",FontSize=13};
        return item;
    }

    MenuFlyout FilterMenu()
    {
        var menu = new MenuFlyout();
        var q=libraryQuery;
        var scopeMenu=new MenuFlyoutSubItem {Text="应用范围"};
        foreach(var scope in Enum.GetValues<AppScope>())
            scopeMenu.Items.Add(Option(scopes[(int)scope],q.Scope==scope,()=>SetQuery(q with {Scope=scope})));
        menu.Items.Add(scopeMenu);
        var source=new MenuFlyoutSubItem { Text="应用类型" };
        foreach(string? kind in new string?[]{null,"桌面软件","Windows 应用包","手动添加","启动入口"})
            source.Items.Add(Option(kind??"全部类型",q.Source==kind,()=>SetQuery(q with { Source=kind })));
        menu.Items.Add(source);
        var disks=new MenuFlyoutSubItem { Text="所在磁盘" };
        var drives=model.Apps.Select(a=>a.Drive).Where(d=>d!=null).Distinct().Order().Prepend(null);
        foreach(var name in drives)
            disks.Items.Add(Option(name??"全部磁盘",q.Drive==name,()=>SetQuery(q with {Drive=name})));
        menu.Items.Add(disks);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach(var status in Enum.GetValues<AppStatus>())
        {
            var item=Option(statuses[(int)status],status==q.Status,()=>SetQuery(q with {Status=status}));
            if(status==AppStatus.Inactive && !State.RecordLaunches) item.IsEnabled=false;
            menu.Items.Add(item);
        }
        return menu;
    }

    void RenderAppDetails(Entry app)
    {
        var info=app.Install;
        var subtitle=Text(string.IsNullOrWhiteSpace(app.Publisher)?app.Source:app.Publisher,13,false,Muted);
        subtitle.TextAlignment=TextAlignment.Center;
        subtitle.MaxLines=2; subtitle.TextTrimming=TextTrimming.CharacterEllipsis;
        Panel.Children.Add(subtitle);
        if(app.CanOpen)
        {
            var open=ButtonOf(Row(Glyph("\uE8A7",15),Text("打开应用")),()=>Launch(app),primary:true);
            AutomationProperties.SetName(open,"打开应用");
            open.HorizontalAlignment=Stretch; open.Height=40; open.CornerRadius=new(12);
            Panel.Children.Add(open);
        }
        else Panel.Children.Add(Text(app.Missing?"原程序路径已失效，可以移除入口后重新添加。":
            "仅有安装记录，未找到启动入口。",13,false,Muted));

        var card = new StackPanel { Spacing=9 };
        void Field(string label, string? value)
        {
            var caption=Text(label,12,false,Muted);
            caption.Width=74; caption.HorizontalAlignment=Left;
            var data=Text(string.IsNullOrWhiteSpace(value)?"未提供":value,13);
            data.HorizontalAlignment=Right;
            data.TextAlignment=TextAlignment.Right;
            data.IsTextSelectionEnabled=true;
            var line=new Grid { ColumnSpacing=6 };
            line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});line.ColumnDefinitions.Add(new());
            Grid.SetColumn(data,1);line.Children.Add(caption);line.Children.Add(data);card.Children.Add(line);
        }
        if(app.CanOpen && State.View!=2)
            DetailAction("\uE840","固定到磁贴",()=>_ = PinToSpace(app));
        var automatic="自动识别 · "+AppOrigins.Detect(app).Label();
        string[] origins=[automatic,AppOrigin.Personal.Label(),AppOrigin.System.Label()];
        var selected=State.OriginOverrides.TryGetValue(app.Key,out var manual)?manual.Label():automatic;
        Panel.Children.Add(Text("应用归属",13,false,Muted));
        Panel.Children.Add(Choice(origins,selected,value=>
        {
            var current=State;
            if(value==automatic)current.OriginOverrides.Remove(app.Key);
            else current.OriginOverrides[app.Key]=value==origins[1]?AppOrigin.Personal:AppOrigin.System;
            if(!Save())
            {
                if(selected==automatic)current.OriginOverrides.Remove(app.Key);
                else current.OriginOverrides[app.Key]=manual;
            }
            RenderContent(false);
        },"应用归属"));
        if(info!=null || app.Version!=null) Field(info?.Version==null && app.FileVersion!=null?"文件版本":"版本",app.Version);
        if(info!=null)
        {
            Field("软件类型",app.Source);
            Field("安装范围",info.Scope);
            Field("安装或维护",info.Installed?.ToString("yyyy-MM-dd"));
            Field("估算大小",Installation.FormatSize(info.Bytes));
        }
        if(app.CanOpen && State.RecordLaunches)
        {
            Field("归屿启动",$"{State.Launches.GetValueOrDefault(app.Key)} 次");
            if(State.LastLaunch.ContainsKey(app.Key)) Field("上次启动",LastOpened(app));
        }
        if(card.Children.Count>0)
            Panel.Children.Add(new Border{Child=card,Background=Surface,CornerRadius=new(14),Padding=new(13,12,13,12)});
        if(info!=null && RuntimeCache.Executables(app).Any())CacheDetails(info);
        if(app.Folder is string directory)
        {
            var copy=IconButton("\uE8C8","复制目录",()=>Copy(directory));
            Panel.Children.Add(Pair(Text(info?.Location!=null?"安装目录":"程序目录",13,false,Muted),copy));
            var path=Text(directory,13); path.TextWrapping=TextWrapping.Wrap;
            path.IsTextSelectionEnabled=true;
            Panel.Children.Add(path);
            if(info?.PackageFamily==null && !app.Missing)
                DetailAction("\uE8B7","打开文件夹",()=>
                {
                    if(!Directory.Exists(directory))throw new DirectoryNotFoundException("目录暂时无法访问。");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory){UseShellExecute=true});
                });
        }
        else Panel.Children.Add(Text("未提供本地安装路径",13,false,Muted));
        Panel.Children.Add(Text("所属分组",13,false,Muted));
        Panel.Children.Add(Choice(State.Groups.Append("未分组"),State.Group(app),value=>
        {
            State.Assignments[app.Key]=value;
            Save();RenderContent(false);
        },"所属分组"));
        Panel.Children.Add(Rule());
        if(app.Product is { } product)
            DetailAction("\uE774","访问官网",()=>ShellLibrary.OpenSite(product.Site),product.Site.Host);
        if(app.CanOpen && State.View==2) DetailAction("\uE840","固定到其他工作空间",()=>_ = PinToSpace(app));
        if(app.Manual) DetailAction("\uE738","从应用库移除",()=>
        {
            State.Shortcuts.Remove(app.Key);
            Save(); _ = Scan(); Notify("已移除快捷入口，原文件未改动。");
        });
        if(info?.Removable==true)
            DetailAction("\uE74D","在 Windows 中卸载…",()=>_ = OpenRemoval(app));
    }

    void DetailAction(string glyph,string label,Action click,string? hint=null)
    {
        var action=ButtonOf(Row(Glyph(glyph,16,Blue),Text(label,14)),click,label,flat:true);
        action.HorizontalAlignment=Stretch; action.HorizontalContentAlignment=Left;
        action.Padding=new(6,4,6,4);
        if(hint!=null) ToolTipService.SetToolTip(action,hint);
        Panel.Children.Add(action);
    }

    async Task OpenRemoval(Entry app)
    {
        if (app.Install is not { Removable:true } info || App.Smoke || App.TestUI) return;
        if(SetupBusy || transfer!=null || updating || removalBusy || readOnly)
        {Notify("请等待任务结束，并确认本地设置可保存。");return;}
        if(State.Removal!=null){Notify("请先完成上方的卸载检查，或点 × 结束检查。");return;}
        var body = new StackPanel { Spacing=10 };
        body.Children.Add(Text(info.Name,17,true));
        body.Children.Add(Text(RowSubtitle(app),14,false,Muted));
        var tracked=InstallChanges.Match(info,State.InstallHistory);
        if(tracked?.Changes?.StillRegistered(info.Id,WindowsInstallProbe.Instance)!=true)tracked=null;
        bool stale=tracked==null && State.InstallHistory.Any(x=>x.Changes!=null &&
            string.Equals(x.RegistrationId,info.Id,StringComparison.OrdinalIgnoreCase));
        if(tracked?.Changes is { } changes)
            body.Children.Add(Text($"已匹配安装清单 · {changes.FileCount} 个文件，{changes.KeyCount} 个注册表项。卸载后可核对残留。",13,false,Blue));
        else if(stale)body.Children.Add(Text("无法确认与原安装清单一致。本次只列出可能的残留。",13,false,Muted));
        body.Children.Add(Text("请在 Windows 设置中核对名称和发布者，再选择卸载。回到归屿后核对结果，缓存和注册表项需另行确认。",14));
        var unpin=new CheckBox{Content="确认卸载后，从所有工作空间移除对应磁贴",IsChecked=true};
        body.Children.Add(unpin);
        body.Children.Add(ButtonOf("复制软件名称",()=>Copy(info.Name),flat:true));
        if(!await Confirm("前往卸载设置？",body,"打开系统设置")) return;
        if(State.Removal!=null || SetupBusy || updating || transfer!=null)return;
        if(tracked!=null && !tracked.Changes!.StillRegistered(info.Id,WindowsInstallProbe.Instance))
        {Notify("安装登记已变化，请刷新应用库后重试。");return;}
        var stamp=CacheRegistration(info);
        State.Removal=RemovalReview.Begin(app,model.Apps,unpin.IsChecked==true) with
            {InstallId=tracked?.Id,StaleChanges=stale,CacheStamp=stamp};
        if(!Save()){State.Removal=null;return;}
        RenderContent(false);
        try
        {
            var uri = new Uri("ms-settings:appsfeatures");
            if(info.PackageFamily != null && await Windows.System.Launcher.LaunchUriAsync(
                new Uri("ms-settings:appsfeatures-app?" + Uri.EscapeDataString(info.PackageFamily)))) return;
            if (!await Windows.System.Launcher.LaunchUriAsync(uri))
                Notify("请在 Windows 设置的「应用」中打开「安装的应用」。",true);
        }
        catch(Exception) { Notify("未能打开 Windows 设置，请手动前往「应用」。",true); }
    }
}
