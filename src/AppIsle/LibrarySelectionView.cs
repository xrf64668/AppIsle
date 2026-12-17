using AppIsle.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Text;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    readonly LibrarySelection selection = new();
    readonly Dictionary<string,(Button Button, Border Dot)> itemViews = [];
    bool selectMode;
    Point? marqueeStart;
    uint marqueePointer;
    string[] beforeMarquee = [];
    bool marqueeActive;

    static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    void SetupLibraryInput()
    {
        var all = new KeyboardAccelerator { Key=VirtualKey.A,Modifiers=VirtualKeyModifiers.Control };
        all.Invoked += (_,args) =>
        {
            if (!IsLibrary || State.View==2 || visibleRows.Count==0 ||
                FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or TextBlock or ComboBox) return;
            args.Handled=true;
            selection.All(visibleRows);
            ShowSelection();
        };
        Root.KeyboardAccelerators.Add(all);
        Page.Background=Clear;
        Page.PointerPressed += (_,e) =>
        {
            if (!IsLibrary || State.View==2 || marqueeStart!=null ||
                e.Pointer.PointerDeviceType!=PointerDeviceType.Mouse ||
                !e.GetCurrentPoint(Page).Properties.IsLeftButtonPressed) return;
            if (!Page.CapturePointer(e.Pointer)) return;
            marqueePointer=e.Pointer.PointerId;
            marqueeStart=e.GetCurrentPoint(SelectionLayer).Position;
            beforeMarquee=selection.Keys.ToArray();
            e.Handled=true;
        };
        Page.PointerMoved += (_,e) =>
        {
            if (marqueeStart is not { } start || marqueePointer!=e.Pointer.PointerId) return;
            var p=e.GetCurrentPoint(SelectionLayer).Position;
            p.X=Math.Clamp(p.X,0,SelectionLayer.ActualWidth);
            p.Y=Math.Clamp(p.Y,0,SelectionLayer.ActualHeight);
            var bounds=new Rect(start,p);
            if (!marqueeActive && bounds.Width<5 && bounds.Height<5) return;
            marqueeActive=true;
            Canvas.SetTop(SelectionRect,bounds.Y);Canvas.SetLeft(SelectionRect,bounds.X);
            SelectionRect.Width=bounds.Width;SelectionRect.Height=bounds.Height;
            SelectionRect.Visibility=Visibility.Visible;
            selection.Clear();
            if (Down(VirtualKey.Control)) selection.Keys.UnionWith(beforeMarquee);
            foreach(var (key,view) in itemViews)
            {
                var origin=view.Button.TransformToVisual(SelectionLayer).TransformPoint(new());
                if (bounds.Left<origin.X+view.Button.ActualWidth && bounds.Right>origin.X &&
                    bounds.Top<origin.Y+view.Button.ActualHeight && bounds.Bottom>origin.Y)
                    selection.Keys.Add(key);
            }
            HighlightSelection();
            e.Handled=true;
        };
        Page.PointerReleased += (_,e) =>
        {
            if (marqueeStart==null || marqueePointer!=e.Pointer.PointerId) return;
            bool active=marqueeActive;
            EndMarquee();
            if (active) ShowSelection();
            e.Handled=true;
        };
        Page.PointerCanceled += (_,_)=>CancelMarquee();
        Page.PointerCaptureLost += (_,_)=>CancelMarquee();
    }

    void EndMarquee()
    {
        marqueeStart=null;marqueeActive=false;beforeMarquee=[];
        SelectionRect.Visibility=Visibility.Collapsed;
        Page.ReleasePointerCaptures();
    }

    bool CancelMarquee()
    {
        if (marqueeStart==null) return false;
        selection.Clear();
        selection.Keys.UnionWith(beforeMarquee);
        EndMarquee();
        HighlightSelection();
        return true;
    }

    Grid WrapSelectable(Entry app,Button button)
    {
        var view=new Grid();
        view.Children.Add(button);
        var mark=new Border
        {
            Width=19,Height=19,CornerRadius=new(10),BorderThickness=new(1),
            VerticalAlignment=State.View==1 ? VerticalAlignment.Center : VerticalAlignment.Top,
            HorizontalAlignment=Right,Margin=new(0,5,5,5),IsHitTestVisible=false
        };
        if (selectMode && State.View==1) button.Padding=new(10,8,32,8);
        view.Children.Add(mark);
        itemViews[app.Key]=(button,mark);
        return view;
    }

    void HighlightSelection()
    {
        bool multi=selectMode || marqueeActive;
        var selected=Ink("5090EF",Dark?(byte)58:(byte)30);
        var normal=Clear;
        foreach (var (key,view) in itemViews)
        {
            bool active=multi ? selection.Keys.Contains(key) : model.Selected?.Key==key;
            view.Button.Background=active?selected:normal;
            view.Dot.Visibility=multi?Visibility.Visible:Visibility.Collapsed;
            if (!multi) continue;
            view.Dot.BorderBrush=active?Blue:Ink("9099A8",180);
            view.Dot.Background=active?Blue:Surface;
            if(active) view.Dot.Child ??= Glyph("\uE73E",10,White);
            else view.Dot.Child=null;
            AutomationProperties.SetItemStatus(view.Button,active?"已选择":"未选择");
        }
    }

    void RefreshSelection()
    {
        refreshCacheLabel=null;
        HighlightSelection();
        Panel.Children.Clear();
        DetailViewer.ChangeView(null,0,null,true);
        if (selectMode)
        {
            Bar.Children.Clear();
            SelectionToolbar();
            RenderBatch();
        }
        else if(model.Selected!=null && details) RenderInspector(model.Selected);
        int count=visibleRows.Count;
        Foot.Text=selectMode ? $"已选择 {selection.Keys.Count} 项，共 {count} 项" :
            $"{count} 项  ·  {visibleRows.Count(a=>a.Install!=null)} 项有安装记录  ·  {visibleRows.Count(a=>a.CanOpen)} 项可启动";
    }

    void StopSelecting()
    {
        CancelMarquee();
        lastClickKey=null;
        selection.Clear();
        selectMode=false;
    }

    void ShowSelection()
    {
        lastClickKey=null;
        bool redraw=!selectMode || !details;
        selectMode=details=true;
        if(redraw) Render();
        else RefreshSelection();
    }

    void StartSelecting(Entry? entry)
    {
        selection.Clear();
        if (entry!=null) selection.Select(visibleRows,entry,false,false,null);
        ShowSelection();
    }

    bool SelectMultiple(Entry app)
    {
        bool shift=Down(VirtualKey.Shift),ctrl=Down(VirtualKey.Control);
        if (!selectMode && !shift && !ctrl) return false;
        if (!selectMode && ctrl && model.Selected!=null && model.Selected!=app)
            selection.Keys.Add(model.Selected.Key);
        selection.Select(visibleRows,app,shift,ctrl,model.Selected?.Key);
        ShowSelection();
        return true;
    }

    void SelectionToolbar()
    {
        bool all=visibleRows.Count>0 && selection.Keys.Count==visibleRows.Count;
        var toggle=ButtonOf(all?"取消全选":"全选",()=>
        {
            if (all) selection.Clear(); else selection.All(visibleRows);
            RefreshSelection();
        },flat:true);
        toggle.IsEnabled=visibleRows.Count>0;
        var done=ButtonOf("完成",()=>{StopSelecting();RenderContent(false);},primary:true);
        Bar.Children.Add(Pair(Text($"已选择 {selection.Keys.Count} 项",15,true),Row(toggle,done)));
    }

    void RenderBatch()
    {
        var selected=visibleRows.Where(a=>selection.Keys.Contains(a.Key)).ToList();
        var icons=Row(); icons.HorizontalAlignment=Center;
        foreach(var entry in selected.Take(3)) icons.Children.Add(AppIcon(entry,46));
        if (selected.Count==0) icons.Children.Add(Glyph("\uE762",35,Blue));
        Panel.Children.Add(icons);
        var heading=Text(selected.Count==0?"选择应用":$"已选择 {selected.Count} 项",19,true);
        heading.HorizontalAlignment=Center; Panel.Children.Add(heading);
        if(selected.Count==0)
        {
            Panel.Children.Add(Text("点选应用，或从空白处拖动框选。按住 Shift 可连续选择，Ctrl + A 全选当前列表。",14,false,Muted));
            return;
        }
        var sizes=selected.Where(a=>a.Install?.Bytes!=null).DistinctBy(a=>a.Install!.Id).ToList();
        if(sizes.Count>0)
        {
            var summary=Text($"{sizes.Count} 项提供大小，合计约 {Installation.FormatSize(sizes.Sum(a=>a.Install!.Bytes))}",13,false,Muted);
            summary.TextAlignment=TextAlignment.Center;Panel.Children.Add(summary);
        }
        Panel.Children.Add(Rule());
        var group=ButtonOf(Row(Glyph("\uE8B7",16),Text("移入分组",14)),()=>_ = AssignSelected(selected),primary:true);
        AutomationProperties.SetName(group,"移入分组");
        group.HorizontalAlignment=Stretch;group.Height=40;Panel.Children.Add(group);
        var ready=selected.Where(a=>a.CanOpen).ToList();
        var pin=ButtonOf(Row(Glyph("\uE840",16),Text("固定到工作空间",14)),()=>_ = PinSelected(ready));
        AutomationProperties.SetName(pin,"固定到工作空间");
        pin.HorizontalAlignment=Stretch;pin.Height=40;pin.IsEnabled=ready.Count>0 && State.Spaces.Count>0;
        Panel.Children.Add(pin);
        if(ready.Count!=selected.Count)Panel.Children.Add(Text($"固定时会跳过 {selected.Count-ready.Count} 个无法启动的项目。",13,false,Muted));
        DetailAction("\uE896","导出所选清单…",()=>_ = Export(selected));
        Panel.Children.Add(Rule());
        Panel.Children.Add(Text("已选应用",13,false,Muted));
        foreach(var entry in selected.Take(8))
        {
            var name=Text(entry.Name,13);
            name.MaxLines=1;name.TextTrimming=TextTrimming.CharacterEllipsis;
            Panel.Children.Add(name);
        }
        if(selected.Count>8)Panel.Children.Add(Text($"另有 {selected.Count-8} 项",13,false,Muted));
    }

    async Task AssignSelected(List<Entry> selected)
    {
        var options=State.Groups.Append("未分组").ToArray();
        var box=new ComboBox { ItemsSource=options,SelectedIndex=0,HorizontalAlignment=Stretch };
        AutomationProperties.SetName(box,"目标分组");
        var body=new StackPanel { Spacing=11 };
        body.Children.Add(Text("只更改归屿中的分组，文件、快捷方式和磁贴均保留。",14));
        body.Children.Add(box);
        if (!await Confirm($"将 {selected.Count} 项移入分组",body,"移入") || box.SelectedItem is not string group) return;
        var before=selected.Where(a=>State.Group(a)!=group)
            .ToDictionary(a=>a.Key,a=>State.Assignments.GetValueOrDefault(a.Key));
        foreach(var key in before.Keys) State.Assignments[key]=group;
        StopSelecting();
        RenderContent(false);
        if(before.Count==0) { Notify($"所选应用已在「{group}」中"); return; }
        if(!Save()) return;
        var owner=State;
        Notify($"已将 {before.Count} 项移入「{group}」");
        Notice.ActionButton=ButtonOf("撤销",()=>
        {
            if(owner!=State || before.Any(p=>State.Assignments.GetValueOrDefault(p.Key)!=group ||
                p.Value is not (null or "未分组") && !State.Groups.Contains(p.Value)))
            { Notify("分组已变动，请在应用库中重新选择。",true);return; }
            foreach(var (key,old) in before)
            {
                if(old==null) State.Assignments.Remove(key);
                else State.Assignments[key]=old;
            }
            if(Save()) Notify("已撤销批量分组");
            RenderContent(false);
        });
        noticeTimer.Stop();noticeTimer.Interval=TimeSpan.FromSeconds(9);noticeTimer.Start();
    }

    async Task PinSelected(List<Entry> selected)
    {
        if (selected.Count==0) return;
        var box=new ComboBox { ItemsSource=State.Spaces.Select(s=>s.Name).ToArray(),
            SelectedIndex=State.SpaceIndex,HorizontalAlignment=Stretch };
        AutomationProperties.SetName(box,"目标工作空间");
        if (!await Confirm($"固定 {selected.Count} 个应用",box,"固定") || box.SelectedIndex<0) return;
        var space=State.Spaces[box.SelectedIndex];
        int count=space.Tiles.Count;
        foreach(var entry in selected) space.Pin(entry.Key);
        State.SpaceIndex=box.SelectedIndex;
        State.View=2;
        StopSelecting();
        if(Save()) Notify(space.Tiles.Count==count ? "所选应用已经固定" : $"已向「{space.Name}」添加 {space.Tiles.Count-count} 个磁贴");
        Navigate("我的应用");
    }

    async Task Export(List<Entry> selected)
    {
        if(App.Smoke || selected.Count==0) return;
        try
        {
            var picker=new FileSavePicker { SuggestedFileName="归屿应用清单-"+DateTime.Now.ToString("yyyyMMdd") };
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add("CSV 表格",new List<string>{".csv"});
            var file=await picker.PickSaveFileAsync();
            if(file==null) return;
            await File.WriteAllLinesAsync(file.Path,LibraryExport.Csv(selected,State),new UTF8Encoding(true));
            Notify($"已导出 {selected.Count} 项，未包含本机路径和启动历史。");
        }
        catch(Exception) { Notify("无法导出清单，请检查保存位置。",true); }
    }
}
