using AppIsle.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AppIsle;

public sealed partial class MainWindow
{
    TrayIcon? tray;
    bool openingQuick,openingUpdates,exiting,desktopClosed;
    string? pendingInstaller;

    internal void StartDesktop(bool background,string? installer)
    {
        pendingInstaller=installer;
        cacheClock.Tick+=async (_,_)=>await PollCache();
        StartCacheTracking();
        tray=new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
            action=>DispatcherQueue.TryEnqueue(()=>Try(()=>TrayCommand(action))));
        Closed+=(_,_)=>
        {
            desktopClosed=true;
            StopCacheTracking();
            StopRemovalScan();
            tray.Dispose();
            updateCheck?.Cancel();
        };
        if(App.Smoke && Environment.GetCommandLineArgs().Contains("--check-tray"))
        {
            background=true;
            if(!tray.Enable() || AppWindow.IsVisible)throw new InvalidOperationException("Silent startup failed");
            tray.CheckActivation();
        }
        if(!readOnly && !App.TestUI && !App.Smoke)
        {
            if(State.KeepInTray)tray.Enable();
            if(State.QuickHotKey)ApplyHotKey(true);
        }
        // Don't activate a window at sign-in. Delay the full catalogue and update UI until first open.
        if(!background || !tray.Visible)Activate();
    }

    internal void OpenDesktop(string? path=null,bool updates=false)
    {
        if(desktopClosed)return;
        HideQuick();
        if(AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Minimized} p)p.Restore();
        if(path!=null)pendingInstaller=path;
        if(updates)openingUpdates=true;
        AppWindow.Show(true);
        Activate();
        if(ready)ProcessDesktopRequest();
    }

    bool HasDialog=>Root.XamlRoot!=null && VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
        .Any(p=>p.Child is ContentDialog);

    void ProcessDesktopRequest()
    {
        if(pendingInstaller==null && !openingUpdates)return;
        var file=pendingInstaller;
        pendingInstaller=null;
        openingUpdates=false;
        if(HasDialog){Notify("请先关闭当前对话框再试。");return;}
        if(file==null){Navigate(UpdatesPage);return;}
        if(SetupBusy || transfer!=null || updating){Notify("请等待当前任务完成后再识别安装包。");return;}
        installTab=0;
        Navigate("安装管理");
        _=InspectInstaller(file);
    }

    void TrayCommand(TrayAction action)
    {
        if(desktopClosed)return;
        switch(action)
        {
            case TrayAction.Quick: ToggleQuick();break;
            case TrayAction.Updates: OpenDesktop(updates:true);break;
            case TrayAction.Exit:
                if(SetupBusy || transfer!=null || updating || HasDialog)
                {
                    OpenDesktop();
                    Notify("请先完成当前任务或关闭对话框，再退出归屿。");
                    return;
                }
                exiting=true;
                Close();
                break;
            case TrayAction.Lost:
                OpenDesktop();
                Notify("系统托盘暂时不可用，已恢复主窗口。",true);
                break;
            default:OpenDesktop();break;
        }
    }

    bool HideToTray()
    {
        if(exiting || tray?.Visible!=true || !State.KeepInTray)return false;
        if(HasDialog){Notify("请先关闭当前对话框。");return true;}
        HideQuick();
        AppWindow.Hide();
        return true;
    }

    // With a cold tray launch, the main window may never load. Only read launch targets on demand.
    async Task ColdQuick()
    {
        if(openingQuick)return;
        openingQuick=true;
        try
        {
            var shortcuts=State.Shortcuts.ToArray();
            var entries=await ShellLibrary.OnSta(()=>ShellLibrary.Read(shortcuts));
            if(ready || desktopClosed)return;
            model.Apps=entries;
            ShowQuick();
        }
        catch(Exception){if(!desktopClosed){OpenDesktop();Notify("读取应用失败，请按 F5 重试。",true);}}
        finally{openingQuick=false;}
    }

    void DesktopSettings()
    {
        Page.Children.Add(Text("Windows 集成",17,true));
        bool test=App.Smoke || App.TestUI;
        bool login=false;
        int menus=0;
        try
        {
            if(!test){login=DesktopIntegration.Login;menus=DesktopIntegration.MenuCount;}
        }
        catch(Exception){Page.Children.Add(Text("无法读取当前用户的 Windows 设置。",13,false,Muted));return;}

        ToggleSwitch Option(string name,bool value,Action<bool> apply)
        {
            var toggle=new ToggleSwitch{IsOn=value,OnContent="",OffContent="",MinWidth=0,Width=52,
                IsEnabled=!test && !readOnly};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,name);
            toggle.Toggled+=(_,_)=>
            {
                try {apply(toggle.IsOn);}
                catch(Exception ex){Notify("设置未完成。"+ex.Message,true);}
                finally {RenderContent(false);}
            };
            return toggle;
        }

        Info("系统托盘常驻",login?"请先关闭登录启动，再取消常驻。":
            State.KeepInTray && tray?.Visible!=true?"本次托盘不可用，关闭窗口将退出。":
            "关闭窗口后保留归屿。右键托盘图标可快速启动、管理更新或退出。",Option("系统托盘常驻",State.KeepInTray,on=>
        {
            if(!on && DesktopIntegration.Login){Notify("请先关闭登录启动。");return;}
            if(on && !tray!.Enable()){Notify("无法添加托盘图标，未开启常驻。",true);return;}
            var previous=State.KeepInTray;
            State.KeepInTray=on;
            if(!Save())State.KeepInTray=previous;
            if(!State.KeepInTray)tray!.Dispose();
        }),"\uE7F4");
        Info("开机静默启动",State.KeepInTray?"当前用户登录 Windows 后启动到托盘。可在系统「启动应用」中管理。":
            "开启后将同时启用托盘常驻，登录时不弹出主窗口。",Option("开机静默启动",login,on=>
        {
            if(on && !tray!.Enable())throw new InvalidOperationException("托盘不可用。");
            if(on && !State.KeepInTray)
            {
                State.KeepInTray=true;
                if(!Save()){State.KeepInTray=false;tray!.Dispose();return;}
                try {DesktopIntegration.SetLogin(true);}
                catch {State.KeepInTray=false;Save();tray!.Dispose();throw;}
            }
            else DesktopIntegration.SetLogin(on);
            Notify(on?"已添加当前用户的登录启动项。":"已移除登录启动项。");
        }),"\uE7E8");
        Info("右键「使用归屿安装」",menus>0 && menus<LocalInstaller.Extensions.Count?"菜单注册不完整，请关闭后重新开启。":
            "兼容菜单 · 右键安装包 → 显示更多选项。识别后由你确认。当前预览版未启用一级菜单。",
            Option("使用归屿安装",menus>0,on=>
            {
                DesktopIntegration.SetMenu(on);
                Notify(on?"已添加到当前用户的文件右键菜单。":"已移除归屿的文件右键菜单。");
            }),"\uE8B7");
        if(test)Page.Children.Add(Text("测试窗口不修改 Windows 集成设置。",13,false,Muted));
    }
}
