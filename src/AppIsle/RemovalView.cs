using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppIsle;

public sealed partial class MainWindow
{
    bool removalBusy;

    void ConfirmRemoval(RemovalReview review)
    {
        var previous=State.Spaces.Select(s=>(Space:s,Tiles:s.Tiles.ToList())).ToList();
        var count=review.RemovePins(State);
        State.Removal=review with{Reviewed=true};
        if(!Save())
        {
            State.Removal=review;
            foreach(var pair in previous)pair.Space.Tiles=pair.Tiles;
            return;
        }
        Notify(count>0?$"已移除 {count} 个磁贴，正在检查卸载残留。":"已核对卸载，正在检查残留。");
    }

    void RemovalBanner(RemovalReview review)
    {
        var check=ButtonOf(review.Reviewed?"检查残留":"核对卸载",async ()=>
        {
            if(SetupBusy || transfer!=null || updating || readOnly){Notify("请等待当前任务结束。");return;}
            if(review.Reviewed)await InspectResidue(review);
            else
            {
                await Scan();
                if(State.Removal==review)Notify("仍有安装记录或无法确认卸载，已保留磁贴与文件。完成卸载后可按 F5 重试。");
            }
        });
        var done=IconButton("\uE711","结束卸载检查",async ()=>
        {
            if(!await Confirm("结束卸载检查？","保留剩余文件及注册表项，停止跟踪本次卸载。","结束检查") ||
                State.Removal!=review || removalBusy)return;
            FinishReview(review);
            RenderContent(false);
        });
        done.IsEnabled=!removalBusy;
        var label=Text("",14,true,Blue);
        bool limited=review.CoverageWarning(review.Tracked(State.InstallHistory))!=null;
        refreshRemoval=()=>
        {
            var status=removalBusy?"正在处理…":!review.Reviewed?"等待卸载":
                removalPhase??(latestPass==null?"待复查":limited?"检查范围有限":$"已复查 {latestPass.Items.Count} 项 · 新发现 {latestPass.Added} 项");
            label.Text=status+"  ·  "+review.App.Name;
            check.IsEnabled=!removalBusy && removalPhase==null;
            check.Content=!review.Reviewed?"核对卸载":removalPhase!=null?"正在扫描":latestPass==null?"重新扫描":"查看结果";
        };
        refreshRemoval();
        Bar.Children.Add(Pair(TrimLine(label),Row(check,done)));
    }

    async Task<List<Residue>?> ReviewResidue(string name,List<Residue> items,InstallChanges? changes=null,RemovalPass? pass=null,
        string? warning=null)
    {
        var body=new StackPanel{Spacing=10};
        var chosen=new List<Residue>();
        items=items.Select(i=>i.Kind==ResidueKind.Protocol && (pass==null || pass.Label(i)!=null)?
            i with {Kind=ResidueKind.Review,Evidence="协议需要连续两次核对一致，请重新扫描。"}:i).ToList();
        var eligible=items.Where(i=>i.Kind!=ResidueKind.Review).ToList();
        long bytes=eligible.Sum(i=>i.Bytes);
        var amount=bytes>0?$" · 约 {Installation.FormatSize(bytes)}":"";
        if(warning!=null && items.Count==0)
            body.Children.Add(RemovalCard("\uE7BA","检查范围有限",name+" · "+warning));
        else body.Children.Add(RemovalCard("\uE72E",name+" · "+eligible.Count+" 项可选"+amount,
            $"已保护 {items.Count(i=>i.Protected)} 项  ·  仅供核对 {items.Count(i=>i.Kind==ResidueKind.Review && !i.Protected)} 项"+
            (pass==null?"":Environment.NewLine+pass.Summary)));
        if(warning!=null && items.Count>0)body.Children.Add(Text("检查范围有限 · "+warning,13,true));
        if(changes!=null)body.Children.Add(Text($"已对照安装清单 · {changes.FileCount} 个文件，{changes.KeyCount} 个注册表项"+
            (changes.Partial?"（部分记录）":""),13,false,Blue));
        var dialog=new ContentDialog{Title=pass==null?"卸载后检查":"卸载后复查",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,
            Content=body,CloseButtonText="返回",SecondaryButtonText="重新扫描",PrimaryButtonText="检查所选",IsPrimaryButtonEnabled=false};
        if(items.Count==0)body.Children.Add(Text(warning==null?"在检查范围内未发现残留。部分软件使用自定义目录或共享组件。":
            "当前没有可列出的项目。自定义目录、共享组件或未登记的文件仍可能保留。",14));
        else
        {
            var rows=new StackPanel{Spacing=12};
            foreach(var item in items.OrderByDescending(i=>i.Protected).ThenBy(i=>i.Kind==ResidueKind.Review)
                .ThenByDescending(i=>pass?.Label(i)!=null))
            {
                var row=new StackPanel{Spacing=4};
                if(pass?.Label(item) is { } badge)row.Children.Add(Text(badge,12,true,Blue));
                var size=item.Bytes>0?"  ·  "+Installation.FormatSize(item.Bytes):"";
                if(item.Kind==ResidueKind.Review)row.Children.Add(Text(item.Protected?"已保护 · 不参与清理":
                    (item.Evidence==null?"仅查看 · 可能包含设置或共享数据":"仅供核对")+size,13,true,item.Protected?Blue:Muted));
                else
                {
                    var box=new CheckBox{Content=(item.Kind switch
                    {
                        ResidueKind.Cache=>item.Retained>0?"仅清理已核对的缓存":"应用缓存",
                        ResidueKind.Binary=>"程序文件",
                        ResidueKind.Installer=>"更新器安装包",
                        ResidueKind.Protocol=>"失效的应用协议 · 先备份再删除",
                        _=>"当前用户注册表 · 先备份再删除"
                    })+size};
                    void UpdateSelection()
                    {
                        dialog.IsPrimaryButtonEnabled=chosen.Count>0;
                        dialog.PrimaryButtonText=chosen.Count==0?"检查所选":$"检查所选 ({chosen.Count})";
                    }
                    box.Checked+=(_,_)=>{chosen.Add(item);UpdateSelection();};
                    box.Unchecked+=(_,_)=>{chosen.Remove(item);UpdateSelection();};
                    row.Children.Add(box);
                }
                if(item.Evidence!=null)row.Children.Add(Text(item.Evidence,12,false,Muted));
                var path=Text(item.Path,13,false,Muted);
                path.IsTextSelectionEnabled=true;
                row.Children.Add(path);
                rows.Children.Add(row);
            }
            body.Children.Add(new ScrollViewer{Content=rows,MaxHeight=300});
            body.Children.Add(Text("文件将移入回收站。受保护或无法确认归属的项目不会清理。"+
                (items.Count(i=>i.Kind==ResidueKind.Binary)>=32?"每次最多列出 32 个可清理的程序文件。":""),13,false,Muted));
        }
        if(items.All(x=>x.Kind==ResidueKind.Review))dialog.PrimaryButtonText="";
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary=>chosen,
            ContentDialogResult.Secondary=>[],
            _=>null
        };
    }

    async Task InspectResidue(RemovalReview review)
    {
        if(App.Smoke || App.TestUI || SetupBusy || readOnly || State.Removal!=review || removalPhase!=null)return;
        removalBusy=true;
        bool Visible()=>!desktopClosed && AppWindow.IsVisible && State.Removal==review && !readOnly;
        try
        {
            RenderContent(false);
            var tracked=review.Tracked(State.InstallHistory);
            var runtime=review.Runtime(State);
            var original=removalBaseline;
            if(original==null)
            {
                original=await ReadResidue(review,default);
                if(!Visible())return;
                await Task.Delay(5000);
            }
            while(Visible())
            {
                var found=await ReadResidue(review,default);
                if(!Visible())return;
                removalBaseline=original;
                latestPass=new(original,found);
                var chosen=await ReviewResidue(review.App.Name,found,tracked?.Changes,latestPass,review.CoverageWarning(tracked));
                if(chosen==null || !Visible())return;
                original=found;
                if(chosen.Count==0)continue;
                var summary=new StackPanel{Spacing=12};
                var total=chosen.Sum(i=>i.Bytes);
                summary.Children.Add(Text("请关闭相关软件。"+(total>0?$"约 {Installation.FormatSize(total)} 的文件将请求移入回收站。":"")+
                    (chosen.Any(i=>i.Kind==ResidueKind.Settings)?"注册表清理可能重置应用偏好。":"")+
                    (chosen.Any(i=>i.Kind==ResidueKind.Protocol)?"将移除勾选的失效链接协议。":"")+"清理后将自动复查。",14));
                summary.Children.Add(new ScrollViewer{MaxHeight=190,Content=Text(string.Join("\n\n",chosen.Select(i=>
                    i.Retained>0?i.Path+"\n"+i.Evidence:i.Path)),13,false,Muted)});
                if(chosen.Any(i=>i.Kind is ResidueKind.Settings or ResidueKind.Protocol))
                    summary.Children.Add(Text("仅备份勾选的当前用户项。备份可能包含个人设置，请妥善保管。\n"+
                        Path.Combine(App.DataPath,"RegistryBackups"),13,false,Muted));
                if(!await Confirm($"清理所选 {chosen.Count} 项？",summary,"确认清理") || !Visible())return;
                int complete=0;
                long recycled=0;
                var failures=new List<string>();
                var backups=new List<string>();
                foreach(var item in chosen)
                {
                    if(!Visible() || review.Tracked(State.InstallHistory)!=tracked || review.Runtime(State)!=runtime)break;
                    try
                    {
                        var manual=State.Shortcuts.ToArray();
                        var backup=await ShellLibrary.OnSta(()=>RemovalScan.Clean(review,ShellLibrary.Read(manual),item,tracked,runtime));
                        if(backup!=null)backups.Add(backup);
                        recycled+=item.Bytes;
                        complete++;
                    }
                    catch(Exception ex){failures.Add(item.Path+"\n"+ex.Message);}
                }

                // Keep failure and backup details even when the follow-up scan cannot verify absence.
                removalBaseline=found;
                latestPass=null;
                var result=new StackPanel{Spacing=10};
                result.Children.Add(RemovalCard("\uE73E",$"已执行 {complete} 项  ·  未完成 {chosen.Count-complete} 项",
                    $"已移入回收站 {(recycled>0?Installation.FormatSize(recycled):"0 B")}  ·  注册表备份 {backups.Count} 份"));
                State.RememberCleanup(new(review.App.Name,DateTimeOffset.Now,complete,chosen.Count,recycled,backups.Count));
                if(!Save())result.Children.Add(Text("未能保存清理摘要，请核对下方结果。",13,true));
                if(recycled>0)result.Children.Add(ButtonOf("在回收站中查看或还原",OpenRecycleBin,flat:true));
                try
                {
                    await Task.Delay(2500);
                    var after=await ReadResidue(review,default);
                    latestPass=new(found,after);
                    var retained=chosen.Where(c=>after.Any(a=>a.Path.Equals(c.Path,StringComparison.OrdinalIgnoreCase))).ToList();
                    int mixed=retained.Count(c=>c.Retained>0);
                    result.Children.Add(Text(latestPass.Summary,14,true,Blue));
                    if(mixed>0)result.Children.Add(Text($"{mixed} 个混合目录仍在原处，未选中的资料和目录结构会保留。",13,false,Muted));
                    if(retained.Count>mixed)result.Children.Add(Text($"另有 {retained.Count-mixed} 个所选路径仍在，请在复查列表中核对。",13,false,Muted));
                    if(retained.Count==0)result.Children.Add(Text("本次复查未再发现所选路径。",13,false,Muted));
                }
                catch(Exception ex){result.Children.Add(Text("复查未完成。"+ex.Message,14,true));}
                foreach(var text in failures.Concat(backups.Select(b=>"注册表备份\n"+b)))
                {
                    var row=Text(text,13,false,Muted);
                    row.IsTextSelectionEnabled=true;
                    result.Children.Add(row);
                }
                if(!Visible())return;
                var action=await new ContentDialog{Title="清理后复查",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,
                    Content=new ScrollViewer{Content=result,MaxHeight=320},PrimaryButtonText="查看复查列表",
                    SecondaryButtonText="结束检查",CloseButtonText="稍后"}.ShowAsync();
                if(action==ContentDialogResult.Secondary)FinishReview(review);
                if(action!=ContentDialogResult.Primary)return;
            }
        }
        catch(Exception ex){latestPass=null;Notify("卸载检查未完成。"+ex.Message,true);}
        finally {removalBusy=false;if(!desktopClosed)RenderContent(false);}
    }
}
