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
        Notify(count>0?$"已核对卸载，移除了 {count} 个磁贴。可继续检查残留。":"已核对卸载，可继续检查残留。");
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
        check.IsEnabled=!removalBusy;
        var done=IconButton("\uE711","结束卸载检查",async ()=>
        {
            if(!await Confirm("结束卸载检查？","保留剩余文件及注册表项，停止跟踪本次卸载。","结束检查") ||
                State.Removal!=review || removalBusy)return;
            State.Removal=null;
            if(!Save())State.Removal=review;
            RenderContent(false);
        });
        done.IsEnabled=!removalBusy;
        var status=removalBusy?"正在处理…":review.Reviewed?"已卸载":"等待卸载";
        Bar.Children.Add(Pair(TrimLine(Text(status+"  ·  "+review.App.Name,14,true,Blue)),Row(check,done)));
    }

    async Task<List<Residue>?> ReviewResidue(string name,List<Residue> items,InstallChanges? changes=null)
    {
        var body=new StackPanel{Spacing=10};
        var chosen=new List<Residue>();
        body.Children.Add(Text(name,16,true));
        if(changes!=null)body.Children.Add(Text($"已对照安装清单 · {changes.FileCount} 个文件，{changes.KeyCount} 个注册表项"+
            (changes.Partial?"（部分记录）":""),13,false,Blue));
        var dialog=new ContentDialog{Title="卸载后检查",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,
            Content=body,CloseButtonText="返回",PrimaryButtonText="检查所选",IsPrimaryButtonEnabled=false};
        if(items.Count==0)body.Children.Add(Text("在检查范围内未发现残留。部分软件使用自定义目录或共享组件。",14));
        else
        {
            var rows=new StackPanel{Spacing=12};
            foreach(var item in items)
            {
                var row=new StackPanel{Spacing=4};
                if(item.Kind==ResidueKind.Review)row.Children.Add(Text("仅查看 · 可能包含设置或共享数据",13,true,Muted));
                else
                {
                    var box=new CheckBox{Content=item.Kind switch
                    {
                        ResidueKind.Cache=>"应用缓存 · 移入回收站",
                        ResidueKind.Binary=>"程序文件 · 移入回收站",
                        _=>"当前用户注册表 · 先备份再删除"
                    }};
                    box.Checked+=(_,_)=>{chosen.Add(item);dialog.IsPrimaryButtonEnabled=true;};
                    box.Unchecked+=(_,_)=>{chosen.Remove(item);dialog.IsPrimaryButtonEnabled=chosen.Count>0;};
                    row.Children.Add(box);
                }
                if(item.Evidence!=null)row.Children.Add(Text(item.Evidence,12,false,Muted));
                var path=Text(item.Path,13,false,Muted);
                path.IsTextSelectionEnabled=true;
                row.Children.Add(path);
                rows.Children.Add(row);
            }
            body.Children.Add(new ScrollViewer{Content=rows,MaxHeight=300});
            body.Children.Add(Text("系统项、共享位置和归属不明的项目只供查看。"+
                (items.Count(i=>i.Kind==ResidueKind.Binary)>=32?"每次最多列出 32 个可清理的程序文件。":""),13,false,Muted));
        }
        if(items.All(x=>x.Kind==ResidueKind.Review))dialog.PrimaryButtonText="";
        return await dialog.ShowAsync()==ContentDialogResult.Primary?chosen:null;
    }

    async Task InspectResidue(RemovalReview review)
    {
        if(App.Smoke || App.TestUI || SetupBusy || readOnly || State.Removal!=review)return;
        removalBusy=true;
        try
        {
            RenderContent(false);
            var entries=model.Apps;
            var tracked=review.Tracked(State.InstallHistory);
            var found=await Task.Run(()=>RemovalScan.Find(review,entries,tracked));
            if(!AppWindow.IsVisible || State.Removal!=review)return;
            var chosen=await ReviewResidue(review.App.Name,found,tracked?.Changes);
            if(chosen==null || chosen.Count==0 || State.Removal!=review)return;
            var summary=new StackPanel{Spacing=12};
            summary.Children.Add(Text("请关闭相关软件。文件和缓存将请求移入回收站，注册表清理可能重置应用偏好。",14));
            summary.Children.Add(new ScrollViewer{MaxHeight=190,Content=Text(string.Join("\n\n",chosen.Select(i=>i.Path)),13,false,Muted)});
            if(chosen.Any(i=>i.Kind==ResidueKind.Settings))
                summary.Children.Add(Text("仅备份勾选的当前用户项。备份可能包含个人设置，请妥善保管。\n"+
                    Path.Combine(App.DataPath,"RegistryBackups"),13,false,Muted));
            if(!await Confirm($"清理所选 {chosen.Count} 项？",summary,"确认清理") || State.Removal!=review)return;
            int complete=0;
            var failures=new List<string>();
            var backups=new List<string>();
            foreach(var item in chosen)
            {
                if(State.Removal!=review || !AppWindow.IsVisible || review.Tracked(State.InstallHistory)!=tracked)break;
                try
                {
                    var manual=State.Shortcuts.ToArray();
                    var backup=await ShellLibrary.OnSta(()=>RemovalScan.Clean(review,ShellLibrary.Read(manual),item,tracked));
                    if(backup!=null)backups.Add(backup);
                    complete++;
                }
                catch(Exception ex){failures.Add(item.Path+"\n"+ex.Message);}
            }
            var result=new StackPanel{Spacing=8};
            result.Children.Add(Text($"已清理 {complete} 项，保留 {chosen.Count-complete} 项。",15,true));
            foreach(var text in failures.Concat(backups.Select(b=>"注册表备份\n"+b)))
            {
                var row=Text(text,13,false,Muted);
                row.IsTextSelectionEnabled=true;result.Children.Add(row);
            }
            if(await Confirm("清理结果",new ScrollViewer{Content=result,MaxHeight=320},"结束检查") && State.Removal==review)
            {
                State.Removal=null;
                if(!Save())State.Removal=review;
            }
        }
        catch(Exception ex){Notify("卸载检查未完成。"+ex.Message,true);}
        finally {removalBusy=false;if(!desktopClosed)RenderContent(false);}
    }
}
