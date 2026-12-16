using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    CancellationTokenSource? lookup;
    string? onlineQuery, lookupError, selectedId;
    List<PackageHit> hits=[];
    PackageDetails? selectedPackage;
    readonly Dictionary<string,PackageDetails> sources=[];

    void ResetLookup()
    {
        lookup?.Cancel();
        lookup=null;
        onlineQuery=lookupError=selectedId=null;
        hits=[];
        selectedPackage=null;
    }

    async Task SearchWeb(string? exactId=null)
    {
        if(CurrentPage!="找软件")return;
        if(Query.Length==0 && exactId==null)
        {
            Search.Focus(FocusState.Programmatic);
            Notify("输入软件名称后按 Enter，查询发布者主页和 Windows 安装包。");
            return;
        }
        ResetLookup();
        onlineQuery=Query;
        using var request=new CancellationTokenSource();
        lookup=request;
        RenderContent(true);
        try
        {
            var results=exactId==null?await OnlineCatalog.Search(onlineQuery,request.Token):
                new List<PackageHit>{new(exactId,exactId,"")};
            if(lookup!=request)return;
            hits=results;
            if(hits.Count>0)await SelectHit(hits[0].Id);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(lookup==request)lookupError=ex.Message;}
        finally
        {
            if(lookup==request){lookup=null;if(CurrentPage=="找软件")RenderContent(false);}
        }
    }

    async Task SelectHit(string id)
    {
        lookup?.Cancel();
        using var request=new CancellationTokenSource();
        lookup=request;
        selectedId=id;
        lookupError=null;
        selectedPackage=null;
        RenderContent(false);
        try
        {
            var package=await OnlineCatalog.Details(id,request.Token);
            if(lookup!=request)return;
            selectedPackage=package;
            int index=hits.FindIndex(h=>h.Id==id);
            if(index>=0)hits[index]=package.Hit;
            var product=OnlineInstall.ProductFor(package);
            sources[product.Folder]=package;
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(lookup==request)lookupError=ex.Message;}
        finally
        {
            if(lookup==request){lookup=null;if(CurrentPage=="找软件")RenderContent(false);}
        }
    }

    Product WithPackageCategory(Product item)=>item.Folder.StartsWith("WinGet.")?
        item with {Group=State.PackageCategories.GetValueOrDefault(item.Folder,"其他")}:item;

    Task FindPublisher(Product item)=>FindPackage(item.Name,OnlineInstall.Id(item));

    async Task FindPackage(string query,string? id)
    {
        Navigate("找软件");
        Search.Text=query;
        await Task.Yield();
        if(CurrentPage=="找软件" && Query==query)await SearchWeb(id);
    }

    void RenderOnline()
    {
        var back=ButtonOf(Row(Glyph("\uE76B",12,Blue),Text("内置清单",14,false,Blue)),
            ()=>{ResetLookup();RenderContent(true);},"返回内置清单",flat:true);
        var status=lookup!=null?"查询中…":$"{hits.Count} 个结果";
        Bar.Children.Add(Pair(Row(back,Tag("官网搜索",true)),Text(status,13,false,Muted)));
        if(lookup!=null)Bar.Children.Add(new ProgressBar{IsIndeterminate=true});
        Foot.Text="来自 Microsoft WinGet 社区清单  ·  请核对发布者和网址";
        if(hits.Count==0)
        {
            Info(lookup!=null?"正在查询软件源":lookupError==null?"未找到对应的软件":"暂时无法查询",
                lookupError??(lookup!=null?"正在读取发布者和版本信息…":"试试完整的软件名称、英文名或软件包 ID。"),glyph:"\uE721");
            if(lookup==null)Page.Children.Add(ButtonOf("重新查询",()=>_ = SearchWeb()));
            Panel.Children.Add(Text("官网搜索",17,true));
            Panel.Children.Add(Text("通过 WinGet 查找项目主页和发布者提供的下载地址。搜索结果不会自动下载或安装。",14,false,Muted));
            return;
        }
        foreach(var hit in hits)
        {
            bool active=selectedId==hit.Id;
            var lines=new StackPanel{Spacing=5};
            lines.Children.Add(TrimLine(Text(hit.Name,15,true)));
            lines.Children.Add(TrimLine(Text(hit.Id,13,false,active?Blue:Muted)));
            if(sources.Values.FirstOrDefault(p=>p.Hit.Id==hit.Id) is { } known)
                lines.Children.Add(TrimLine(Text(known.Homepage.IdnHost,12,false,Muted)));
            var icon=new Border{Width=40,Height=40,CornerRadius=new(11),Background=Surface,Child=Glyph("\uE774",19,Blue)};
            var row=ButtonOf(Pair(Leading(icon,lines),Tag(hit.Version.Length==0?"详细信息":hit.Version,active)),
                ()=>_ = SelectHit(hit.Id),hit.Name+" · "+hit.Id,flat:true);
            row.Background=active?Ink("4A95FF",Dark?(byte)47:(byte)27):Clear;
            row.CornerRadius=new(15);row.Padding=new(13,12,13,12);
            row.HorizontalAlignment=row.HorizontalContentAlignment=Stretch;
            Page.Children.Add(row);
        }
        if(selectedPackage is not { } package)
        {
            Panel.Children.Add(Text(lookup!=null?"正在核对来源…":"无法获取下载资料",16,true));
            if(lookupError!=null)Panel.Children.Add(Text(lookupError,14,false,Muted));
            if(lookup==null && selectedId is { } id)DetailAction("\uE72C","重新查询",()=>_ = SelectHit(id));
            if(lookup==null && hits.Count==1)DetailAction("\uE721","按名称搜索",()=>_ = SearchWeb());
            return;
        }
        var item=OnlineInstall.ProductFor(package);
        Panel.Children.Add(Text(package.Hit.Name,19,true));
        Panel.Children.Add(Text(package.Publisher,14,false,Muted));
        Panel.Children.Add(Tag(package.Hit.Version+"  ·  "+ArchLabel,true));
        Panel.Children.Add(Rule());
        Panel.Children.Add(Text("项目主页",13,false,Muted));
        var host=Text(package.Homepage.IdnHost,14,true,Blue);host.IsTextSelectionEnabled=true;
        Panel.Children.Add(Pair(host,IconButton("\uE8C8","复制主页链接",()=>Copy(package.Homepage.AbsoluteUri))));
        DetailAction("\uE8A7","打开项目主页",()=>{if(!App.Smoke)ShellLibrary.OpenSite(package.Homepage);},package.Homepage.AbsoluteUri);
        if(package.Link!=null && package.Digest!=null)
        {
            Panel.Children.Add(Text("安装包来源",13,false,Muted));
            Panel.Children.Add(Text(package.Link.IdnHost,14,true));
            DetailAction("\uE8C8","复制下载链接",()=>Copy(package.Link.AbsoluteUri),package.Link.AbsoluteUri);
            DetailAction("\uE8C8","复制 SHA-256",()=>Copy(package.Digest));
        }
        else Panel.Children.Add(Text("未找到匹配当前架构且带校验值的安装包，可查看项目主页。",13,false,Muted));
        Panel.Children.Add(Rule());
        bool native=InstallerCatalog.Native(item.Folder)!=null;
        if(!native && package.CanInstall)Panel.Children.Add(Text(package.InstallHint,13,false,Muted));
        if(native || package.CanInstall)
            Panel.Children.Add(PrimaryAction("选择安装目录",()=>PlanFor(item),"\uE8B7"));
        if(package.CanSave)
        {
            var save=ButtonOf("仅下载安装包",()=>_ = SavePackage(item,package),primary:!native && !package.CanInstall);
            save.HorizontalAlignment=Stretch;
            Panel.Children.Add(save);
        }
        if(!native && !package.CanInstall)
        {
            Panel.Children.Add(Text(package.InstallHint,13,false,Muted));
            DetailAction("\uE8B7","查看建议安装路径",()=>PlanFor(item));
        }
        if(native)Panel.Children.Add(Text("智能安装将再次确认适配的版本和来源，版本可能与此清单不同。",13,false,Muted));
    }
}
