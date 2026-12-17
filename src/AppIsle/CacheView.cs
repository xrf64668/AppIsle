using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppIsle;

public sealed partial class MainWindow
{
    const string CacheNotice="归屿打开或在托盘运行时，核对桌面程序路径，定期统计本地与漫游目录中的常见缓存。只在本机保留最近一次统计，不保存缓存文件名或内容。";
    static string CacheSize(long bytes)=>bytes<1024?$"{bytes} B":Installation.FormatSize(bytes);
    static string CacheDelta(CacheReport report)=>report.Change switch
    {
        null=>"部分统计",0=>"无变化",long d when d>0=>"增加 "+CacheSize(d),long d=>"减少 "+CacheSize(-d)
    };
    CacheReport? LastCache(Installation app)=>!State.WatchRuntimeCache?null:
        cacheActive.TryGetValue(app.Id,out var active) && active.Matches(app)?active:
        State.CacheHistory.FirstOrDefault(r=>r.Matches(app));

    long CacheRegistration(Installation app)
    {
        var report=LastCache(app);
        if(report==null)return 0;
        try {return WindowsInstallProbe.Instance.Registration(app.Id)==report.Stamp?report.Stamp:0;}
        catch(Exception){return 0;}
    }

    void ChangeCacheSetting(bool enabled)
    {
        var state=State;
        var previous=state.CacheHistory;
        bool old=state.WatchRuntimeCache;
        state.WatchRuntimeCache=enabled;
        if(!enabled)state.CacheHistory=[];
        if(!Save())
        {
            state.WatchRuntimeCache=old;
            state.CacheHistory=previous;
        }
        else
        {
            StartCacheTracking();
            Notify(enabled?"已开启运行缓存追踪。":"已停止追踪并移除本机统计，应用缓存未改动。");
        }
        RenderContent(false);
    }

    void CacheSettings()
    {
        Page.Children.Add(Switch("运行缓存追踪",State.WatchRuntimeCache,ChangeCacheSetting));
        Page.Children.Add(Text(CacheNotice+"关闭后清空统计，不删除缓存。",13,false,Muted));
        if(State.WatchRuntimeCache)
        {
            var line=Text("",14,true);
            refreshCacheLabel=()=>line.Text=$"正在追踪 {cacheActive.Count} 款  ·  已记录 {State.CacheHistory.Count} 款";
            refreshCacheLabel();
            Page.Children.Add(Pair(line,ButtonOf("查看统计",()=>_ = ShowCacheOverview())));
        }
    }

    async Task ShowCacheOverview()
    {
        var rows=new StackPanel{Spacing=8};
        Installation? chosen=null;
        var dialog=new ContentDialog{Title="运行缓存",CloseButtonText="完成",XamlRoot=Root.XamlRoot,
            RequestedTheme=Root.RequestedTheme,Content=new ScrollViewer{Content=rows,MaxHeight=400}};
        rows.Children.Add(Text("按上次统计的缓存大小排序。部分统计只包含可读取的项目。",13,false,Muted));
        if(State.CacheHistory.Count==0)rows.Children.Add(Text("打开桌面软件后，归屿会在这里显示统计。",14));
        foreach(var report in State.CacheHistory.OrderByDescending(r=>r.Bytes))
        {
            var app=model.Apps.Select(e=>e.Install).OfType<Installation>().FirstOrDefault(report.Matches);
            var line=new StackPanel{Spacing=4};
            line.Children.Add(Text(report.Name,15,true));
            line.Children.Add(Text(report.Updated.ToLocalTime().ToString("MM-dd HH:mm")+"  ·  "+CacheDelta(report),12,false,Muted));
            var row=ButtonOf(Pair(line,Text(CacheSize(report.Bytes),14,true,Blue)),()=>
            {
                chosen=app;
                dialog.Hide();
            },report.Name,flat:true);
            row.HorizontalAlignment=HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            row.IsEnabled=app!=null;
            rows.Children.Add(row);
        }
        await dialog.ShowAsync();
        if(chosen!=null && State.WatchRuntimeCache)await ShowRuntimeCache(chosen);
    }

    void CacheDetails(Installation app)
    {
        var info=Text("",13,false,Blue);
        refreshCacheLabel=()=>
        {
            var last=LastCache(app);
            info.Text=!State.WatchRuntimeCache?"未开启":last==null?"等待运行":
                (cacheActive.ContainsKey(app.Id)?"追踪中 · ":"上次 · ")+(last.Partial?"约 ":"")+CacheSize(last.Bytes);
        };
        refreshCacheLabel();
        var link=ButtonOf(Pair(Text("运行缓存",14,true),Row(info,Glyph("\uE76C",12,Muted))),
            ()=>_ = ShowRuntimeCache(app),"查看运行缓存",flat:true);
        link.HorizontalAlignment=HorizontalAlignment.Stretch;
        link.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        link.Background=Surface;
        link.CornerRadius=new(14);
        link.Padding=new(12,10,12,10);
        Panel.Children.Add(link);
    }

    async Task ShowRuntimeCache(Installation app)
    {
        if(!State.WatchRuntimeCache)
        {
            if(await Confirm("开启运行缓存追踪？",CacheNotice+"此开关对所有可识别的桌面软件生效，可在设置中关闭并清空统计。","开启追踪"))
                ChangeCacheSetting(true);
            return;
        }
        var body=new StackPanel{Spacing=12};
        var status=Text("",13,false,Blue);
        var total=Text("",27,true);
        var delta=Text("",14,true,Blue);
        var when=Text("",12,false,Muted);
        var distribution=new Grid{Height=8,ColumnSpacing=2,Margin=new(0,5,0,5)};
        var card=new StackPanel{Spacing=5};
        card.Children.Add(Pair(Text("缓存占用",13,false,Muted),status));
        card.Children.Add(Pair(total,delta));
        card.Children.Add(distribution);
        card.Children.Add(when);
        body.Children.Add(Pair(Text(app.Name,17,true),IconButton("\uE72C","立即统计运行中的软件",()=>_ = PollCache(true))));
        body.Children.Add(new Border{Background=Surface,CornerRadius=new(14),Padding=new(16),Child=card});
        var rows=new StackPanel{Spacing=13};
        body.Children.Add(new ScrollViewer{Content=rows,MaxHeight=230});
        body.Children.Add(Text("增减从本次首次采样算起。只统计常见缓存目录，其他进程也可能写入。卸载后会重新核对归属。",13,false,Muted));
        void Refresh()
        {
            var report=LastCache(app);
            bool live=cacheActive.TryGetValue(app.Id,out var running) && running.Matches(app);
            status.Text=live?"追踪中":report==null?"等待运行":"上次统计";
            rows.Children.Clear();
            distribution.Children.Clear();
            distribution.ColumnDefinitions.Clear();
            distribution.Visibility=report is {Bytes:>0}?Visibility.Visible:Visibility.Collapsed;
            total.Text=report==null?"—":CacheSize(report.Bytes);
            delta.Text=report!=null?CacheDelta(report):"";
            when.Text=report==null?"打开这款软件后，归屿会自动统计。":
                $"{report.Folders.Length} 个目录  ·  {report.Folders.Sum(f=>f.Files):N0} 个文件  ·  {report.Updated.ToLocalTime():MM-dd HH:mm:ss}";
            if(report==null)return;
            if(report.Partial)rows.Children.Add(Text("部分路径不可用或达到扫描上限，仅显示已读到的大小。",13,false,Muted));
            else if(report.Folders.Length==0)rows.Children.Add(Text("在已检查的位置没有发现常见缓存目录。",14));
            int index=0;
            string[] colors=["3295F9","36BD87","9C83F5","F6AD43","EC709A","7B92DA"];
            foreach(var folder in report.Folders.OrderByDescending(f=>f.Bytes))
            {
                var color=Ink(colors[index++%colors.Length]);
                if(folder.Bytes>0)
                {
                    var segment=new Border{Background=color,CornerRadius=new(4)};
                    Grid.SetColumn(segment,distribution.ColumnDefinitions.Count);
                    distribution.ColumnDefinitions.Add(new(){Width=new GridLength((double)folder.Bytes/report.Bytes,GridUnitType.Star)});
                    distribution.Children.Add(segment);
                    ToolTipService.SetToolTip(segment,folder.Kind+" · "+CacheSize(folder.Bytes));
                }
                var row=new StackPanel{Spacing=4};
                var dot=new Border{Background=color,Width=9,Height=9,CornerRadius=new(5)};
                row.Children.Add(Pair(Row(dot,Text(folder.Kind,14,true)),Text(CacheSize(folder.Bytes),14,true)));
                var path=Text(WindowsInstallProbe.Display(folder.Root.Area,Path.Combine(folder.Root.Name,folder.Kind)),12,false,Muted);
                path.IsTextSelectionEnabled=true;
                row.Children.Add(path);
                rows.Children.Add(row);
            }
        }
        refreshCacheDialog=Refresh;
        try
        {
            Refresh();
            var dialog=new ContentDialog{Title="运行缓存",Content=body,PrimaryButtonText="完成",DefaultButton=ContentDialogButton.Primary,
                XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme};
            await dialog.ShowAsync();
        }
        finally {refreshCacheDialog=null;}
    }
}
