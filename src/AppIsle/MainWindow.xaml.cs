using AppIsle.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

internal partial class LibraryModel : ObservableObject
{
    [ObservableProperty] public partial string PageName { get; set; } = "我的应用";
    public List<Entry> Apps { get; set; } = [];
    public Preferences State { get; set; } = new();
    public Entry? Selected { get; set; }
}

public sealed partial class MainWindow : Window
{
    readonly LibraryStore store = new(Path.Combine(App.DataPath, "library.db"));
    readonly LibraryModel model = new();
    Preferences State => model.State;
    string CurrentPage => model.PageName;
    string Query => Search.Text.Trim();
    bool IsGroup => CurrentPage == "未分组" || State.Groups.Contains(CurrentPage);
    bool IsLibrary => IsGroup || CurrentPage == "我的应用";
    string? Filter => IsGroup ? CurrentPage : null;
    readonly List<(string Name, string Query, LibraryQuery Filters)> history = [("我的应用", "", new())];
    readonly Dictionary<string, WriteableBitmap> icons = [];
    readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    int position, scanGeneration, resizeKey;
    bool details = true, ready, readOnly, resizing;
    bool Dark => Root.ActualTheme == ElementTheme.Dark;
    static readonly (string Name, string Icon)[] Destinations =
        [("我的应用", "\uECA5"), ("找软件", "\uE721"), ("安装管理", "\uE896"),
         (UpdatesPage, "\uE895"), ("目录整理", "\uE8B7"), ("环境变量", "\uE943")];
    static readonly string[] Tints = ["FFB53A","9063E9","EC6791","53BD72","5298EE","3AB8BD"];

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIsle.ico"));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var width = Math.Min(work.Width - 32, (int)(1220 * dpi));
        var height = Math.Min(work.Height - 32, (int)(864 * dpi));
        AppWindow.MoveAndResize(new(work.X + (work.Width-width)/2,work.Y + (work.Height-height)/2,width,height));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)Math.Min(750 * dpi, width);
            p.PreferredMinimumHeight = (int)Math.Min(520 * dpi, height);
        }
        try { model.State = store.Load(); }
        catch (Exception ex) { readOnly = true; App.Log(ex); }
        State.EnsureWorkspace();
        SetTheme();
        noticeTimer.Tick += (_,_) => { Notice.IsOpen = false; noticeTimer.Stop(); };
        Root.Loaded += async (_,_) =>
        {
            if (ready) return;
            ready = true;
            Render();
            bool explicitOpen=pendingInstaller!=null || openingUpdates;
            ProcessDesktopRequest();
            await Scan();
            if(desktopClosed)return;
            if(State.KeepInTray && tray?.Visible!=true && !App.TestUI)Notify("托盘暂时不可用，关闭窗口将退出。",true);
            if (readOnly) Notify("无法读取本地设置。本次使用临时布局，不会覆盖原数据。", true);
            if (App.Smoke) await SmokeTest();
            else if (!App.TestUI && !explicitOpen && State.CheckUpdates && AppWindow.IsVisible) await CheckUpdates(false);
        };
        Root.SizeChanged += async (_,_) =>
        {
            if (!ready || resizing) return;
            resizing = true;
            await Task.Delay(120);
            resizing = false;
            if (resizeKey != WidthKey) Render();
        };
        Root.ActualThemeChanged += (_,_) => { if(ready) Render(); };
        Search.TextChanged += (_,_) =>
        {
            if (!ready) return;
            if (CurrentPage=="找软件")
            {
                focusedProduct=null;
                if(onlineQuery!=Query)ResetLookup();
            }
            selection.Clear();
            RenderContent(true);
        };
        Search.KeyDown+=(_,args)=>
        {
            if(CurrentPage!="找软件" || args.Key!=VirtualKey.Enter)return;
            args.Handled=true;
            _=SearchWeb();
        };
        SetupLibraryInput();
        SetupQuickAccess();
        SetupInstallerDrop();
        BindKey(VirtualKey.K, VirtualKeyModifiers.Control, () =>
        {
            if(CurrentPage=="安装管理")Navigate("找软件");
            Search.Focus(FocusState.Programmatic);
            Search.SelectAll();
        });
        BindKey(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = CurrentPage==UpdatesPage ? RefreshUpdates() : Scan());
        BindKey(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (tileDrag?.Cancel() == true || CancelMarquee()) return;
            if (selectMode) { StopSelecting(); RenderContent(false); }
            else if (Query.Length > 0) Search.Text = "";
            else if (IsLibrary) SetQuery(new());
        });
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) tileDrag?.Cancel();
            else if(ready && inventoryReady && !removalBusy && !SetupBusy && !HasDialog &&
                State.Removal is {Reviewed:false})_=Scan();
        };
        Closed += (_, _) => {tileDrag?.Detach();lookup?.Cancel();};
        AppWindow.Closing += (_,args)=>
        {
            if(HideToTray()){args.Cancel=true;return;}
            if(removalBusy){args.Cancel=true;Notify("请等待卸载检查结束。");return;}
            if(upgradeQueue!=null){args.Cancel=true;Navigate(UpdatesPage);Notify("请在安装器结束后退出。");return;}
            if(transfer!=null){args.Cancel=true;transfer.Cancel();Notify("正在取消任务，请稍后关闭。");return;}
            if(!SetupBusy)return;
            args.Cancel=true;
            if(runningJob!=null){Navigate("安装管理");ShowRecord(runningJob);}
            Notify("安装任务正在进行。可在下载阶段取消，安装开始后请等待核对完成。");
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    void BindKey(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_,args) => { args.Handled = true; action(); };
        Root.KeyboardAccelerators.Add(shortcut);
    }

    int WidthKey => (int)Root.ActualWidth / 8;
    void SetTheme() => Root.RequestedTheme = State.Theme switch
    {
        "深色" => ElementTheme.Dark, "浅色" => ElementTheme.Light, _ => ElementTheme.Default
    };

    static SolidColorBrush Ink(string hex, byte opacity = 255)
    {
        var rgb = Convert.ToInt32(hex, 16);
        return new(Color.FromArgb(opacity, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }
    SolidColorBrush Blue => Ink(Dark ? "449CFF" : "006BE6");
    SolidColorBrush Muted => Ink(Dark ? "B1B8C7" : "606774");
    SolidColorBrush Surface => Ink(Dark ? "32343A" : "F3F5FA");
    SolidColorBrush Line => Ink(Dark ? "FFFFFF" : "273954", 30);
    static SolidColorBrush Clear => new(Colors.Transparent);
    static SolidColorBrush White => new(Colors.White);

    static StackPanel Row(params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    static Grid Pair(FrameworkElement label, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new(){Width = GridLength.Auto});
        Grid.SetColumn(control, 1);
        grid.Children.Add(label); grid.Children.Add(control);
        return grid;
    }

    static TextBlock Text(string value, double size = 15, bool strong = false, Brush? ink = null)
    {
        var t = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, FontWeight = new FontWeight((ushort)(strong ? 600 : 400)) };
        if (ink != null) t.Foreground = ink;
        return t;
    }

    static FontIcon Glyph(string value, double size = 18, Brush? ink = null)
    {
        var icon = new FontIcon { Glyph = value, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons") };
        if (ink != null) icon.Foreground = ink;
        return icon;
    }

    Button ButtonOf(object content, Action click, string label = "", bool primary = false, bool flat = false)
    {
        var button = new Button { Content = content, CornerRadius = new(10), MinHeight = 34, Padding = new(12,6,12,6),
            VerticalAlignment = VerticalAlignment.Center };
        if (primary)
        {
            button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Background = Ink("006DE6"); button.Foreground = White;
        }
        if (flat) { button.Background = Clear; button.BorderBrush = Clear; }
        if (label.Length > 0)
        {
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
        button.Click += (_,_) => Try(click);
        return button;
    }

    Button IconButton(string glyph, string name, Action click, bool selected = false)
    {
        var b = ButtonOf(Glyph(glyph,17, selected ? Blue : null), click, name, flat:true);
        b.Width = 37; b.Height = 35; b.Padding = new(0);
        if (selected) b.Background = Ink("2987FF", 35);
        return b;
    }

    Border Rule() => new() { Height = 1, Margin = new(0,8,0,8), Background = Line };

    void Notify(string message, bool error = false)
    {
        Notice.Severity = error ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        Notice.ActionButton = null;
        noticeTimer.Interval=TimeSpan.FromSeconds(4);
        Notice.Message = message;
        Notice.IsOpen = true; noticeTimer.Stop(); noticeTimer.Start();
    }

    void Try(Action click)
    {
        try { click(); }
        catch (Exception ex) { Notify(ex.Message, true); }
    }

    bool Save()
    {
        if (readOnly) { Notify("本次更改仅在当前窗口有效。",true); return false; }
        try { store.Save(State); return true; }
        catch (LayoutConflictException)
        {
            readOnly = true;
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    model.State = store.Load();
                    StopRemovalScan();
                    ApplyHotKey(State.QuickHotKey);
                    readOnly = editing = false;
                    StartCacheTracking();
                    history.Clear(); history.Add(("我的应用", "",new())); position = 0;
                    model.PageName = "我的应用";
                    Search.Text = "";
                    SetTheme();
                    await Scan();
                    Notify("其他窗口已更改布局，已重新载入。请重试刚才的操作。", true);
                }
                catch (Exception ex) { readOnly = true; App.Log(ex); Notify("无法重新读取布局，请重启归屿。", true); }
            });
        }
        catch (Exception ex) { Notify("无法保存设置，请检查本地存储。", true); App.Log(ex); }
        return false;
    }

    void Copy(string value)
    {
        var clip = new DataPackage();
        clip.SetText(value); Clipboard.SetContent(clip); Clipboard.Flush();
        Notify("已复制到剪贴板");
    }

    async Task Scan()
    {
        var generation = ++scanGeneration;
        Foot.Text = "正在读取应用…";
        var manual = State.Shortcuts.ToArray();
        try
        {
            var entries = await ShellLibrary.OnSta(() => ShellLibrary.Read(manual));
            if (generation != scanGeneration) return;
            if(State.Removal is { Reviewed:false } review && !SetupBusy && !readOnly &&
                await Task.Run(()=>RemovalScan.Absent(review,entries)) && State.Removal==review &&
                generation==scanGeneration && !SetupBusy)ConfirmRemoval(review);
            if(generation!=scanGeneration || desktopClosed)return;
            StopSelecting();
            model.Apps = entries;
            coldCacheEntries=null;
            RefreshInstallations(entries);
            if(State.Removal is {Reviewed:true} removed)StartRemovalScan(removed);
            if(cacheLifetime!=null)_=CacheAfterDelay(700);
            State.EnsureWorkspace();
            model.Selected = entries.FirstOrDefault(a => a.Key == model.Selected?.Key)
                ?? entries.FirstOrDefault(a => a.ShortName == "VS Code") ?? entries.FirstOrDefault();
            Render();
            await ShellLibrary.OnSta(() =>
            {
                foreach (var entry in entries)
                {
                    if (generation != scanGeneration) break;
                    try
                    {
                        var icon = entry.Missing ? null : ShellLibrary.Icon(entry.IconPath) ?? ShellLibrary.Icon(entry.Target);
                        if (icon != null) DispatcherQueue.TryEnqueue(() => SetIcon(entry.Key, icon));
                    }
                    catch (Exception) { /* A broken shell icon must not hide the application. */ }
                }
                return true;
            });
        }
        catch (Exception ex) { App.Log(ex); Notify("读取应用失败。可按 F5 重试或手动添加程序。", true); }
    }

    readonly Dictionary<string,List<ContentControl>> iconHosts = [];
    void SetIcon(string key, ShellLibrary.Pixels pixels)
    {
        var bmp = new WriteableBitmap(pixels.Width, pixels.Height);
        using (var stream = bmp.PixelBuffer.AsStream()) stream.Write(pixels.Buffer);
        bmp.Invalidate();
        icons[key] = bmp;
        if (iconHosts.TryGetValue(key, out var hosts))
            foreach (var host in hosts) host.Content = new Image { Source = bmp, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    }

    ContentControl AppIcon(Entry entry, double size)
    {
        var host = new ContentControl { Width = size, Height = size, HorizontalAlignment = Center,
            VerticalContentAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (icons.TryGetValue(entry.Key, out var bmp)) host.Content = new Image { Source = bmp, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        else
        {
            host.Content = Glyph("\uECAA",size*0.72,Blue);
            if (!iconHosts.ContainsKey(entry.Key)) iconHosts[entry.Key] = [];
            iconHosts[entry.Key].Add(host);
        }
        return host;
    }

    void Navigate(string name)
    {
        var search = IsLibrary && name == "找软件" ? Query : "";
        if (name != CurrentPage)
        {
            history[position] = (CurrentPage, Query, libraryQuery);
            history.RemoveRange(position + 1, history.Count - position - 1);
            history.Add((name, search, new()));
            position++;
        }
        ShowPage(name, search);
    }

    void Traverse(int step)
    {
        if (position + step < 0 || position + step >= history.Count) return;
        history[position] = (CurrentPage, Query, libraryQuery);
        position += step;
        ShowPage(history[position].Name, history[position].Query, history[position].Filters);
    }

    void ShowPage(string name, string search, LibraryQuery? previous = null)
    {
        StopSelecting();
        libraryQuery = State.View==2 ? new() : previous ?? new();
        if (name=="找软件" && previous==null)
        {
            ResetLookup();
            catalogCategory=null;
            catalogScope=0;
        }
        if(name!="找软件" && lookup!=null)ResetLookup();
        model.PageName = name;
        Search.Text = search;
        Render();
        Viewer.ChangeView(null, 0, null, true);
    }

    void Render()
    {
        resizeKey = WidthKey;
        bool narrow = Root.ActualWidth < 970;
        SidebarColumn.Width = new(narrow ? 89 : Root.ActualWidth >= 1260 ? 226 : 205);
        Brand.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        Root.Background = Ink(Dark ? "1C1D20" : "FDFDFF");
        AppWindow.TitleBar.ButtonForegroundColor = Dark ? Colors.White : Colors.Black;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        Sidebar.Background = new LinearGradientBrush
        {
            StartPoint = new(0,0), EndPoint = new(0.6,1),
            GradientStops =
            {
                new() { Color = Ink(Dark ? "222D41" : "E5F0FF").Color, Offset = 0 },
                new() { Color = Ink(Dark ? "292B38" : "F1EFFB").Color, Offset = 0.5 },
                new() { Color = Ink(Dark ? "203148" : "DEEAFB").Color, Offset = 1 }
            }
        };
        Heading.Text = CurrentPage==UpdatesPage?"软件更新":CurrentPage;
        Nav.Children.Clear(); BottomNav.Children.Clear();
        void Item(string name,string glyph,string? color=null)
        {
            bool selected = CurrentPage == name;
            var caption=name==UpdatesPage?"软件更新":name;
            var icon = Glyph(glyph,18,selected ? White : color == null ? null : Ink(color));
            var content = Row(icon);
            if (!narrow)
            {
                var label = Text(caption,15,selected,selected ? White : null);
                label.MaxWidth = SidebarColumn.Width.Value - 90;
                label.MaxLines = 1; label.TextTrimming = TextTrimming.CharacterEllipsis;
                content.Children.Add(label);
                if(name==UpdatesPage && AvailableCount>0)
                    content.Children.Add(Text(AvailableCount.ToString(),12,true,selected?White:Blue));
            }
            var b = ButtonOf(content,()=>Navigate(name),caption,selected,!selected);
            b.Padding = new(narrow? 3 : 11,8,narrow?3:8,8); b.Height = 42;
            b.HorizontalContentAlignment = narrow ? Center : Left; b.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (color != null) b.ContextFlyout = GroupMenu(name);
            (name == "设置" ? BottomNav : Nav).Children.Add(b);
        }
        foreach(var d in Destinations) Item(d.Name,d.Icon);
        var add = IconButton("\uE710","新建分组",()=> _ = NewGroup(false));
        Nav.Children.Add(narrow ? add : Pair(Text("我的分组",13,false,Muted),add));
        Nav.Children[Nav.Children.Count-1].SetValue(FrameworkElement.MarginProperty,new Thickness(narrow?0:10,24,0,0));
        for(var i=0;i<State.Groups.Count;i++) Item(State.Groups[i],"\uE8D5",Tints[State.GroupColor(State.Groups[i])]);
        Item("未分组","\uE838");
        Item("设置","\uE713");
        History.Children.Clear();
        var back = IconButton("\uE76B","后退",()=>Traverse(-1));
        var forward = IconButton("\uE76C","前进",()=>Traverse(1));
        back.IsEnabled = position>0; forward.IsEnabled = position<history.Count-1;
        History.Children.Add(back); History.Children.Add(forward);
        History.Visibility = Root.ActualWidth < 1040 ? Visibility.Collapsed : Visibility.Visible;
        Views.Children.Clear(); Actions.Children.Clear(); Tools.Children.Clear();
        Search.Width = CurrentPage=="找软件" ? Math.Min(330, Root.ActualWidth*.30) : Root.ActualWidth < 1040 ? 146 : 198;
        SearchBox.Visibility = CurrentPage is "设置" or "安装管理" ? Visibility.Collapsed : Visibility.Visible;
        if(CurrentPage=="安装管理")
            Actions.Children.Add(ButtonOf(Row(Glyph("\uE8B7",15,Blue),Text("识别本地安装包",14,true,Blue)),
                ()=>_ = PickInstaller(),"选择文件或拖入安装管理",flat:true));
        Search.PlaceholderText = CurrentPage switch {
            "找软件"=>"软件名称 · Enter 搜官网","目录整理"=>"搜索目录","环境变量"=>"搜索 PATH",_=>"搜索应用"};
        if(CurrentPage=="找软件")
        {
            var online=ButtonOf(Row(Glyph("\uE774",15,Blue),Text("搜官网",14,true,Blue)),()=>_ = SearchWeb(),"搜官网 · Enter",flat:true);
            online.Background=Ink("388BED",26);online.CornerRadius=new(16);
            Tools.Children.Add(online);
            Tools.Children.Add(IconButton("\uE896","下载中心",()=>ShowDownloads()));
        }
        if (IsLibrary)
        {
            if (IsGroup && CurrentPage != "未分组")
            {
                var manage = IconButton("\uE712", "管理分组", () => { });
                manage.Flyout = GroupMenu(CurrentPage);
                Actions.Children.Add(manage);
            }
            Views.Children.Add(Tabs(["图标","列表","磁贴"],State.View,view=>
            {
                if(view==State.View)return;
                StopSelecting();
                editing=false;
                State.View=view;
                if(view==2){libraryQuery=new();Search.Text="";}
                Save();
                Render();
                Viewer.ChangeView(null,0,null,true);
            }));
            if(Root.ActualWidth>=1090)Actions.Children.Add(IconButton("\uE765","快速启动 · Ctrl + J",ToggleQuick));
            Actions.Children.Add(IconButton("\uE710","添加本地应用",()=>_ = AddApp()));
            Tools.Children.Add(IconButton("\uE946","切换详情",()=>{details=!details;Render();},details));
        }
        bool inspector = IsLibrary && details || CurrentPage is "找软件" or "安装管理" or UpdatesPage;
        DetailColumn.Width = new(inspector ? Math.Clamp(Root.ActualWidth * .252,232,340) : 0);
        Inspector.Visibility = inspector ? Visibility.Visible : Visibility.Collapsed;
        RenderContent(false);
    }

    void RenderContent(bool top)
    {
        refreshCacheLabel=null;
        ClearProgressLabels();
        CancelMarquee();
        itemViews.Clear();
        tileDrag?.Detach();
        tileDrag = null;
        iconHosts.Clear();
        Page.Children.Clear(); Panel.Children.Clear(); Bar.Children.Clear();
        if(transfer!=null)RenderTransfer();
        taskBanner=null;
        Foot.Text = "";
        if (top) Viewer.ChangeView(null,0,null,true);
        if (!IsLibrary) DetailViewer.ChangeView(null,0,null,true);
        if (IsLibrary)
        {
            RenderLibrary();
            if(State.Removal!=null && !selectMode)RemovalBanner(State.Removal);
        }
        else switch (CurrentPage)
        {
            case "找软件": RenderCatalog(); break;
            case "安装管理": RenderInstall(); break;
            case UpdatesPage: RenderUpdates(); break;
            case "目录整理": RenderDirectories(); break;
            case "环境变量": RenderEnvironment(); break;
            case "设置": RenderSettings(); break;
        }
        UpdateTaskBanner();
    }
}
