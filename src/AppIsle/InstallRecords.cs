using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    bool savingPlan;

    bool WriteHistory(List<InstallRecord> next)
    {
        var previous=State.InstallHistory;
        State.InstallHistory=next;
        if(Save())return true;
        State.InstallHistory=previous;
        return false;
    }

    async Task StartPlan(bool open)
    {
        if(savingPlan || SetupBusy || transfer!=null || !inventoryReady)return;
        if(readOnly) {Notify("当前无法保存计划，请重新打开归屿。",true);return;}
        var item=plan;
        var state=State;
        var pending=State.InstallHistory.FirstOrDefault(r=>r.ProductId==item.Folder && r.Status==InstallStatus.Pending);
        if(pending!=null){ShowRecord(pending);return;}
        var path=InstallPaths.Resolve(State,item);
        if(path.Root.Length>0 && path.Path==null){Notify(path.Error!,true);return;}
        try
        {
            savingPlan=true;
            Foot.Text="正在核对本机已有的版本…";
            // Take a fresh baseline even if the library has been open for a long time.
            var manual=State.Shortcuts.ToArray();
            var entries=await ShellLibrary.OnSta(()=>ShellLibrary.Read(manual));
            if(State!=state || plan!=item || CurrentPage!="安装管理" || installTab!=0)return;
            if(InstallPaths.Resolve(State,item)!=path)
            {
                RenderContent(false);
                Notify("目录已变化，请核对后重新保存。",true);return;
            }
            var before=entries.Select(a=>a.Install).OfType<Installation>();
            var record=InstallJournal.Create(item,path.Root.Length==0?null:path,before);
            if(!WriteHistory([record,..State.InstallHistory]))return;
            ShowRecord(record);
            if(open)Try(()=>OpenProduct(item));
        }
        catch(Exception ex){App.Log(ex);Notify("无法读取安装信息或保存计划，请刷新后重试。",true);}
        finally
        {
            savingPlan=false;
            if(CurrentPage=="安装管理" && installTab==0)RenderContent(false);
        }
    }

    void ShowRecord(InstallRecord record)
    {
        selectedRecord=record.Id;
        recordFilter=null;
        ChangeInstallTab(2);
    }

    static string StatusName(InstallStatus? status)=>status switch
    {
        InstallStatus.Pending=>"待核对", InstallStatus.Detected=>"已检测到",
        InstallStatus.Confirmed=>"手动确认", InstallStatus.Cancelled=>"已取消",
        InstallStatus.Imported=>"本机补录", InstallStatus.Downloading=>"下载校验",
        InstallStatus.Installing=>"正在安装", InstallStatus.Verifying=>"核对位置",
        InstallStatus.Verified=>"已核验", InstallStatus.Mismatch=>"位置不符",
        InstallStatus.NeedsReview=>"待复核", InstallStatus.Failed=>"安装失败", _=>"全部状态"
    };

    void RenderRecords()
    {
        var all=State.InstallHistory;
        var records=all.Where(r=>recordFilter==null || recordFilter==r.Status).ToList();
        var selected=records.FirstOrDefault(r=>r.Id==selectedRecord)??records.FirstOrDefault();
        selectedRecord=selected?.Id;
        var filter=ButtonOf(Row(Text(StatusName(recordFilter),13),Glyph("\uE70D",11)),()=>{},"筛选安装状态",flat:true);
        var menu=new MenuFlyout();
        foreach(var status in Enum.GetValues<InstallStatus>().Cast<InstallStatus?>().Prepend(null))
            menu.Items.Add(Option(StatusName(status),recordFilter==status,()=>{recordFilter=status;RenderContent(true);}));
        filter.Flyout=menu;
        var import=ButtonOf(Row(Glyph("\uE710",14,Blue),Text("从本机补录",14,false,Blue)),
            ()=>_ = ImportInstallation(),"从本机补录",flat:true);
        Bar.Children.Add(Pair(import,filter));
        Foot.Text=$"共 {all.Count} 条  ·  {all.Count(r=>r.Status==InstallStatus.Pending)} 条待核对  ·  仅保存在本机";
        if(selected==null)
        {
            bool empty=all.Count==0;
            var title=empty?"还没有安装记录":"此状态下没有记录";
            Info(title,empty?"保存安装计划后，可在这里核对版本和位置。已安装的软件可从本机补录。":"可以换个状态看看。",glyph:"\uE81C");
            Page.Children.Add(ButtonOf(empty?"创建安装计划":"显示全部记录",()=>
            {
                recordFilter=null;
                ChangeInstallTab(empty?0:2);
            },primary:true));
            Panel.Children.Add(Text("哪些信息会被保存？",16,true));
            Panel.Children.Add(Text("归屿会保存你创建的计划、版本变化和手动确认的信息。单独打开官网不会生成记录。",14,false,Muted));
            return;
        }
        foreach(var record in records)
        {
            bool active=record.Id==selected.Id;
            var product=Catalog.ById(record.ProductId);
            var lines=new StackPanel{Spacing=4};
            var status=StatusName(record.Status);
            lines.Children.Add(Pair(TrimLine(Text(record.Name,15,true)),RecordTag(record)));
            lines.Children.Add(TrimLine(Text(record.Created.ToLocalTime().ToString("yyyy-MM-dd  HH:mm")+
                "  ·  "+(record.InstallerVersion==null?record.Version??record.Rule:"智能安装  "+record.InstallerVersion),13,false,Muted)));
            var path=record.ActualPath??record.PlannedPath;
            if(path!=null)lines.Children.Add(TrimLine(Text(path,13,false,record.PathMatches==false?Ink(Dark?"FFBD78":"AF5608"):Muted)));
            if(record.InProgress)DrawProgress(record,lines);
            var row=ButtonOf(Leading(product==null?Glyph("\uECAA",30,Blue):ProductBadge(product,44),lines),
                ()=>{selectedRecord=record.Id;RenderContent(false);},record.Name+" · "+status,flat:true);
            row.HorizontalAlignment=row.HorizontalContentAlignment=Stretch;
            row.Padding=new(13,11,13,11);
            row.CornerRadius=new(15);
            row.Background=active?Ink("4A95FF",Dark?(byte)47:(byte)27):Surface;
            Page.Children.Add(row);
        }
        RecordDetails(selected);
    }

    Border RecordTag(InstallRecord record)
    {
        var title=StatusName(record.Status);
        var tone=record.Status switch
        {
            InstallStatus.Verified=>Dark?"62D49E":"08794D",
            InstallStatus.Failed or InstallStatus.Mismatch or InstallStatus.NeedsReview=>Dark?"FFBD78":"AF5608",
            _=>null
        };
        if(tone==null)return Tag(title,record.InProgress || record.Status==InstallStatus.Pending);
        return new Border{Child=Text(title,12,true,Ink(tone)),CornerRadius=new(8),Padding=new(8,4,8,4),
            HorizontalAlignment=Left,Background=Ink(tone,24)};
    }

    void RecordPath(string label,string? path,string fallback)
    {
        var title=Text(label,13,false,Muted);
        if(path==null)Panel.Children.Add(title);
        else Panel.Children.Add(Pair(title,IconButton("\uE8C8","复制"+label,()=>Copy(path))));
        var text=Text(path??fallback,14,path!=null);
        text.IsTextSelectionEnabled=true;
        Panel.Children.Add(text);
    }

    void RecordDetails(InstallRecord record)
    {
        var product=Catalog.ById(record.ProductId);
        Panel.Children.Add(Text(record.Name,19,true));
        if(record.Domain.Length>0)Panel.Children.Add(Text(record.Domain,13,false,Muted));
        if(record.Publisher!=null)Panel.Children.Add(Text(record.Publisher,13,false,Muted));
        Panel.Children.Add(RecordTag(record));
        if(record.InstallerVersion!=null)
        {
            Panel.Children.Add(Text($"智能安装  ·  {record.InstallerVersion}  ·  {record.Platform}",13,false,Muted));
            if(record.PackageId!=null)Panel.Children.Add(Text((record.InstallerFamily??"WinGet")+"  ·  "+record.PackageId,13,false,Muted));
            if(record.InProgress)ActiveActions(record);
            else
            {
                if(record.Message!=null)Panel.Children.Add(Text(record.Message,14));
                if(record.Changes is { } changes)
                {
                    Panel.Children.Add(Text($"{changes.FileCount} 个文件 · {changes.FolderCount} 个数据目录 · {changes.KeyCount} 个注册表项"+
                        (changes.Partial?"（部分记录）":""),13,false,Muted));
                    DetailAction("\uE8FD","查看安装变更",()=>_ = ShowChanges(record));
                }
                if(record.Started is { } start && record.Finished is { } end)
                    Panel.Children.Add(Text("共用时  "+InstallMonitor.DisplayTime(end-start),13,false,Muted));
                foreach(var (label,duration) in InstallMonitor.Timings(record))
                    Panel.Children.Add(Pair(Text(label,13,false,Muted),Text(duration,13,true)));
            }
        }
        Panel.Children.Add(Text("创建于 "+record.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),13,false,Muted));
        if(record.Registered is { } registered)
            Panel.Children.Add(Text("安装或维护日期  "+registered.ToString("yyyy-MM-dd"),13,false,Muted));
        if(record.Finished is { } date && date!=record.Created)
            Panel.Children.Add(Text("更新于 "+date.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),13,false,Muted));
        Panel.Children.Add(Rule());
        if(record.Status!=InstallStatus.Imported)RecordPath(record.InstallerVersion!=null?"锁定路径":"计划路径",record.PlannedPath,record.Rule);
        if(record.PlannedPath!=null)Panel.Children.Add(Text(record.Rule,13,false,Muted));
        if(record.InProgress)return;
        if(record.Status==InstallStatus.Pending)
        {
            Panel.Children.Add(Text("安装完成后，核对是否新增了安装记录或版本发生变化。便携软件可手动确认。",13,false,Muted));
            Panel.Children.Add(PrimaryAction("重新核对",()=>_ = Scan(),"\uE72C"));
            if(product!=null)DetailAction("\uE8A7","前往官网",()=>OpenProduct(product));
            else if(record.PackageId is { } id && OnlineCatalog.IsId(id))
                DetailAction("\uE774","重新查询软件",()=>_ = FindPackage(id,id));
            DetailAction("\uE73E","手动确认安装",()=>_ = ConfirmInstallation(record));
            DetailAction("\uE711","取消计划",()=>_ = RemoveRecord(record,true));
        }
        else
        {
            if(record.Status!=InstallStatus.Cancelled && (record.Status!=InstallStatus.Failed || record.ExitCode!=null))
            {
                RecordPath("实际路径",record.ActualPath,record.Status==InstallStatus.Confirmed?"未填写位置":"系统未提供位置");
                if(record.PathMatches is bool matches)
                    Panel.Children.Add(Text(matches?"与计划路径一致":"实际位置与计划不同",13,true,
                        matches?Ink(Dark?"62D49E":"08794D"):Ink(Dark?"FFBD78":"AF5608")));
                Panel.Children.Add(Text("版本  "+(record.Version??"未提供"),14));
                if(record.Status==InstallStatus.Detected)
                    Panel.Children.Add(Text("来自 Windows 登记信息，自动更新也可能引起版本变化。",13,false,Muted));
            }
            if(record.Status==InstallStatus.NeedsReview)
                DetailAction("\uE72C","重新核对位置",()=>_ = RecheckSmart(record));
            if(record.ExitCode!=null)Panel.Children.Add(Text("安装器退出码  "+record.ExitCode,13,false,Muted));
            if(record.PackageHash!=null)DetailAction("\uE8C8","复制安装包 SHA-256",()=>Copy(record.PackageHash));
            if(product!=null)DetailAction("\uE896","重新规划",()=>PlanFor(product));
            else if(record.PackageId is { } id && OnlineCatalog.IsId(id))
                DetailAction("\uE774","重新查询软件",()=>_ = FindPackage(id,id));
        }
        Panel.Children.Add(Rule());
        DetailAction("\uE74D","删除这条记录",()=>_ = RemoveRecord(record,false));
    }

    async Task ShowChanges(InstallRecord record)
    {
        if(record.Changes is not { } changes)return;
        var data=await Task.Run(changes.Read);
        if(data==null){Notify("无法读取变更清单，已保留安装记录。",true);return;}
        var body=new StackPanel{Spacing=10};
        body.Children.Add(Text(record.Name+"  ·  "+record.Version,16,true));
        var description=Text($"{changes.FileCount} 个文件   ·   {changes.FolderCount} 个数据目录   ·   {changes.KeyCount} 个注册表项",13,false,Blue);
        body.Children.Add(description);
        if(changes.Partial)body.Children.Add(Text(data.ProgramComplete==true?
            "安装目录已完整记录，部分其他变更未能核对。":"仅记录了部分变更。卸载时将单独列出来源待核对的文件。",13,false,Muted));
        var search=new TextBox{PlaceholderText="搜索文件、目录或注册表路径",MaxLength=240};
        AutomationProperties.SetName(search,"搜索安装变更");
        body.Children.Add(search);
        var rows=new StackPanel{Spacing=10};
        var scroll=new ScrollViewer{Content=rows,MaxHeight=258};
        body.Children.Add(scroll);
        var entries=data.Folders.Select(f=>("新增数据目录",WindowsInstallProbe.Display(f.Root.Area,f.Root.Name)))
            .Concat(data.Keys.Select(k=>(k.Added?"新增注册表项":"变更注册表项",WindowsInstallProbe.Display(k.Root.Area,
                k.Root.Name+(k.Subkey.Length==0?"":@"\"+k.Subkey)))))
            .Concat(data.Files.Select(f=>(f.Digest==null?"新增文件":"新增程序文件 · 已记录 SHA-256",
                WindowsInstallProbe.Display(f.Area,f.Relative)))).ToList();
        int page=0;
        var count=Text("",13,false,Muted);
        Button prev=null!,next=null!;
        prev=IconButton("\uE72B","上一页",()=>{page--;Refresh();});
        next=IconButton("\uE72A","下一页",()=>{page++;Refresh();});
        void Refresh()
        {
            var query=search.Text.Trim();
            var matches=entries.Where(r=>r.Item2.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            const int size=20;
            rows.Children.Clear();
            foreach(var (label,path) in matches.Skip(page*size).Take(size))
            {
                var row=new StackPanel{Spacing=2};
                row.Children.Add(Text(label,12,false,Muted));
                var text=Text(path,14);
                text.IsTextSelectionEnabled=true;
                row.Children.Add(text);
                rows.Children.Add(row);
            }
            prev.IsEnabled=page>0;
            next.IsEnabled=(page+1)*size<matches.Length;
            count.Text=matches.Length==0?"没有匹配的变更":$"第 {page+1} / {(matches.Length+size-1)/size} 页   ·   {matches.Length} 项";
            scroll.ChangeView(null,0,null,true);
        }
        search.TextChanged+=(_,_)=>{page=0;Refresh();};
        body.Children.Add(Pair(count,Row(prev,next)));
        body.Children.Add(Text("仅对比安装前后的相关位置，未保存注册表值。其他程序也可能在此期间写入，卸载时会再次核对。",13,false,Muted));
        Refresh();
        var dialog=new ContentDialog{Title="安装变更",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,
            Content=body,PrimaryButtonText="完成",SecondaryButtonText="删除清单",DefaultButton=ContentDialogButton.Primary};
        if(await dialog.ShowAsync()==ContentDialogResult.Secondary && !App.Smoke && !App.TestUI && !removalBusy &&
            await Confirm("删除安装变更清单？","将保留安装记录和应用文件。卸载时无法再根据这份清单识别残留。","删除清单"))
            UpdateRecord(record,record with {Changes=null});
    }

    async Task ImportInstallation()
    {
        var installed=model.Apps.Select(a=>a.Install).OfType<Installation>()
            .DistinctBy(i=>i.Id,StringComparer.OrdinalIgnoreCase)
            .OrderBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
        if(installed.Count==0){Notify("还没有可补录的软件，请先按 F5 刷新。");return;}
        var body=new StackPanel{Spacing=12};
        body.Children.Add(Text("只保存你选中的一条 Windows 登记信息。现有的安装计划保持不变。",14));
        var picker=new ComboBox{HorizontalAlignment=Stretch,ItemsSource=installed.Select(i=>
            i.Name+(i.Version==null?"":"  ·  "+i.Version)).ToList(),SelectedIndex=0};
        AutomationProperties.SetName(picker,"选择已安装的软件");
        body.Children.Add(picker);
        var preview=Text("",14,false,Muted);
        body.Children.Add(preview);
        void PreviewSelection()
        {
            if(picker.SelectedIndex<0)return;
            var item=installed[picker.SelectedIndex];
            preview.Text=(item.Publisher??"未提供发布者")+"\n"+(item.Location??"系统未提供安装位置");
        }
        picker.SelectionChanged+=(_,_)=>PreviewSelection();
        PreviewSelection();
        if(!await Confirm("从本机补录",body,"保存记录") || picker.SelectedIndex<0)return;
        var record=InstallJournal.Import(installed[picker.SelectedIndex]);
        if(InstallJournal.AlreadyImported(record,State.InstallHistory))
        {
            Notify("已补录过相同的软件和版本。");
            return;
        }
        if(WriteHistory([record,..State.InstallHistory]))ShowRecord(record);
    }

    bool UpdateRecord(InstallRecord original,InstallRecord? replacement)
    {
        if(original.InProgress)return false;
        var next=State.InstallHistory.ToList();
        int index=next.IndexOf(original);
        if(index<0){Notify("记录已经变化，请重新查看。",true);return false;}
        if(replacement==null)next.RemoveAt(index);else next[index]=replacement;
        if(!WriteHistory(next))return false;
        if(replacement!=null)recordFilter=null;
        RenderContent(false);
        return true;
    }

    async Task RemoveRecord(InstallRecord record,bool cancel)
    {
        if(!await Confirm(cancel?"取消这个计划？":"删除这条记录？",
            Text(record.Name+(cancel?" 的计划将保留在已取消列表中。":" 的这条记录将从本机移除。")+
                (record.Changes!=null?"安装变更清单也会移除。":"")+
                "此操作不会停止安装、卸载软件或删除文件。"),cancel?"确认取消计划":"删除记录"))return;
        UpdateRecord(record,cancel?record.Finish(InstallStatus.Cancelled):null);
    }

    async Task ConfirmInstallation(InstallRecord record)
    {
        var body=new StackPanel{Spacing=10};
        body.Children.Add(Text("确认已安装 "+record.Name+" 后再保存。实际位置和版本均可留空。",14));
        var location=new TextBox{PlaceholderText="选择已有的安装文件夹"};
        AutomationProperties.SetName(location,"实际安装位置");
        body.Children.Add(Text("实际安装位置",14,true));
        body.Children.Add(Pair(location,ButtonOf("浏览…",()=>_ = BrowseInto(location))));
        var version=new TextBox{Header="版本",MaxLength=80};
        body.Children.Add(version);
        var error=Text("",13,false,Ink(Dark?"FFBD78":"AF5608"));
        body.Children.Add(error);
        var dialog=new ContentDialog{Title="手动确认安装",Content=body,XamlRoot=Root.XamlRoot,
            RequestedTheme=Root.RequestedTheme,PrimaryButtonText="确认已安装",CloseButtonText="取消"};
        string? actual=null;
        dialog.PrimaryButtonClick+=(_,args)=>
        {
            try { actual=string.IsNullOrWhiteSpace(location.Text)?null:InstallPaths.ValidateRoot(location.Text); }
            catch(Exception ex){args.Cancel=true;error.Text=ex.Message;}
        };
        try {if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;}
        catch(System.Runtime.InteropServices.COMException){return;}
        UpdateRecord(record,record.Finish(InstallStatus.Confirmed,actual,
            string.IsNullOrWhiteSpace(version.Text)?null:version.Text.Trim()));
    }
}
