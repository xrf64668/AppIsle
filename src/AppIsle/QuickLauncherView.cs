using AppIsle.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VisualTreeHelper=Microsoft.UI.Xaml.Media.VisualTreeHelper;
using Windows.System;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    QuickHotKey? hotKey;
    Window? quick;
    TextBox? quickQuery;
    StackPanel? quickList;
    TextBlock? quickHeading;
    List<Entry> quickItems=[];
    int quickIndex,quickLimit=6;
    bool quickVisible,quickComposing;

    void SetupQuickAccess()
    {
        BindKey(VirtualKey.J,VirtualKeyModifiers.Control,ToggleQuick);
        hotKey=new(WinRT.Interop.WindowNative.GetWindowHandle(this),
            ()=>DispatcherQueue.TryEnqueue(()=>Try(ToggleQuick)));
        Closed+=(_,_)=>{hotKey.Dispose();quick?.Close();};
    }

    bool ApplyHotKey(bool enabled)
    {
        if(!enabled){hotKey!.Dispose();return true;}
        if(App.Smoke || App.TestUI)return false;
        if(hotKey!.Enable())return true;
        Notify("全局快捷键不可用或已被其他应用占用。仍可在归屿中按 Ctrl + J。",true);
        return false;
    }

    void QuickSettings()
    {
        Info("快速启动","在归屿内按 Ctrl + J，输入应用名称后按 Enter 启动。",
            ButtonOf("试一试",ToggleQuick),"\uE721");
        Page.Children.Add(Switch("全局快捷键   Ctrl + Alt + 空格",State.QuickHotKey,enabled=>
        {
            var previous=State.QuickHotKey;
            if(ApplyHotKey(enabled))
            {
                State.QuickHotKey=enabled;
                if(!Save()){State.QuickHotKey=previous;ApplyHotKey(previous);}
            }
            RenderContent(false);
        }));
        if(State.QuickHotKey && hotKey?.Registered!=true)
            Page.Children.Add(Text("本次未能注册快捷键，请关闭后重试。",13,false,Muted));
        Page.Children.Add(Text("开启后，归屿运行或最小化时都能唤起搜索窗。退出归屿即释放快捷键。",13,false,Muted));
    }

    void ToggleQuick()
    {
        if(quickVisible){HideQuick();return;}
        if(!ready || VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(p=>p.Child is ContentDialog))
        {
            Notify("请先关闭当前菜单或对话框。");
            return;
        }
        ShowQuick();
    }

    void HideQuick()
    {
        if(!quickVisible)return;
        quickVisible=false;
        quick?.AppWindow.Hide();
        if(quickQuery!=null)quickQuery.Text="";
        quickList?.Children.Clear();
        quickItems=[];
    }

    void ShowQuick()
    {
        if(quick==null)
        {
            var window=new Window{Title="归屿 · 快速启动"};
            quick=window;
            window.AppWindow.IsShownInSwitchers=false;
            if(window.AppWindow.Presenter is OverlappedPresenter p)
            {
                p.IsResizable=p.IsMaximizable=p.IsMinimizable=false;
                p.SetBorderAndTitleBar(true,false);
            }
            window.Activated+=(_,e)=>
            {
                if(e.WindowActivationState==WindowActivationState.Deactivated && !App.Smoke)HideQuick();
            };
            window.Closed+=(_,_)=>
            {
                quick=null;quickVisible=false;quickQuery=null;quickList=null;quickHeading=null;quickItems=[];
            };
        }
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        var dpi=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        quickLimit=Math.Clamp((int)((work.Height/dpi-190)/57),2,6);
        int width=(int)Math.Min(work.Width-28,574*dpi),height=(int)Math.Min(work.Height-24,(164+57*quickLimit)*dpi);
        quick.AppWindow.MoveAndResize(new(work.X+(work.Width-width)/2,work.Y+(work.Height-height)/3,width,height));
        var body=new Grid{Padding=new(18,16,18,12),RowSpacing=8,Background=Ink(Dark?"202126":"FBFCFF"),
            RequestedTheme=Root.RequestedTheme};
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new());
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        quickQuery=new TextBox{PlaceholderText="搜索本机应用",FontSize=19,MinHeight=46,
            CornerRadius=new(14),Padding=new(43,8,10,8)};
        AutomationProperties.SetName(quickQuery,"快速搜索本机应用");
        var search=new Grid();
        search.Children.Add(quickQuery);
        var magnifier=Glyph("\uE721",19,Blue);
        magnifier.HorizontalAlignment=Left;magnifier.Margin=new(15,0,0,0);magnifier.IsHitTestVisible=false;
        search.Children.Add(magnifier);
        body.Children.Add(search);
        quickHeading=Text("",13,true,Muted);
        quickHeading.Margin=new(10,3,0,0);
        Grid.SetRow(quickHeading,1);body.Children.Add(quickHeading);
        quickList=new StackPanel{Spacing=3};
        Grid.SetRow(quickList,2);body.Children.Add(quickList);
        var hints=Pair(Text("↑ ↓  选择       Enter  打开       Esc  关闭",13,false,Muted),
            ButtonOf("去找软件",ExploreQuick,"在找软件中继续搜索",flat:true));
        hints.Margin=new(10,0,0,0);
        Grid.SetRow(hints,3);body.Children.Add(hints);
        quickQuery.TextChanged+=(_,_)=>{if(quickVisible)FillQuick();};
        quickComposing=false;
        quickQuery.TextCompositionStarted+=(_,_)=>quickComposing=true;
        quickQuery.TextCompositionEnded+=(_,_)=>quickComposing=false;
        body.PreviewKeyDown+=QuickKey;
        quick.Content=body;
        quickVisible=true;
        FillQuick();
        quick.AppWindow.Show(!App.Smoke);
        if(!App.Smoke)
        {
            quick.Activate();
            quickQuery.Focus(FocusState.Programmatic);
        }
    }

    void ExploreQuick()
    {
        string query=quickQuery?.Text.Trim()??"";
        HideQuick();
        if(AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Minimized} presenter)presenter.Restore();
        AppWindow.Show(true);Activate();
        Navigate("找软件");
        Search.Text=query;
        Search.Focus(FocusState.Programmatic);
    }

    void FillQuick()
    {
        quickIndex=0;
        string term=quickQuery!.Text.Trim();
        quickItems=QuickSearch.Find(model.Apps,State,term,quickLimit);
        quickHeading!.Text=term.Length==0?"最近使用与常用应用":"本机应用";
        quickList!.Children.Clear();
        if(quickItems.Count==0)
        {
            var message=Text("没有可启动的匹配项，可前往「找软件」继续查找。",14,false,Muted);
            message.Margin=new(10,22,10,10);quickList.Children.Add(message);
            return;
        }
        foreach(var entry in quickItems)
        {
            FrameworkElement icon=icons.TryGetValue(entry.Key,out var bitmap)
                ? new Image{Source=bitmap,Width=31,Height=31}:Glyph("\uECAA",25,Blue);
            var subtitle=TrimLine(Text(State.Group(entry)+"  ·  "+entry.Source,12,false,Muted));
            var lines=new StackPanel{Spacing=1,Children={TrimLine(Text(entry.Name,15,true)),subtitle}};
            var action=ButtonOf(Leading(icon,lines),()=>OpenQuick(entry),"打开 "+entry.Name,flat:true);
            action.HorizontalAlignment=action.HorizontalContentAlignment=Stretch;
            action.Padding=new(14,4,14,4);action.Height=54;action.CornerRadius=new(12);
            quickList.Children.Add(action);
        }
        SelectQuick(0);
    }

    void SelectQuick(int change)
    {
        if(quickItems.Count==0)return;
        quickIndex=(quickIndex+quickItems.Count+change)%quickItems.Count;
        for(int i=0;i<quickItems.Count;i++)
            ((Button)quickList!.Children[i]).Background=i==quickIndex?Ink("3895FF",Dark?(byte)55:(byte)31):Clear;
    }

    void QuickKey(object sender,KeyRoutedEventArgs e)
    {
        if(quickComposing)return;
        if(e.Key==VirtualKey.Escape){e.Handled=true;HideQuick();return;}
        if(quickQuery==null || !ReferenceEquals(FocusManager.GetFocusedElement(quickQuery.XamlRoot),quickQuery) || quickItems.Count==0)return;
        if(e.Key is VirtualKey.Down or VirtualKey.Up)
        {
            e.Handled=true;SelectQuick(e.Key==VirtualKey.Down?1:-1);
        }
        else if(e.Key==VirtualKey.Enter)
        {
            e.Handled=true;Try(()=>OpenQuick(quickItems[quickIndex]));
        }
    }

    void OpenQuick(Entry item)
    {
        if(!quickVisible || !item.CanOpen || !model.Apps.Contains(item))return;
        HideQuick();
        Launch(item);
    }
}
