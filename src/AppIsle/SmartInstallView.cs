using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    CancellationTokenSource? setupCancellation;
    InstallRecord? runningJob;
    ProgressBar? downloadBar;
    TextBlock? percentLabel;
    int downloadPercent=-1;
    bool SetupBusy=>setupCancellation!=null || upgradeQueue!=null || removalBusy;
    static string ArchLabel=>RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

    void SmartSection(InstallPath path,InstallRecord? pending)
    {
        if(InstallerCatalog.Native(plan.Folder) is not { } recipe){PublisherSection(path,pending);return;}
        var body=new StackPanel{Spacing=9};
        bool git=plan.Folder=="Git";
        var heading=Row(Glyph("\uE72E",16,Blue),Text(git?"官网下载与安装":"智能安装",16,true));
        body.Children.Add(Pair(heading,Tag(recipe.Version+"  ·  "+ArchLabel,true)));
        string? block=null;
        if(SetupBusy)block="正在处理安装任务，请完成后再试。";
        else if(OnDevice(plan).Count>0)block="本机已安装此软件。为避免覆盖，智能安装仅用于全新安装。";
        else if(path.Path==null)block="请先设置可用的安装目录。";
        else if(pending!=null && !string.Equals(path.Path,pending.PlannedPath,StringComparison.OrdinalIgnoreCase))
            block="当前规则与已保存的计划不同，请先处理原计划。";
        else
        {
            try { InstallTicket.Create(plan,State,RuntimeInformation.OSArchitecture); }
            catch(Exception ex){block=ex.Message;}
        }
        body.Children.Add(Text(block??recipe.Scope+"  ·  下载官方包，校验后安装并核对实际位置",13,false,Muted));
        if(block==null)
        {
            var install=PrimaryAction(git?"查官网并按目录安装":"锁定路径并安装",()=>_ = BeginSmart(),"\uE896");
            install.IsEnabled=inventoryReady && !savingPlan && !readOnly && transfer==null;
            body.Children.Add(install);
        }
        else if(runningJob!=null)
        {
            var job=runningJob;
            body.Children.Add(ButtonOf("查看安装进度",()=>ShowRecord(job)));
        }
        else if(path.Path==null && OnDevice(plan).Count==0)
            body.Children.Add(ButtonOf("设置目录规则",()=>ChangeInstallTab(1)));
        var download=ButtonOf("仅下载安装包",()=>_ = SavePackage(plan),flat:true);
        download.Foreground=Blue;download.IsEnabled=transfer==null && !SetupBusy;
        if(git)
        {
            var refresh=ButtonOf(GitWebsite.Latest==null?"查询官网版本":"刷新官网版本",()=>_ = RefreshGit(),flat:true);
            refresh.Foreground=Blue;refresh.IsEnabled=download.IsEnabled;
            body.Children.Add(Row(download,refresh));
        }
        else body.Children.Add(download);
        Page.Children.Add(new Border{Child=body,Background=Ink("4596F8",Dark?(byte)34:(byte)19),
            CornerRadius=new(15),Padding=new(16,13,16,15)});
    }

    Task<bool> ConfirmLocked(InstallTicket ticket,DownloadRecord? cached=null)
    {
        var body=new StackPanel{Spacing=11};
        var recipe=ticket.Recipe;
        body.Children.Add(Leading(ProductBadge(ticket.Product,44),Text($"{ticket.Product.Name}  {recipe.Version} · {ArchLabel}",16,true)));
        body.Children.Add(Text(recipe.Scope,14,true,Blue));
        body.Children.Add(Text("锁定的程序目录",13,false,Muted));
        var path=Text(ticket.Target,15,true);
        path.IsTextSelectionEnabled=true;
        body.Children.Add(path);
        body.Children.Add(Text("下载来源  "+new Uri(ticket.Payload.Url).Host,13));
        var hash=Text("SHA-256  "+ticket.Payload.Sha256,12,false,Muted);
        hash.IsTextSelectionEnabled=true;
        body.Children.Add(hash);
        if(cached!=null)
            body.Children.Add(Text("将复用 "+Path.GetFileName(cached.FilePath)+"。复制并重新核对官方摘要，文件不可用或不匹配时重新下载。",14,true,Blue));
        body.Children.Add(Text("校验通过后将自动运行官方安装器。主程序按指定路径安装，配置、快捷方式和缓存仍可能保存在其他目录。",14));
        if(State.RecordInstallChanges)body.Children.Add(Text(TraceHint,13,false,Muted));
        if(recipe.ProductId is "VSCode" or "Python" or "Git")
            body.Children.Add(Text("本次不会要求安装器将软件加入 PATH。",13,false,Muted));
        body.Children.Add(Text("请先阅读并同意软件许可条款。下载安装后会自动核对位置并保存记录。",13,false,Muted));
        var license=new HyperlinkButton{Content="查看许可条款",Padding=new(0)};
        var address=recipe.ProductId switch
        {
            "7-Zip"=>"https://www.7-zip.org/license.txt",
            "Git"=>"https://github.com/git-for-windows/build-extra/blob/HEAD/LICENSE.txt",
            "Python"=>"https://docs.python.org/3.14/license.html",
            "VSCode"=>"https://code.visualstudio.com/license",
            _=>"https://github.com/sumatrapdfreader/sumatrapdf/blob/master/COPYING"
        };
        license.Click+=(_,_)=>Try(()=>{if(!App.Smoke)ShellLibrary.OpenSite(new Uri(address));});
        body.Children.Add(license);
        return Confirm("确认智能安装",body,"同意并安装");
    }

    void DrawProgress(InstallRecord record,StackPanel lines)
    {
        bool downloading=record.Status==InstallStatus.Downloading;
        int step=downloading?0:record.Status==InstallStatus.Installing?1:2;
        var stages=Row();
        stages.Spacing=6;
        var names=new[]{"下载校验","安装","核对位置"};
        for(int i=0;i<names.Length;i++)
        {
            if(i>0)stages.Children.Add(Glyph("\uE76C",10,Muted));
            stages.Children.Add(Text(names[i],12,step==i,i<=step?Blue:Muted));
        }
        var percent=Text(downloading && downloadPercent>=0?downloadPercent+"%":"",12,true,Blue);
        if(!downloading && runningJob?.Id==record.Id)
        {
            activityRow=percent;
            percent.Text=InstallMonitor.DisplayTime(DateTimeOffset.Now-(record.Started??record.Created));
        }
        var caption=Pair(stages,percent);caption.Margin=new(0,7,0,0);
        lines.Children.Add(caption);
        var bar=new ProgressBar{IsIndeterminate=!downloading || downloadPercent<0,Value=Math.Max(0,downloadPercent),
            HorizontalAlignment=Stretch,Margin=new(0,5,0,5)};
        AutomationProperties.SetName(bar,StatusName(record.Status));
        lines.Children.Add(bar);
        if(downloading){downloadBar=bar;percentLabel=percent;}
    }

    void ActiveActions(InstallRecord record)
    {
        RunningDetails(record);
        if(record.Status==InstallStatus.Downloading && setupCancellation!=null)
        {
            var token=setupCancellation;
            Panel.Children.Add(ButtonOf("取消下载",()=>{if(runningJob?.Status==InstallStatus.Downloading)token.Cancel();}));
        }
    }

    bool SaveStage(InstallRecord record)
    {
        var next=State.InstallHistory.Where(r=>r.Id!=record.Id).Prepend(record).ToList();
        if(!WriteHistory(next))return false;
        bool first=runningJob==null;
        runningJob=record;
        TrackStage(record);
        if(first && CurrentPage=="安装管理")ShowRecord(record);
        else if(CurrentPage=="安装管理")RenderContent(false);
        else UpdateTaskBanner();
        return true;
    }

    async Task BeginSmart()
    {
        if(SetupBusy || transfer!=null || savingPlan || readOnly || !inventoryReady)return;
        if(App.Smoke || App.TestUI){Notify("测试模式不执行安装。");return;}
        if(updating){Notify("请等待归屿检查更新完成。");return;}
        var state=State;
        var item=plan;
        if(item.Folder=="Git" && (!await RefreshGit() || item!=plan || state!=State ||
            CurrentPage!="安装管理" || installTab!=0))return;
        try
        {
            var ticket=InstallTicket.Create(item,State,RuntimeInformation.OSArchitecture);
            var cached=pickedInstaller!=null && InstallerDownload.Matches(pickedInstaller,ticket)
                ?pickedInstaller:state.Downloads.FirstOrDefault(d=>InstallerDownload.Matches(d,ticket));
            if(!await ConfirmLocked(ticket,cached) || state!=State || item!=plan || SetupBusy || updating)return;
            var pending=State.InstallHistory.FirstOrDefault(r=>r.ProductId==item.Folder && r.Status==InstallStatus.Pending);
            using var cancel=new CancellationTokenSource();
            setupCancellation=cancel;
            downloadPercent=-1;
            downloadBar=null;
            percentLabel=null;
            var progress=new Progress<int>(value=>
            {
                if(setupCancellation!=cancel || runningJob?.Status!=InstallStatus.Downloading)return;
                downloadPercent=value;
                if(downloadBar!=null){downloadBar.IsIndeterminate=false;downloadBar.Value=value;}
                if(percentLabel!=null)percentLabel.Text=value+"%";
            });
            using var runtime=new WindowsInstallRuntime(ticket,progress,cached);
            Foot.Text="正在检查本机已有安装和目标目录…";
            bool Persist(InstallRecord record)=>state==State && !readOnly && SaveStage(
                cached!=null && record.Status==InstallStatus.Downloading ?
                    record with {Message="正在准备并核对安装包，优先使用本地副本。"} : record);
            var result=await InstallEngine.Run(ticket,state,pending,runtime,Persist,cancel.Token,WindowsInstallProbe.Instance);
            bool saved=Persist(result);
            if(!saved)Notify("安装记录未能写入，请检查本机存储并重新核对软件。",true);
            else Notify(item.Name+" · "+StatusName(result.Status)+"  "+result.Message,
                result.Status is InstallStatus.Failed or InstallStatus.Mismatch or InstallStatus.NeedsReview);
            if(result.ExitCode!=null)_ = Scan();
        }
        catch(Exception ex){Notify(ex.Message,true);}
        finally
        {
            StopTracking();
            setupCancellation=null;
            runningJob=null;
            downloadBar=null;
            percentLabel=null;
            if(CurrentPage=="安装管理")RenderContent(false);
        }
    }

    async Task RecheckSmart(InstallRecord record)
    {
        try
        {
            var entries=await ShellLibrary.OnSta(()=>InstalledApps.Enrich([]));
            var result=SmartInstall.Inspect(record,entries);
            if(UpdateRecord(record,result))Notify(result.Message??StatusName(result.Status));
        }
        catch(Exception){Notify("无法读取安装信息，请稍后重试。",true);}
    }
}
