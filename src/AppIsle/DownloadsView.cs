using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    const int DownloadsTab=3;
    Guid? selectedDownload;

    void ShowDownloads(Guid? id=null)
    {
        Notice.IsOpen=false;
        if(id.HasValue)selectedDownload=id;
        installTab=DownloadsTab;
        Navigate("安装管理");
    }

    async Task<string?> PickDownloadFolder()
    {
        if(App.Smoke || App.TestUI)return null;
        var picker=new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        var selected=await picker.PickSingleFolderAsync();
        return selected==null?null:DownloadHistory.ValidateFolder(selected.Path);
    }

    async Task<string?> ConfirmDownload(StackPanel body)
    {
        string folder=State.DownloadFolder;
        if(folder.Length==0)
        {
            var remember=new CheckBox{Content="以后默认保存到所选文件夹"};
            body.Children.Add(remember);
            if(!await Confirm("仅下载安装包",body,"选择保存目录"))return null;
            var path=await PickDownloadFolder();
            if(path!=null && remember.IsChecked==true)SetDownloadFolder(path);
            return path;
        }
        body.Children.Add(Text("保存到",13,false,Muted));
        body.Children.Add(Text(folder,14,true));
        var dialog=new ContentDialog{Title="仅下载安装包",Content=body,XamlRoot=Root.XamlRoot,
            RequestedTheme=Root.RequestedTheme,PrimaryButtonText="下载",SecondaryButtonText="另选目录",CloseButtonText="取消"};
        try
        {
            return await dialog.ShowAsync() switch
            {
                ContentDialogResult.Primary=>DownloadHistory.ValidateFolder(folder),
                ContentDialogResult.Secondary=>await PickDownloadFolder(),
                _=>null
            };
        }
        catch(COMException){return null;}
    }

    void SetDownloadFolder(string value)
    {
        var previous=State.DownloadFolder;
        State.DownloadFolder=value;
        if(!Save())State.DownloadFolder=previous;
        RenderContent(false);
    }

    async Task ChooseDownloadFolder()
    {
        try {if(await PickDownloadFolder() is { } path)SetDownloadFolder(path);}
        catch(Exception ex){Notify("无法使用此下载目录。"+ex.Message,true);}
    }

    bool WriteDownloads(List<DownloadRecord> next)
    {
        var previous=State.Downloads;
        State.Downloads=next;
        if(Save())return true;
        State.Downloads=previous;
        return false;
    }

    void DownloadComplete(Product product,string file,PackageDetails? package,Installer? native)
    {
        try
        {
            var item=DownloadHistory.Saved(product,file,package,native);
            if(WriteDownloads(DownloadHistory.Add(State.Downloads,item)))
            {
                selectedDownload=item.Id;
                Notify("已校验并保存  ·  "+Path.GetFileName(file));
                Notice.ActionButton=ButtonOf("查看下载",()=>ShowDownloads(item.Id));
                noticeTimer.Interval=TimeSpan.FromSeconds(9);
                return;
            }
        }
        catch(Exception ex){App.Log(ex);}
        Notify("文件已保存，但未能写入下载记录。请记下位置  "+file,true);
    }

    async Task RemoveDownloads(DownloadRecord? item=null)
    {
        var state=State;
        var ids=state.Downloads.Where(d=>item==null || d.Id==item.Id).Select(d=>d.Id).ToHashSet();
        if(ids.Count==0)return;
        string title=item==null?"清空下载记录？":"移除这条下载记录？";
        string description=item==null?$"将移除 {ids.Count} 条本机记录。":item.Name+" 的下载记录将被移除。";
        if(!await Confirm(title,description+"已保存的文件和安装记录都会保留。","移除记录") || State!=state)return;
        if(WriteDownloads(state.Downloads.Where(d=>!ids.Contains(d.Id)).ToList()))
        {
            RenderContent(false);
            Notify("已移除下载记录，原文件已保留。");
        }
    }

    static string CheckLabel(DownloadCheck? check)=>check switch
    {
        DownloadCheck.Match=>"校验一致", DownloadCheck.Mismatch=>"内容已变更",
        DownloadCheck.Missing=>"文件缺失", DownloadCheck.Unavailable=>"暂不可用", _=>"已保存"
    };

    void RememberCheck(DownloadRecord item,DownloadCheck check)
    {
        int index=State.Downloads.FindIndex(d=>d.Id==item.Id);
        if(index<0)return;
        var next=State.Downloads.ToList();
        next[index]=item with {LastCheck=check,CheckedAt=DateTimeOffset.Now};
        if(WriteDownloads(next))Notify(item.Name+"  ·  "+CheckLabel(check),check!=DownloadCheck.Match);
    }

    async Task Recheck(DownloadRecord item)
    {
        if(transfer!=null || SetupBusy || updating){Notify("请等待当前任务完成。");return;}
        using var cancel=new CancellationTokenSource();
        transfer=cancel;
        transferTitle="正在校验 SHA-256  ·  "+item.Name;
        RenderContent(false);
        try
        {
            var check=await Task.Run(()=>DownloadHistory.Check(item,cancel.Token),cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            RememberCheck(item,check);
        }
        catch(OperationCanceledException){Notify("已取消校验。");}
        catch(Exception ex){Notify("未能完成校验。"+ex.Message,true);}
        finally {transfer=null;RenderContent(false);}
    }

    async Task RevealDownload(DownloadRecord item)
    {
        if(App.Smoke || App.TestUI)return;
        try
        {
            var path=DownloadHistory.LocalFile(item.FilePath);
            var folder=await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
            var file=await folder.GetFileAsync(Path.GetFileName(path));
            var options=new FolderLauncherOptions();
            options.ItemsToSelect.Add(file);
            if(!await Launcher.LaunchFolderAsync(folder,options))Notify("无法打开资源管理器，请复制保存路径。",true);
        }
        catch(Exception ex)
        {
            RememberCheck(item,ex is FileNotFoundException ? DownloadCheck.Missing : DownloadCheck.Unavailable);
            RenderContent(false);
        }
    }

    void RenderDownloads()
    {
        var all=State.Downloads;
        var selected=all.FirstOrDefault(d=>d.Id==selectedDownload)??all.FirstOrDefault();
        selectedDownload=selected?.Id;
        var more=IconButton("\uE712","下载选项",()=>{});
        var menu=new MenuFlyout();
        menu.Items.Add(MenuAction("每次询问保存位置",()=>SetDownloadFolder(""),State.DownloadFolder.Length>0));
        menu.Items.Add(MenuAction("清空下载记录",()=>_ = RemoveDownloads(),all.Count>0));
        more.Flyout=menu;
        string folder=State.DownloadFolder.Length==0?"每次询问":State.DownloadFolder;
        var change=ButtonOf("更改",()=>_ = ChooseDownloadFolder(),"更改默认下载位置",flat:true);
        change.Foreground=Blue;
        var location=TrimLine(Text("下载位置  ·  "+folder,14,false,Muted));
        ToolTipService.SetToolTip(location,folder);
        Bar.Children.Add(Pair(Leading(Glyph("\uE8B7",17,Blue),location,9),Row(change,more)));
        Foot.Text=$"共 {all.Count} 条  ·  仅保存在本机  ·  移除记录会保留原文件";
        if(selected==null)
        {
            Info("还没有下载记录","在「找软件」选择「仅下载安装包」，校验通过后就能在这里找到文件。",glyph:"\uE896");
            Page.Children.Add(ButtonOf("去找软件",()=>Navigate("找软件"),primary:true));
            Panel.Children.Add(Text("下载与安装",17,true));
            Panel.Children.Add(Text("下载位置只用于保存安装包。你可以单独设置软件的安装目录。",14,false,Muted));
            DetailAction("\uE8B7","查看安装目录规则",()=>ChangeInstallTab(1));
            Panel.Children.Add(Rule());
            Panel.Children.Add(Text($"这里保留最近 {DownloadHistory.Limit} 条手动下载记录。智能安装临时文件不会加入列表。",13,false,Muted));
            return;
        }
        foreach(var item in all)
        {
            bool active=item.Id==selected.Id;
            var product=Catalog.ById(item.ProductId);
            var lines=new StackPanel{Spacing=5};
            var label=Tag(CheckLabel(item.LastCheck),item.LastCheck==DownloadCheck.Match);
            if(item.LastCheck is not (null or DownloadCheck.Match))
            {
                var tone=Dark?"FFBD78":"AF5608";
                label.Background=Ink(tone,25);
                ((TextBlock)label.Child).Foreground=Ink(tone);
            }
            lines.Children.Add(Pair(TrimLine(Text(item.Name,15,true)),label));
            lines.Children.Add(TrimLine(Text(Path.GetFileName(item.FilePath),13,false,Muted)));
            lines.Children.Add(TrimLine(Text(item.SavedAt.ToLocalTime().ToString("yyyy-MM-dd  HH:mm")+
                "  ·  "+Installation.FormatSize(item.Bytes)+"  ·  "+item.Host,12,false,Muted)));
            var row=ButtonOf(Leading(product==null?Glyph("\uE7B8",32,Blue):ProductBadge(product,46),lines),
                ()=>{selectedDownload=item.Id;RenderContent(false);},item.Name+" · "+CheckLabel(item.LastCheck),flat:true);
            row.HorizontalAlignment=row.HorizontalContentAlignment=Stretch;
            row.Padding=new(14,12,14,12);
            row.CornerRadius=new(15);
            row.Background=active?Ink("4A95FF",Dark?(byte)47:(byte)27):Surface;
            Page.Children.Add(row);
        }
        DownloadDetails(selected);
    }

    void DownloadDetails(DownloadRecord item)
    {
        var product=Catalog.ById(item.ProductId);
        if(product!=null)Panel.Children.Add(ProductBadge(product,72));
        var name=TrimLine(Text(item.Name,19,true),2);
        name.HorizontalAlignment=Center;
        Panel.Children.Add(name);
        var detail=Text(item.Version+"  ·  "+item.Architecture+"  ·  "+Installation.FormatSize(item.Bytes),13,false,Muted);
        detail.HorizontalAlignment=Center;
        Panel.Children.Add(detail);
        Panel.Children.Add(Rule());
        string message=item.LastCheck switch
        {
            DownloadCheck.Mismatch=>"文件与原始摘要不一致，请勿运行。建议重新查询来源并下载。",
            DownloadCheck.Missing=>"原路径找不到文件，可能已被移动或删除。",
            DownloadCheck.Unavailable=>"无法读取文件，请检查磁盘、权限或文件占用情况。",
            DownloadCheck.Match=>"上次校验的 SHA-256 与下载时一致。",
            _=>"保存时已核对 SHA-256。"
        };
        bool warning=item.LastCheck is not (null or DownloadCheck.Match);
        if(warning)Panel.Children.Add(Text(message,14,true,Ink(Dark?"FFBD78":"AF5608")));
        RecordPath("保存位置",item.FilePath,"");
        if(warning)
        {
            Panel.Children.Add(PrimaryAction("重新校验 SHA-256",()=>_ = Recheck(item),"\uE73E"));
            if(item.LastCheck==DownloadCheck.Mismatch)
                DetailAction("\uE8B7","在文件夹中显示",()=>_ = RevealDownload(item));
        }
        else Panel.Children.Add(PrimaryAction("在文件夹中显示",()=>_ = RevealDownload(item),"\uE8B7"));
        Panel.Children.Add(Rule());
        Panel.Children.Add(Text("下载来源",13,false,Muted));
        Panel.Children.Add(Text(item.Host,15,true));
        if(item.PackageId is { } id)Panel.Children.Add(TrimLine(Text("WinGet  ·  "+id,13,false,Muted),2));
        if(!warning)Panel.Children.Add(Text(message,13,false,Muted));
        if(item.CheckedAt is { } time)
            Panel.Children.Add(Text("上次检查  "+time.ToLocalTime().ToString("yyyy-MM-dd  HH:mm"),12,false,Muted));
        if(!warning)DetailAction("\uE73E","重新校验 SHA-256",()=>_ = Recheck(item));
        DetailAction("\uE8C8","复制原始 SHA-256",()=>Copy(item.Sha256),item.Sha256);
        if(item.PackageId is { } packageId && OnlineCatalog.IsId(packageId))
            DetailAction("\uE774","重新查询来源",()=>_ = FindPackage(item.Name,packageId));
        else if(product!=null)
            DetailAction("\uE896","查看安装计划",()=>PlanFor(product));
        Panel.Children.Add(Rule());
        DetailAction("\uE74D","移除下载记录",()=>_ = RemoveDownloads(item));
    }
}
