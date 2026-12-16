using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using LinearGradientBrush = Microsoft.UI.Xaml.Media.LinearGradientBrush;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    Product plan = Catalog.All[0];
    Product? focusedProduct;
    string? catalogCategory;
    int catalogScope;
    Dictionary<string, List<Entry>> installedByProduct = [];
    bool inventoryReady;

    List<Entry> OnDevice(Product product) => product.Folder.StartsWith("WinGet.") ?
        model.Apps.Where(a=>a.Install!=null && OnlineInstall.Matches(product.Name,a.Install)).ToList() :
        installedByProduct.GetValueOrDefault(product.Folder) ?? [];
    List<Installation> CurrentInstalls(Product product) => OnDevice(product)
        .Select(a=>a.Install!).DistinctBy(i=>i.Id, StringComparer.OrdinalIgnoreCase).ToList();

    void RefreshInstallations(List<Entry> apps)
    {
        installedByProduct = apps.Select(a=>(App:a,Product:InstallJournal.Identify(a)))
            .Where(pair=>pair.Product!=null).GroupBy(pair=>pair.Product!.Folder)
            .ToDictionary(g=>g.Key,g=>g.Select(pair=>pair.App).ToList());
        inventoryReady=true;
        var next = State.InstallHistory.Select(r=>r.InProgress && r.Id!=runningJob?.Id ? SmartInstall.Interrupted(r,apps) :
            r.Status==InstallStatus.Pending && r.PackageName!=null
                ? InstallJournal.Review(r,apps.Select(e=>e.Install).OfType<Installation>()) :
            r.Status==InstallStatus.Pending && Catalog.ById(r.ProductId) is { } item
                ? InstallJournal.Review(r,CurrentInstalls(item)) : r).ToList();
        int changed=next.Zip(State.InstallHistory).Count(pair=>pair.First!=pair.Second);
        if (changed>0 && WriteHistory(next)) Notify($"已更新 {changed} 条记录，可在安装记录中查看。");
        else if(changed==0 && !SetupBusy && CurrentPage=="安装管理" && installTab==2 &&
            !State.InstallHistory.Any(r=>r.Id==selectedRecord && r.InstallerVersion!=null))
            Notify(next.Any(r=>r.Status==InstallStatus.Pending)?"已核对，暂未检测到明确的新增安装或版本变化。":"已刷新本机软件，没有待核对的计划。");
    }

    Border Tabs(string[] names,int active,Action<int> choose)
    {
        var tabs=Row();tabs.Spacing=0;
        for (int i=0;i<names.Length;i++)
        {
            int index=i;
            bool selected=i==active;
            var button=ButtonOf(Text(names[i],13,selected,selected?Blue:Muted),()=>choose(index),names[i],flat:true);
            double pad=LibraryWidth<480?7:14;
            button.Padding=new(pad,5,pad,5);button.MinHeight=30;button.CornerRadius=new(9);
            if(selected)button.Background=Dark?Ink("474D57"):White;
            tabs.Children.Add(button);
        }
        return new Border{ Child=tabs, Background=Surface, CornerRadius=new(12), Padding=new(3),
            HorizontalAlignment=Left,VerticalAlignment=VerticalAlignment.Center };
    }

    static TextBlock TrimLine(TextBlock label,int lines=1)
    {
        label.MaxLines=lines;
        label.TextTrimming=TextTrimming.CharacterEllipsis;
        return label;
    }

    Border Tag(string label,bool accent=false)
    {
        return new Border{Background=accent?Ink("388BED",28):Surface,CornerRadius=new(8),
            HorizontalAlignment=Left,VerticalAlignment=VerticalAlignment.Center,Padding=new(8,4,8,4),
            Child=Text(label,12,accent,accent?Blue:Muted)};
    }

    FrameworkElement ProductBadge(Product product,double side)
    {
        var installed=OnDevice(product).FirstOrDefault(a=>icons.ContainsKey(a.Key) || a.IconPath!=null);
        if(installed!=null) return AppIcon(installed,side);
        var (symbol,tone) = product.Folder switch
        {
            "7-Zip"=>("7z","3F4652"), "PeaZip"=>("P","09865D"), "WeChat"=>("微","0B9C57"),
            "QQ"=>("QQ","1789DC"), "Chrome"=>("Ch","3883E3"), "Edge"=>("E","078DAD"),
            "Firefox"=>("Fx","DE5934"), "VSCode"=>("VS","137BCB"), "VisualStudio"=>("VS","7A59C4"),
            "NodeJS"=>("JS","458849"), "dotnet"=>(".N","7751C6"), "Git"=>("Git","D45135"),
            "Obsidian"=>("Ob","7654CD"), "Notion"=>("N","353A44"), "Blender"=>("B","DE7635"),
            "Figma"=>("Fi","9F56BB"), "VLC"=>("V","DB711A"), "CloudMusic"=>("云","D64758"),
            "Spotify"=>("S","148858"), "Steam"=>("S","245788"), "WPS"=>("W","D55A5A"),
            "Teams"=>("T","676AC3"), "OBS"=>("OBS","384052"), "Everything"=>("E","D3722F"),
            "Python"=>("Py","3679AB"), "Java"=>("J","C44D36"), "Go"=>("Go","238EAD"),
            "DingTalk"=>("钉","2385DB"), "TencentMeeting"=>("会","386DE8"), "Feishu"=>("飞","187ED7"),
            _=>(product.Name[..1],product.Category switch
            {
                "设计创作"=>"9361CA","沟通协作"=>"188E9E","影音娱乐"=>"C05E87",
                "办公学习"=>"427CCA","开发环境"=>"457F7A","实用工具"=>"4C7198",_=>"525FC2"
            })
        };
        var letter=Text(symbol,side*(symbol.Length>2?.34:symbol.Length==2?.4:.5),true,White);
        letter.HorizontalAlignment=Center;
        var fill=new LinearGradientBrush
        {
            StartPoint=new(0,0),EndPoint=new(.6,1),
            GradientStops={new(){Color=Ink(tone,195).Color,Offset=0},new(){Color=Ink(tone).Color,Offset=1}}
        };
        return new Border{Width=side,Height=side,CornerRadius=new(side*.245),Background=fill,Child=letter,
            HorizontalAlignment=Center,VerticalAlignment=VerticalAlignment.Center};
    }

    static Grid Leading(FrameworkElement icon,FrameworkElement body,double gap=13)
    {
        var grid=new Grid{ColumnSpacing=gap};
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new());
        grid.Children.Add(icon);Grid.SetColumn(body,1);grid.Children.Add(body);
        return grid;
    }

    Button PrimaryAction(string label,Action action,string glyph="\uE8A7")
    {
        var button=ButtonOf(Row(Glyph(glyph,15),Text(label,14,true)),action,primary:true);
        AutomationProperties.SetName(button,label);
        button.HorizontalAlignment=Stretch;
        button.Height=40;button.CornerRadius=new(12);
        return button;
    }

    void OpenProduct(Product product)
    {
        if(App.Smoke) throw new InvalidOperationException("测试模式不打开网页。");
        if(Catalog.ById(product.Folder) is { } source)ShellLibrary.OpenSite(source.Site);
        else if(sources.TryGetValue(product.Folder,out var info))ShellLibrary.OpenSite(info.Homepage);
        else throw new InvalidOperationException("请重新查询项目主页。");
    }

    bool SupportsSmart(Product item)=>InstallerCatalog.Native(item.Folder)!=null ||
        sources.GetValueOrDefault(item.Folder)?.CanInstall==true;

    List<Product> CatalogResults() => Catalog.Search(Query,catalogCategory).Where(p=>catalogScope switch
    {
        1=>State.SavedProducts.Contains(p.Folder),
        2=>OnDevice(p).Count>0,
        3=>SupportsSmart(p),
        _=>true
    }).ToList();

    void RenderCatalog()
    {
        if(onlineQuery!=null && onlineQuery==Query){RenderOnline();return;}
        var results=CatalogResults();
        if(focusedProduct==null || !results.Contains(focusedProduct))focusedProduct=results.FirstOrDefault();
        var tabs=Tabs(["全部软件","已收藏","本机已有","智能安装"],catalogScope,value=>
        {catalogScope=value;RenderContent(true);});
        var category=ButtonOf(Row(Text(catalogCategory??"全部分类",13),Glyph("\uE70D",11)),()=>{}, "筛选软件分类",flat:true);
        category.Padding=new(7,4,7,4);
        var categories=new MenuFlyout();
        foreach(var name in Catalog.Categories.Cast<string?>().Prepend(null))
            categories.Items.Add(Option(name??"全部分类",catalogCategory==name,()=>
            {catalogCategory=name;RenderContent(true);}));
        category.Flyout=categories;
        if(LibraryWidth<490){Bar.Children.Add(tabs);Bar.Children.Add(category);}
        else Bar.Children.Add(Pair(tabs,category));
        if(Query.Length==0 && catalogScope==0 && catalogCategory==null)
        {
            var suggestions=Row(Text("按用途找",13,false,Muted));
            suggestions.Spacing=6;
            foreach(var word in new[]{"解压文件","写代码","录屏","看视频","PDF"}.Take(LibraryWidth<440?3:5))
            {
                var chip=ButtonOf(Text(word,13,false,Blue),()=>Search.Text=word,flat:true);
                chip.Background=Ink("4B95EE",20); chip.Padding=new(10,4,10,4);
                chip.MinHeight=29; chip.CornerRadius=new(14);
                AutomationProperties.SetName(chip,"搜索"+word);
                suggestions.Children.Add(chip);
            }
            suggestions.Margin=new(3,6,0,5);Bar.Children.Add(suggestions);
        }
        if(results.Count==0)
        {
            var empty=new StackPanel{Margin=new(0,70,0,0),Spacing=12,HorizontalAlignment=Center};
            empty.Children.Add(Glyph("\uE721",32,Muted));
            empty.Children.Add(Text(catalogScope==1 && State.SavedProducts.Count==0 ?
                "还没有收藏软件":"没有匹配的软件",18,true));
            if(Query.Length>0)empty.Children.Add(PrimaryAction("联网搜索官网",()=>_ = SearchWeb(),"\uE774"));
            var reset=ButtonOf("查看全部软件",()=>{catalogCategory=null;catalogScope=0;Search.Text="";RenderContent(true);});
            reset.HorizontalAlignment=Center;empty.Children.Add(reset);
            Page.Children.Add(empty);
            Panel.Children.Add(Text("找不到软件？",17,true));
            Panel.Children.Add(Text("输入软件名后按 Enter，通过 WinGet 查询更多项目主页与下载链接。",14,false,Muted));
        }
        else
        {
            foreach(var product in results)
            {
                bool active=product==focusedProduct;
                var lines=new StackPanel{Spacing=4,VerticalAlignment=VerticalAlignment.Center};
                FrameworkElement name=TrimLine(Text(product.Name,15,true));
                if(State.SavedProducts.Contains(product.Folder))
                    name=Pair(name,Glyph("\uE735",14,Ink("EB9A21")));
                lines.Children.Add(name);
                lines.Children.Add(TrimLine(Text(product.Terms,13,false,Muted)));
                lines.Children.Add(TrimLine(Text(product.Site.Host,12,false,active?Blue:Muted)));
                var label=Leading(ProductBadge(product,46),lines);
                var go=ButtonOf(Row(Text("官网",13,true,Blue),Glyph("\uE8A7",12,Blue)),
                    ()=>OpenProduct(product),product.Name+" · "+product.Site.Host,flat:true);
                go.CornerRadius=new(16); go.MinHeight=31; go.Padding=new(12,4,12,4);
                go.Background=active && !Dark ? White : Surface;
                var actions=Row();
                if (OnDevice(product).Count>0 && LibraryWidth>460) actions.Children.Add(Tag("已安装"));
                else if(SupportsSmart(product) && LibraryWidth>480) actions.Children.Add(Tag("智能安装",true));
                actions.Children.Add(go);
                var select=ButtonOf(label,()=>{focusedProduct=product;RenderContent(false);},
                    product.Name+" · 查看详情",flat:true);
                select.HorizontalAlignment=Stretch; select.HorizontalContentAlignment=Stretch;
                select.Padding=new(11,9,0,9);
                Page.Children.Add(new Border{Background=active?Ink("4A95FF",Dark?(byte)47:(byte)27):Clear,
                    Child=Pair(select,actions),CornerRadius=new(15),Padding=new(0,0,11,0)});
            }
            RenderDiscoveryDetails(focusedProduct!);
        }
        Foot.Text=$"匹配 {results.Count} 款  ·  清单共 {Catalog.All.Count} 款  ·  无付费排名";
    }

    void ProductHeading(Product product)
    {
        Panel.Children.Add(ProductBadge(product,78));
        var title=Text(product.Name,20,true);title.TextAlignment=TextAlignment.Center;
        Panel.Children.Add(title);
        var subtitle=Text(product.Category,13,false,Muted);subtitle.TextAlignment=TextAlignment.Center;
        Panel.Children.Add(subtitle);
    }

    void SourceCard(Product product)
    {
        var stack=new StackPanel{Spacing=6};
        stack.Children.Add(Row(Glyph("\uE774",15,Blue),Text(product.Folder.StartsWith("WinGet.")?"项目主页 · WinGet":"开发者官网",13,true)));
        var link=Text(product.Site.Host,14,false,Blue);
        link.IsTextSelectionEnabled=true;
        stack.Children.Add(Pair(link,IconButton("\uE8C8","复制官网链接",()=>Copy(product.Site.AbsoluteUri))));
        ToolTipService.SetToolTip(stack,product.Site.AbsoluteUri);
        Panel.Children.Add(new Border{Child=stack,Background=Surface,CornerRadius=new(13),Padding=new(13,12,9,9)});
    }

    void RenderDiscoveryDetails(Product product)
    {
        ProductHeading(product);
        Panel.Children.Add(PrimaryAction("前往官网",()=>OpenProduct(product)));
        bool saved=State.SavedProducts.Contains(product.Folder);
        var favorite=IconButton(saved?"\uE735":"\uE734",saved?"取消收藏":"收藏软件",()=>
        {
            if(saved) State.SavedProducts.Remove(product.Folder); else State.SavedProducts.Add(product.Folder);
            if(!Save())
            {
                if(saved)State.SavedProducts.Add(product.Folder);else State.SavedProducts.Remove(product.Folder);
            }
            RenderContent(false);
        },saved);
        var installLabel=SupportsSmart(product) && OnDevice(product).Count==0?"智能安装":"规划安装";
        var install=ButtonOf(Row(Glyph("\uE896",15,Blue),Text(installLabel,14)),()=>PlanFor(product));
        install.HorizontalAlignment=Stretch;
        AutomationProperties.SetName(install,installLabel);
        Panel.Children.Add(Pair(install,favorite));
        Panel.Children.Add(Rule());
        SourceCard(product);
        DetailAction("\uE774","查询官网安装包",()=>_ = FindPublisher(product));
        var local=OnDevice(product).FirstOrDefault();
        if(local!=null)
        {
            Panel.Children.Add(Text("本机已有"+(local.Version==null?"":"  ·  "+local.Version),13,true));
            DetailAction("\uECA5","在应用库中查看",()=>
            {
                if(State.View==2) {State.View=1;Save();}
                model.Selected=local;details=true;
                Navigate("我的应用");Search.Text=local.Name;
            });
        }
        var path=InstallPaths.Resolve(State,product);
        Panel.Children.Add(Text("建议安装位置",13,false,Muted));
        Panel.Children.Add(Text(path.Path??path.Error!,14));
        if(path.Path==null)DetailAction("\uE8B7","设置目录规则",()=>PlanFor(product,1));
        Panel.Children.Add(Rule());
        Panel.Children.Add(Text("官网将在浏览器中打开。下载前请核对域名和安装选项。",13,false,Muted));
    }
}
