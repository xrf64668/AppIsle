using AppIsle.Core;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

namespace AppIsle;

public sealed partial class MainWindow
{
    void OpenRecycleBin()
    {
        if(App.Smoke || App.TestUI)return;
        try
        {
            var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Process.Start(new ProcessStartInfo(Path.Combine(windows,"explorer.exe"))
                {UseShellExecute=false,ArgumentList={"shell:RecycleBinFolder"}})?.Dispose();
        }
        catch(Exception){Notify("无法打开回收站，请在资源管理器中查看。",true);}
    }

    async Task ShowLocalFolder(string folder)
    {
        if(App.Smoke || App.TestUI)return;
        try
        {
            if(!InstallTicket.IsDirectPath(folder))throw new IOException();
            var directory=await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
            if(!await Windows.System.Launcher.LaunchFolderAsync(directory))throw new IOException();
        }
        catch(Exception){Notify("文件夹当前不可用，请核对路径。",true);}
    }

    async Task ShowCleanupHistory()
    {
        var body=new StackPanel{Spacing=12};
        var registry=Path.Combine(App.DataPath,"RegistryBackups");
        var actions=Row(ButtonOf("打开回收站",OpenRecycleBin));
        if(Directory.Exists(registry))actions.Children.Add(ButtonOf("查看注册表备份",()=>_ = ShowLocalFolder(registry)));
        body.Children.Add(actions);
        body.Children.Add(Text("在回收站中按原位置和时间查找文件，再选择「还原」。清空回收站后无法在此找回文件。",13,false,Muted));
        var rows=new StackPanel{Spacing=8};
        if(State.CleanupHistory.Count==0)rows.Children.Add(Text("还没有清理记录。",14));
        foreach(var receipt in State.CleanupHistory)
        {
            var size=receipt.Bytes>0?$" · {Installation.FormatSize(receipt.Bytes)}":"";
            var backups=receipt.RegistryBackups>0?$" · 注册表备份 {receipt.RegistryBackups} 份":"";
            rows.Children.Add(RemovalCard("\uE81C",receipt.App+"  ·  "+receipt.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                $"已完成 {receipt.Completed} / {receipt.Attempted} 项"+size+backups));
        }
        body.Children.Add(new ScrollViewer{MaxHeight=310,Content=rows});
        var dialog=new ContentDialog{Title="卸载清理记录",Content=body,CloseButtonText="完成",
            SecondaryButtonText=State.CleanupHistory.Count>0?"清空记录":"",XamlRoot=Root.XamlRoot,RequestedTheme=Root.RequestedTheme};
        if(await dialog.ShowAsync()!=ContentDialogResult.Secondary || readOnly || removalBusy ||
            !await Confirm("清空清理记录？","只移除本机的清理摘要，回收站和所有备份文件都会保留。","清空记录"))return;
        var previous=State.CleanupHistory;
        State.CleanupHistory=[];
        if(!Save())State.CleanupHistory=previous;
    }
}
