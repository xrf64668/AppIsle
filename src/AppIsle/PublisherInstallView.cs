using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    CancellationTokenSource? transfer;
    string transferTitle="";
    TextBlock? transferLabel;

    void RenderTransfer()
    {
        var current=transfer!;
        transferLabel=TrimLine(Text(transferTitle,14,true,Blue));
        var cancel=ButtonOf("取消",()=>{if(transfer==current)current.Cancel();},flat:true);
        Bar.Children.Add(Pair(transferLabel,cancel));
        Bar.Children.Add(new ProgressBar{IsIndeterminate=true});
    }

    async Task<bool> RefreshGit()
    {
        if(transfer!=null || SetupBusy || App.Smoke || App.TestUI)return false;
        using var cancel=new CancellationTokenSource();
        transfer=cancel;
        transferTitle="正在查询 Git 官网";
        RenderContent(false);
        try
        {
            await GitWebsite.Refresh(cancel.Token);
            Notify("Git 官网稳定版  "+GitWebsite.Latest!.Version+"  ·  "+ArchLabel);
            return true;
        }
        catch(OperationCanceledException){Notify(cancel.IsCancellationRequested?"已取消查询。":"查询 Git 官网超时，请重试。");}
        catch(Exception ex){Notify(ex is InvalidDataException?ex.Message:"未能核对 Git 官网的稳定版和摘要，请稍后再试。",true);}
        finally {transfer=null;RenderContent(false);}
        return false;
    }

    async Task SavePackage(Product item,PackageDetails? package=null)
    {
        if(App.Smoke || App.TestUI){Notify("测试窗口不下载软件。");return;}
        if(SetupBusy || transfer!=null || updating){Notify("请等待当前任务完成。");return;}
        try
        {
            if(package==null && item.Folder=="Git" && !await RefreshGit())return;
            var recipe=InstallerCatalog.Native(item.Folder);
            var payload=recipe?.For(RuntimeInformation.OSArchitecture);
            string title=package?.Hit.Name??item.Name;
            string url=package?.Link?.AbsoluteUri??payload?.Url??throw new InvalidOperationException("安装包不可用。");
            var body=new StackPanel{Spacing=9};
            body.Children.Add(Text(title+"  ·  "+(package?.Hit.Version??recipe?.Version)+"  ·  "+ArchLabel,16,true));
            body.Children.Add(Text("下载地址",13,false,Muted));
            var link=Text(url,13);link.IsTextSelectionEnabled=true;body.Children.Add(link);
            body.Children.Add(Text("SHA-256  "+(package?.Digest??payload!.Sha256),12,false,Muted));
            body.Children.Add(Text("请核对来源。校验通过后保存到你选择的文件夹，不会自动运行。",14));
            string fileName=package?.DownloadName??Path.GetFileName(url);
            var folder=await ConfirmDownload(body);
            while(folder!=null && DownloadHistory.Occupied(folder,fileName))
            {
                var warning=new StackPanel{Spacing=10};
                warning.Children.Add(Text(fileName,15,true));
                warning.Children.Add(Text("这个位置已被占用。归屿会保留原文件，你可以另选目录，或取消后到下载中心核对已有安装包。",14));
                if(!await Confirm("已有同名文件",warning,"另选目录"))return;
                folder=await PickDownloadFolder();
            }
            if(folder==null || transfer!=null || SetupBusy || updating)return;
            using var cancel=new CancellationTokenSource();
            transfer=cancel;
            transferTitle="下载并校验  ·  "+title;
            RenderContent(false);
            try
            {
                string destination;
                if(package!=null)
                    destination=await OnlineCatalog.Download(package,folder,cancel.Token);
                else
                {
                    var progress=new Progress<int>(percent=>
                    {
                        if(transfer==cancel && transferLabel!=null)transferLabel.Text=transferTitle+"  "+percent+"%";
                    });
                    using var file=await InstallerDownload.Prepare(recipe!,payload!,progress,cancel.Token);
                    destination=await InstallerDownload.Save(file.FileName,folder,fileName,payload!.Sha256,cancel.Token);
                }
                DownloadComplete(item,destination,package,recipe);
            }
            finally {transfer=null;RenderContent(false);}
        }
        catch(OperationCanceledException){Notify("下载已取消或超时。");}
        catch(Exception ex){Notify("下载未完成。"+ex.Message,true);}
    }

    async Task QueryInstaller(Product item)
    {
        if(transfer!=null || SetupBusy){Notify("请等待当前任务完成。");return;}
        var id=OnlineInstall.Id(item)??sources.GetValueOrDefault(item.Folder)?.Hit.Id;
        if(id==null){await FindPublisher(item);return;}
        using var cancel=new CancellationTokenSource();
        transfer=cancel;
        transferTitle="正在检查安装方式  ·  "+item.Name;
        RenderContent(false);
        try
        {
            var result=await OnlineCatalog.Details(id,cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if(OnlineInstall.ProductFor(result).Folder!=item.Folder)
                throw new InvalidDataException("无法确认软件标识，请重新查询。");
            sources[item.Folder]=result;
            if(CurrentPage=="安装管理" && plan.Folder==item.Folder)Notify(item.Name+"  ·  "+result.InstallHint);
        }
        catch(OperationCanceledException){Notify("已取消检查。");}
        catch(Exception ex){Notify("查询未完成。"+ex.Message,true);}
        finally {transfer=null;RenderContent(false);}
    }

    void PublisherSection(InstallPath path,InstallRecord? pending)
    {
        if(!sources.TryGetValue(plan.Folder,out var package))
        {
            var find=PrimaryAction(OnlineInstall.Id(plan)==null?"查询官网安装包":"检查智能安装支持",()=>_ = QueryInstaller(plan),"\uE774");
            find.IsEnabled=transfer==null && !SetupBusy;
            Page.Children.Add(find);
            return;
        }
        var body=new StackPanel{Spacing=10};
        body.Children.Add(Pair(TrimLine(Text("WinGet  ·  "+package.Publisher,14,true)),Tag(package.Hit.Version,true)));
        if(package.Link!=null)body.Children.Add(Text("下载来源  "+package.Link.IdnHost,13,false,Muted));
        if(!package.CanInstall)body.Children.Add(Text(package.InstallHint,14,false,Muted));
        if(package.CanInstall)
        {
            string? block=null;
            if(SetupBusy || transfer!=null || readOnly || !inventoryReady)block="请等待应用库或其他任务完成。";
            else if(OnDevice(plan).Count>0)block="本机已有该软件，无法覆盖安装。";
            else
            {
                try {OnlineInstall.Create(plan,package,path,pending);}
                catch(Exception ex){block=ex.Message;}
            }
            body.Children.Add(Text(block??package.InstallHint,13,false,Muted));
            var install=PrimaryAction(package.InstallAction,()=>_ = InstallOnline(plan,package),"\uE896");
            install.IsEnabled=block==null;
            body.Children.Add(install);
        }
        var actions=Row();
        if(package.CanSave)actions.Children.Add(ButtonOf("仅下载安装包",()=>_ = SavePackage(plan,package)));
        actions.Children.Add(ButtonOf("重新查询",()=>_ = QueryInstaller(plan),flat:true));
        body.Children.Add(actions);
        Page.Children.Add(new Border{Child=body,Background=Surface,Padding=new(15),CornerRadius=new(15)});
    }

    async Task InstallOnline(Product item,PackageDetails package)
    {
        if(App.Smoke || App.TestUI || SetupBusy || updating || transfer!=null || savingPlan || readOnly)return;
        var state=State;
        var path=InstallPaths.Resolve(state,item);
        var pending=state.InstallHistory.FirstOrDefault(r=>r.Status==InstallStatus.Pending && r.ProductId==item.Folder);
        try
        {
            var job=OnlineInstall.Create(item,package,path,pending);
            var body=new StackPanel{Spacing=9};
            body.Children.Add(Text(package.Hit.Name+"  ·  "+package.Hit.Version,16,true));
            body.Children.Add(Text(package.Hit.Id+"  ·  "+package.Family+"  ·  "+package.Publisher,13,false,Muted));
            body.Children.Add(Text(path.Path!,15,true));
            body.Children.Add(Text("主页  "+package.Homepage.IdnHost+"\n下载  "+package.Link!.IdnHost,13));
            body.Children.Add(Text("SHA-256  "+package.Digest,12,false,Muted));
            body.Children.Add(Text("将由 WinGet 安装此版本，可能请求管理员权限、修改 PATH 或文件关联。安装器可能忽略目录参数，完成后会核对位置。",14));
            if(state.RecordInstallChanges)body.Children.Add(Text(TraceHint,13,false,Muted));
            var license=new HyperlinkButton{Content="查看软件许可",Padding=new(0)};
            license.Click+=(_,_)=>Try(()=>ShellLibrary.OpenSite(package.License!));
            body.Children.Add(license);
            var consent=await ConfirmInstaller(body,package);
            if(!consent.Accepted || state!=State || plan!=item ||
                updating || transfer!=null || SetupBusy || savingPlan)return;
            using var busy=new CancellationTokenSource();
            setupCancellation=busy;
            try
            {
                var inventory=await ShellLibrary.OnSta(()=>InstalledApps.Enrich([]));
                if(inventory.Any(a=>a.Install!=null && (OnlineInstall.Matches(package.Hit.Name,a.Install) ||
                    InstallJournal.Identify(a)==item)))throw new InvalidOperationException("已找到本机安装，未执行覆盖或升级。");
                if(state!=State || InstallPaths.Resolve(state,item)!=path)throw new InvalidOperationException("安装目录已变化，请重新确认。");
                job=job with {Started=DateTimeOffset.Now};
                if(!SaveStage(job))return;
                InstallRecord result;
                try
                {
                    InstallTrace? trace=null;
                    bool recordChanges=state.RecordInstallChanges;
                    int exit=await OnlineCatalog.Install(package,path.Path!,consent.AllowDefaultLocation,()=>
                    {
                        if(recordChanges)trace=InstallTrace.Begin(job,WindowsInstallProbe.Instance);
                    });
                    job=job with {Status=InstallStatus.Verifying,ExitCode=exit,VerifyingAt=DateTimeOffset.Now,Message="正在核对系统安装位置。"};
                    SaveStage(job);
                    for(int pass=0;;pass++)
                    {
                        if(pass>0)await Task.Delay(1000);
                        // A missing InstallLocation may need the shell's actual launch target.
                        var installed=await ShellLibrary.OnSta(()=>pass==0 ? InstalledApps.Enrich([]) : ShellLibrary.Read([]));
                        result=OnlineInstall.Inspect(job,installed);
                        if(exit!=0 || pass>=2 || result.Status!=InstallStatus.NeedsReview)break;
                    }
                    if(trace!=null && state.RecordInstallChanges)result=await trace.Finish(result);
                }
                catch(Exception ex)
                {
                    result=SmartInstall.End(job,job.ExitCode==null?InstallStatus.Failed:InstallStatus.NeedsReview,ex.Message);
                }
                if(state==State && SaveStage(result))Notify(result.Message!,result.Status!=InstallStatus.Verified);
                else Notify("无法保存结果，请在 Windows 中检查安装位置。",true);
                if(result.ExitCode!=null)_ = Scan();
            }
            finally {StopTracking();setupCancellation=null;runningJob=null;RenderContent(false);}
        }
        catch(Exception ex){Notify(ex.Message,true);}
    }

    async Task<(bool Accepted,bool AllowDefaultLocation)> ConfirmInstaller(StackPanel body,PackageDetails package)
    {
        if(!package.NeedsConsent)return (await Confirm("确认按目录安装",body,"同意并安装"),false);
        var consent=new CheckBox{Content=Text("我接受安装器可能改用默认目录，仅限本次。",14)};
        body.Children.Add(consent);
        var dialog=new ContentDialog{Title="确认安装位置",Content=body,XamlRoot=Root.XamlRoot,
            RequestedTheme=Root.RequestedTheme,PrimaryButtonText="同意并尝试安装",CloseButtonText="取消",IsPrimaryButtonEnabled=false};
        consent.Checked+=(_,_)=>dialog.IsPrimaryButtonEnabled=true;
        consent.Unchecked+=(_,_)=>dialog.IsPrimaryButtonEnabled=false;
        bool accepted=await dialog.ShowAsync()==ContentDialogResult.Primary && consent.IsChecked==true;
        return (accepted,accepted);
    }
}
