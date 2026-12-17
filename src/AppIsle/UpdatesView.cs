using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    // Internal route stays distinct from an existing custom group named 软件更新.
    const string UpdatesPage="\u001fupdates";
    UpdateList? updateList;
    DateTime? checkedAt;
    CancellationTokenSource? updateCheck,upgradeQueue;
    readonly HashSet<string> chosenUpdates=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,UpgradeResult> upgradeResults=new(StringComparer.OrdinalIgnoreCase);
    string? updateFocus,updateError,upgrading;
    string queueLabel="";
    bool showSkipped;
    int AvailableCount=>updateList?.Items.Count(x=>!x.Skipped(State) && upgradeResults.GetValueOrDefault(x.Id)?.Verified!=true)??0;

    async Task RefreshUpdates()
    {
        if(updateCheck!=null)return;
        if(SetupBusy || transfer!=null){Notify("请等待当前任务完成后再检查。");return;}
        if(App.TestUI || App.Smoke){Notify("测试窗口已停用在线检查。");return;}
        using var cancel=new CancellationTokenSource();
        updateCheck=cancel;
        updateError=null;
        RenderContent(false);
        try
        {
            var next=await OnlineCatalog.AvailableUpdates(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            updateList=next;
            checkedAt=DateTime.Now;
            chosenUpdates.Clear();
            upgradeResults.Clear();
            showSkipped=false;
        }
        catch(OperationCanceledException){if(!desktopClosed)Notify("已取消检查。");}
        catch(Exception ex){updateError=ex.Message;}
        finally {updateCheck=null;if(!desktopClosed)Render();}
    }

    void SkipUpdate(SoftwareUpdate item)
    {
        if(updateCheck!=null || upgradeQueue!=null)return;
        var previous=State.SkippedUpdates.GetValueOrDefault(item.Id);
        if(item.Skipped(State))State.SkippedUpdates.Remove(item.Id);
        else State.SkippedUpdates[item.Id]=item.Available;
        if(!Save())
        {
            if(previous==null)State.SkippedUpdates.Remove(item.Id);else State.SkippedUpdates[item.Id]=previous;
        }
        chosenUpdates.Remove(item.Id);
        Render();
    }

    async Task StartUpgrades(List<SoftwareUpdate> items)
    {
        if(App.TestUI){Notify("测试窗口不会更新本机软件。");return;}
        bool Ready()=>!SetupBusy && !updating && transfer==null && !savingPlan && updateCheck==null &&
            updateError==null && updateList!=null && items.Count>0 &&
            items.All(item=>updateList.Items.Contains(item) && !item.Skipped(State) &&
                upgradeResults.GetValueOrDefault(item.Id)?.Verified!=true);
        if(!Ready()){Notify("请等待其他任务完成或重新检查更新。");return;}
        var summary=new StackPanel{Spacing=8};
        foreach(var item in items)
        {
            summary.Children.Add(Text(item.Name,15,true));
            summary.Children.Add(Text($"{item.Id}  ·  {item.Installed} → {item.Available}",13,false,Muted));
        }
        var body=new StackPanel{Spacing=14};
        body.Children.Add(new ScrollViewer{Content=summary,MaxHeight=230});
        body.Children.Add(Text("请先保存工作。WinGet 会依次下载并运行以上版本的安装器。软件可能关闭、请求管理员权限，或更改安装位置与环境变量。",14));
        body.Children.Add(Text("更新沿用软件自身的升级方式，不应用新装目录规则。可中途停止后续任务。",13,false,Muted));
        if(!await Confirm($"更新 {items.Count} 款软件？",body,"确认更新") || !Ready() || desktopClosed)return;
        if(App.Smoke)
        {
            await RunUpgradeQueue(items,SimulateUpgrade);
            return;
        }
        await RunUpgradeQueue(items,OnlineCatalog.Upgrade);
    }

    async Task RunUpgradeQueue(List<SoftwareUpdate> items,Func<SoftwareUpdate,CancellationToken,Task<UpgradeResult>> upgrade)
    {
        using var cancel=new CancellationTokenSource();
        upgradeQueue=cancel;
        var verified=0;
        var completed=0;
        try
        {
            foreach(var item in items)
            {
                if(cancel.IsCancellationRequested)break;
                upgrading=updateFocus=item.Id;
                upgradeResults.Remove(item.Id);
                queueLabel=$"正在更新 {completed+1}/{items.Count}  ·  {item.Name}";
                if(CurrentPage==UpdatesPage)RenderContent(false);else UpdateTaskBanner();
                UpgradeResult result;
                try {result=await upgrade(item,cancel.Token);}
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){break;}
                catch(Exception ex){result=new(false,ex.Message);}
                upgradeResults[item.Id]=result;
                chosenUpdates.Remove(item.Id);
                if(result.Verified)verified++;
                completed++;
            }
        }
        finally
        {
            upgrading=null;
            upgradeQueue=null;
            queueLabel="";
            if(!desktopClosed)
            {
                Render();
                Notify($"已核对 {verified} 款，需查看 {completed-verified} 款，未执行 {items.Count-completed} 款。",verified<completed);
                if(completed>0 && !App.Smoke)await Scan();
            }
        }
    }

    FrameworkElement UpdateIcon(SoftwareUpdate item,double size)
    {
        var entry=model.Apps.FirstOrDefault(a=>a.Install?.Name==item.Name && icons.ContainsKey(a.Key));
        if(entry!=null && !App.Smoke)return AppIcon(entry,size);
        var known=Catalog.All.FirstOrDefault(p=>OnlineInstall.Id(p)==item.Id);
        return ProductBadge(known??new Product(item.Name,"","其他","https://winget.microsoft.com","WinGet."+item.Id),size);
    }

    void RenderUpdates()
    {
        bool checking=updateCheck!=null,busy=upgradeQueue!=null;
        bool editable=!checking && !busy && updateError==null;
        var check=ButtonOf(checking?"取消检查":"检查更新",()=>
        {
            if(updateCheck!=null)updateCheck.Cancel();else _=RefreshUpdates();
        },primary:updateList==null && !checking);
        check.IsEnabled=!busy;
        string status=checking?"正在检查本机软件…":checkedAt!=null?$"上次检查  {checkedAt:MM/dd HH:mm}":"按需检查本机软件";
        var top=new StackPanel{Spacing=4};
        top.Children.Add(Text(updateList==null?"应用更新":$"{AvailableCount} 款软件可更新",19,true));
        top.Children.Add(Text(status+"  ·  WinGet 社区源",13,false,Muted));
        Bar.Children.Add(Pair(top,check));
        if(checking || busy)Bar.Children.Add(new ProgressBar{IsIndeterminate=true,Margin=new(0,4,0,2)});
        if(busy)
        {
            var stop=ButtonOf("停止后续任务",()=>{upgradeQueue?.Cancel();RenderContent(false);});
            stop.IsEnabled=!upgradeQueue!.IsCancellationRequested;
            Bar.Children.Add(Pair(TrimLine(Text(stop.IsEnabled?queueLabel:"正在停止，请等待当前安装器结束。",14,true,Blue)),stop));
        }
        if(updateError!=null)
        {
            Page.Children.Add(Text("检查未完成",16,true));
            Page.Children.Add(Text(updateError+(updateList!=null?" 当前显示上次结果，请重新检查。":""),14,false,Muted));
        }

        if(updateList==null)
        {
            if(!checking && updateError==null)
            {
                var intro=new StackPanel{Spacing=12,Padding=new(24,38,24,38),HorizontalAlignment=Center};
                intro.Children.Add(Glyph("\uE895",40,Blue));
                var title=Text("集中管理软件更新",19,true);
                title.HorizontalAlignment=Center;
                intro.Children.Add(title);
                var detail=Text("先检查可用版本，再选择要更新的软件。\n检查时不会下载安装包。",14,false,Muted);
                detail.TextAlignment=TextAlignment.Center;
                intro.Children.Add(detail);
                Page.Children.Add(new Border{Background=Surface,CornerRadius=new(18),Child=intro});
            }
            UpdateHelp();
            return;
        }

        var visible=updateList.Items.Where(i=>i.Skipped(State)==showSkipped &&
            (i.Name.Contains(Query,StringComparison.OrdinalIgnoreCase) || i.Id.Contains(Query,StringComparison.OrdinalIgnoreCase))).ToList();
        var candidates=visible.Where(x=>upgradeResults.GetValueOrDefault(x.Id)?.Verified!=true).ToList();
        var selected=candidates.Where(x=>chosenUpdates.Contains(x.Id)).ToList();
        var tabs=Tabs(["更新列表","已跳过"],showSkipped?1:0,i=>
        {
            showSkipped=i==1;updateFocus=null;RenderContent(true);
        });
        var controls=Row();
        if(!showSkipped && !busy && candidates.Count>0)
        {
            bool all=selected.Count==candidates.Count;
            var select=ButtonOf(all?"取消全选":"全选",()=>
            {
                foreach(var item in candidates)
                    if(all)chosenUpdates.Remove(item.Id);else chosenUpdates.Add(item.Id);
                RenderContent(false);
            },flat:true);
            select.IsEnabled=editable;
            var batch=ButtonOf($"更新所选 ({selected.Count})",()=>_=StartUpgrades(selected),primary:true);
            batch.IsEnabled=editable && selected.Count>0;
            controls.Children.Add(select);
            controls.Children.Add(batch);
        }
        if(LibraryWidth<425 && controls.Children.Count>0)
        {
            Bar.Children.Add(tabs);Bar.Children.Add(controls);
        }
        else Bar.Children.Add(Pair(tabs,controls));

        var focus=visible.FirstOrDefault(x=>x.Id==updateFocus)??visible.FirstOrDefault();
        updateFocus=focus?.Id;
        if(focus==null)
        {
            var empty=Query!=""?"没有匹配的软件":showSkipped?"没有跳过的版本":updateList.Excluded>0?"暂无可确认的更新":"暂无可用更新";
            Info(empty,showSkipped?"只跳过指定版本。发现更新的版本时会重新列出。":"仅显示 WinGet 可以识别且版本明确的软件。",glyph:"\uE73E");
            UpdateHelp();
        }
        foreach(var item in visible)
        {
            var result=upgradeResults.GetValueOrDefault(item.Id);
            var name=TrimLine(Text(item.Name,15,true));
            var version=TrimLine(Text($"{item.Installed}   →   {item.Available}",13,false,Muted));
            var lines=new StackPanel{Spacing=4,Children={name,version}};
            var content=Leading(UpdateIcon(item,40),lines);
            FrameworkElement body=content;
            if(upgrading==item.Id || result!=null || showSkipped)
                body=Pair(content,Tag(upgrading==item.Id?"更新中":showSkipped?"已跳过":result!.Verified?"已核对":"需查看",true));
            var detailsButton=ButtonOf(body,()=>{updateFocus=item.Id;RenderContent(false);},item.Name+" · 查看版本",flat:true);
            detailsButton.HorizontalAlignment=detailsButton.HorizontalContentAlignment=Stretch;
            detailsButton.Padding=new(4,10,8,10);
            FrameworkElement line=detailsButton;
            if(!showSkipped && result?.Verified!=true)
            {
                var choice=new CheckBox{IsChecked=chosenUpdates.Contains(item.Id),MinWidth=0,Width=26,IsEnabled=editable,
                    VerticalAlignment=VerticalAlignment.Center};
                AutomationProperties.SetName(choice,"选择更新 "+item.Name);
                choice.Click+=(_,_)=>
                {
                    if(choice.IsChecked==true)chosenUpdates.Add(item.Id);else chosenUpdates.Remove(item.Id);
                    updateFocus=item.Id;
                    RenderContent(false);
                };
                line=Leading(choice,detailsButton,4);
            }
            Page.Children.Add(new Border{Child=line,Background=item==focus?Ink("408BFF",Dark?(byte)52:(byte)27):Surface,
                Padding=new(14,4,6,4),CornerRadius=new(15)});
        }
        Foot.Text=updateList.Excluded>0?$"已略过 {updateList.Excluded} 条版本不明或无法核对的记录":"仅更新确认的版本  ·  不自动重启电脑";
        if(focus!=null)UpdateDetails(focus,editable);
    }

    void UpdateHelp()
    {
        Panel.Children.Add(Text("检查范围",16,true));
        Panel.Children.Add(Text("通过 WinGet 社区源查找有新版的桌面软件。商店应用、便携软件及版本未知的项目可能不在列表中。",14,false,Muted));
        Panel.Children.Add(Rule());
        SelfUpdateAction();
    }

    void SelfUpdateAction()
    {
        Panel.Children.Add(Text("归屿 · "+VersionName,14,true));
        DetailAction("\uE72C","检查归屿更新",()=>_=CheckUpdates(true));
    }

    void UpdateDetails(SoftwareUpdate item,bool enabled)
    {
        var icon=UpdateIcon(item,68);
        icon.HorizontalAlignment=Center;
        icon.Margin=new(0,9,0,2);
        Panel.Children.Add(icon);
        var title=Text(item.Name,19,true);
        title.TextAlignment=TextAlignment.Center;
        Panel.Children.Add(title);
        Panel.Children.Add(Rule());
        Panel.Children.Add(Text(item.Id,13,false,Muted));
        var result=upgradeResults.GetValueOrDefault(item.Id);
        void VersionRow(string label,string value,bool accent)
        {
            var version=Text(value,14,true,accent?Blue:null);
            version.MaxWidth=Math.Max(90,DetailColumn.Width.Value-126);
            version.TextAlignment=TextAlignment.Right;
            version.IsTextSelectionEnabled=true;
            Panel.Children.Add(Pair(Text(label,13,false,Muted),version));
        }
        VersionRow(result?.Verified==true?"更新前":"本机版本",item.Installed,false);
        VersionRow(result?.Verified==true?"已核对":"可用版本",item.Available,true);
        if(result!=null)Panel.Children.Add(Text(result.Message,13,true,result.Verified?Blue:Muted));
        if(result?.Verified!=true)
        {
            if(!showSkipped)
            {
                var update=PrimaryAction(upgrading==item.Id?"正在更新":"更新此软件",()=>_=StartUpgrades([item]),"\uE896");
                update.IsEnabled=enabled;
                Panel.Children.Add(update);
            }
            if(enabled)DetailAction("\uE711",showSkipped?"恢复此版本":"跳过此版本",()=>SkipUpdate(item));
        }
        if(Catalog.All.FirstOrDefault(p=>OnlineInstall.Id(p)==item.Id) is { } product)
            DetailAction("\uE8A7","开发者官网",()=>OpenProduct(product));
        Panel.Children.Add(Rule());
        SelfUpdateAction();
    }
}
