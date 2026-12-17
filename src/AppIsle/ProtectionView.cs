using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppIsle;

public sealed partial class MainWindow
{
    Border RemovalCard(string icon,string title,string description)
    {
        var text=new StackPanel{Spacing=5};
        text.Children.Add(Row(Glyph(icon,16,Blue),Text(title,15,true)));
        var detail=Text(description,13,false,Muted);
        detail.IsTextSelectionEnabled=true;
        text.Children.Add(detail);
        return new Border{Background=Surface,CornerRadius=new(14),Padding=new(15,13,15,13),Child=text};
    }

    async Task<ContentDialogResult> ReviewPersonalFiles(string name,ProtectionPlan plan)
    {
        var body=new StackPanel{Spacing=12};
        body.Children.Add(RemovalCard("\uE8B7",$"{plan.Files.Count} 个可能的个人文件  ·  {Installation.FormatSize(plan.Bytes)}",
            $"{name} 的卸载程序可能移除整个安装目录。建议先把这些文件复制到其他位置。"));
        var root=Text(plan.Root!,13,false,Muted);
        root.IsTextSelectionEnabled=true;
        body.Children.Add(root);
        body.Children.Add(new ListView
        {
            ItemsSource=plan.Files.Select(f=>f.Relative).ToArray(),SelectionMode=ListViewSelectionMode.None,
            IsItemClickEnabled=false,MaxHeight=180
        });
        body.Children.Add(Text(plan.Partial?"部分位置无法检查。备份只包含列出的文件，请另行核对其他资料。":
            "保留原文件及目录结构，逐份校验 SHA-256。请先关闭应用，避免备份期间内容变化。",13,false,Muted));
        return await new ContentDialog{XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,
            Title="卸载前保护文件",Content=body,PrimaryButtonText="选择备份位置",SecondaryButtonText="跳过备份",
            CloseButtonText="取消",DefaultButton=ContentDialogButton.Primary}.ShowAsync();
    }

    async Task<bool> ProtectBeforeRemoval(Entry app,InstallRecord? tracked,bool stale,CheckBox unpin)
    {
        var info=app.Install!;
        var desktop=info.PackageFamily==null;
        ProtectionPlan? plan=null;
        string? saved=null;
        if(desktop)
        {
            var entries=model.Apps.ToArray();
            plan=await Task.Run(()=>RemovalProtection.Inspect(app,entries,tracked));
            if(plan.Files.Count>0)
            {
                var choice=await ReviewPersonalFiles(info.Name,plan);
                if(choice==ContentDialogResult.None)return false;
                if(choice==ContentDialogResult.Primary)
                {
                    var folder=await PickDownloadFolder();
                    if(folder==null)return false;
                    Notify("正在复制并校验备份，请保持归屿打开。");
                    try {saved=await Task.Run(()=>RemovalProtection.Backup(plan,folder));}
                    finally {Notice.IsOpen=false;}
                }
            }
        }
        var body=new StackPanel{Spacing=10};
        body.Children.Add(Pair(Text(info.Name,17,true),ButtonOf("复制名称",()=>Copy(info.Name),flat:true)));
        body.Children.Add(Text(RowSubtitle(app),13,false,Muted));
        bool skipped=plan?.Files.Count>0 && saved==null;
        if(saved!=null)
        {
            body.Children.Add(RemovalCard("\uE73E",$"已校验 {plan!.Files.Count} 份副本",saved));
            body.Children.Add(ButtonOf("查看备份文件",()=>_ = ShowLocalFolder(saved),flat:true));
        }
        else if(skipped)body.Children.Add(RemovalCard("\uE7BA","仍有文件未备份","卸载程序可能同时删除这些文件。取消后可以重新选择备份位置。"));
        else if(!desktop)body.Children.Add(RemovalCard("\uE72E","Windows 应用包","卸载可能重置本地数据，请先在应用内导出重要资料。"));
        else if(plan?.Root==null)body.Children.Add(RemovalCard("\uE7BA","无法确认独立安装目录","未扫描共享或无法确认的目录，请手动检查个人文件。"));
        else body.Children.Add(RemovalCard("\uE8B7","已检查安装目录","检查范围内未发现疑似个人文件。"+Environment.NewLine+plan.Root));
        if(plan is {Partial:true,Root:not null})body.Children.Add(Text("有些文件未能检查，请先核对其他资料。",13,true));
        if(tracked?.Changes is { } changes)
            body.Children.Add(Text($"已匹配安装清单 · {changes.FileCount} 个文件，{changes.KeyCount} 个注册表项",13,false,Blue));
        else if(stale)body.Children.Add(Text("原安装清单已失效，本次仅列出可能的残留。",13,false,Muted));
        body.Children.Add(Text("在 Windows 设置中核对名称与发布者后卸载。返回归屿会复查残留，清理需要单独确认。",14));
        body.Children.Add(unpin);
        var dialog=new ContentDialog{Title="前往卸载设置？",Content=new ScrollViewer{Content=body,MaxHeight=420},
            XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme,PrimaryButtonText="打开系统设置",CloseButtonText="取消"};
        if(skipped || plan?.Partial==true)
        {
            var consent=new CheckBox{Content="我已核对个人文件，了解卸载可能移除未备份的资料"};
            dialog.IsPrimaryButtonEnabled=false;
            consent.Checked+=(_,_)=>dialog.IsPrimaryButtonEnabled=true;
            consent.Unchecked+=(_,_)=>dialog.IsPrimaryButtonEnabled=false;
            body.Children.Add(consent);
        }
        if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return false;
        if(plan?.Root!=null)
        {
            var latest=model.Apps.ToArray();
            var current=await Task.Run(()=>RemovalProtection.Inspect(app,latest,tracked));
            if(!plan.SameAs(current))
            {
                Notify("安装目录中的文件已变化，请重新检查。"+(saved==null?"":"已保留备份："+saved),true);
                return false;
            }
        }
        return true;
    }
}
