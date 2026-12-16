using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Diagnostics;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    Workspace Space => State.Spaces[State.SpaceIndex];
    double LibraryWidth => Math.Max(230, Root.ActualWidth - SidebarColumn.Width.Value - DetailColumn.Width.Value - 62);
    bool editing;

    void RenderLibrary()
    {
        var items = model.Apps.Where(a => (Filter == null || Filter == State.Group(a)) && State.Matches(a, Query)).ToList();
        if (State.View == 2 && State.Spaces.Count > 0)
        {
            RenderTiles(items);
            return;
        }
        if (model.Selected == null || !items.Contains(model.Selected)) model.Selected = items.FirstOrDefault();
        if (items.Count == 0)
        {
            Page.Children.Add(Text(model.Apps.Count == 0 ? "应用库" : "没有匹配的应用",22,true));
            Page.Children.Add(Text(IsGroup ? "在「我的应用」中选中应用，即可更改所属分组。" : "可以添加本地程序，或去官网找软件。",15,false,Muted));
            Page.Children.Add(ButtonOf("去找软件",()=>Navigate("找软件")));
        }
        else
        {
            var common = Query.Length==0 && Filter==null ? State.Frequent(items).ToList() : [];
            if (common.Count > 0)
            {
                Section("常用",common);
                Page.Children.Add(Rule());
            }
            var others = items.Except(common).ToList();
            if (others.Count>0)
                Section(Query.Length>0 ? "搜索结果" : common.Count>0 ? "其他应用" : "所有应用",others);
            if (model.Selected != null) RenderInspector(model.Selected);
        }
        Foot.Text = $"{items.Count} 个应用";
    }

    void Section(string label, List<Entry> entries)
    {
        Page.Children.Add(Text(label,18,true));
        var grid = new Grid { RowSpacing = 8, ColumnSpacing = 5 };
        var count = State.View == 1 ? 1 : Math.Clamp((int)(LibraryWidth/110),2,8);
        for(int i=0;i<count;i++) grid.ColumnDefinitions.Add(new());
        for(int i=0;i<entries.Count;i++)
        {
            if (i%count == 0) grid.RowDefinitions.Add(new(){Height = GridLength.Auto});
            var app = entries[i];
            bool selected = app == model.Selected;
            var name = Text(app.ShortName,14,selected);
            name.MaxLines=2; name.TextTrimming = TextTrimming.CharacterEllipsis;
            FrameworkElement content;
            if (State.View == 1)
            {
                var row = Pair(name,Text(State.Group(app),13,false,Muted));
                var line = new Grid { ColumnSpacing=12 };
                line.ColumnDefinitions.Add(new(){Width=GridLength.Auto}); line.ColumnDefinitions.Add(new());
                line.Children.Add(AppIcon(app,32)); Grid.SetColumn(row,1); line.Children.Add(row); content=line;
            }
            else
            {
                name.TextAlignment = TextAlignment.Center;
                var stack = new StackPanel { Spacing=9 };
                stack.Children.Add(AppIcon(app, Math.Clamp(LibraryWidth/count*.54,46,77)));
                stack.Children.Add(name); content=stack;
            }
            var b=ButtonOf(content,()=>Select(app),app.Name,flat:true);
            b.HorizontalAlignment=Stretch; b.HorizontalContentAlignment=Stretch;
            b.VerticalAlignment=VerticalAlignment.Stretch;
            b.Padding = State.View==1 ? new(12,8,12,8) : new(4,14,4,12);
            b.CornerRadius = new(14);
            if (selected) b.Background = Ink("5090EF",Dark?(byte)58:(byte)30);
            BindAppMenu(b,app);
            Grid.SetColumn(b,i%count); Grid.SetRow(b,i/count); grid.Children.Add(b);
        }
        Page.Children.Add(grid);
    }

    string? lastClickKey;
    long lastClick;
    void Select(Entry entry)
    {
        long now = Environment.TickCount64;
        if (model.Selected==entry && lastClickKey==entry.Key && now-lastClick < 500)
        {
            lastClickKey=null;
            Launch(entry);
            return;
        }
        (lastClickKey,lastClick)=(entry.Key,now);
        if(model.Selected==entry && details) return;
        model.Selected=entry;
        details=true;
        Render();
    }

    void Launch(Entry app)
    {
        ShellLibrary.Start(app);
        State.Record(app); Save();
        if (State.View!=2) RenderContent(false);
        Notify("已请求打开 "+app.Name);
    }

    void BindAppMenu(Button b,Entry app)
    {
        var menu=new MenuFlyout();
        void Add(string title, Action action)
        {
            var m = new MenuFlyoutItem {Text=title};
            m.Click += (_,_) => Try(action);
            menu.Items.Add(m);
        }
        Add("打开应用",()=>Launch(app));
        foreach(var space in State.Spaces)
            Add("固定到「"+space.Name+"」",()=> {space.Pin(app.Key); Save(); RenderContent(false); Notify($"已固定到「{space.Name}」");});
        b.ContextFlyout = menu;
    }

    void RenderInspector(Entry app, Tile? tile = null, List<Tile>? visible = null)
    {
        Panel.Children.Add(AppIcon(app,98));
        var title=Text(app.Name,20,true);
        title.TextAlignment=TextAlignment.Center; Panel.Children.Add(title);
        if (tile != null && editing && visible != null)
        {
            Panel.Children.Add(Rule());
            Panel.Children.Add(Text("磁贴大小",14,false,Muted));
            var sizeRow = new Grid {ColumnSpacing=2};
            string[] names = ["小","中","宽","大"];
            for(int i=0;i<4;i++)
            {
                var size = (TileSize)i;
                var btn = ButtonOf(names[i],()=>{tile.Size=size; Save();RenderContent(false);},primary:tile.Size==size);
                btn.Padding=new(0); btn.HorizontalAlignment=Stretch;
                sizeRow.ColumnDefinitions.Add(new()); Grid.SetColumn(btn,i); sizeRow.Children.Add(btn);
            }
            Panel.Children.Add(sizeRow);
            Panel.Children.Add(Text("磁贴颜色",14,false,Muted));
            var palette = new Grid {ColumnSpacing=3};
            for (int i=0;i<6;i++)
            {
                var index=i;
                var color=ButtonOf(i==tile.Color ? Glyph("\uE73E",14,White) : "",()=>{tile.Color=index;Save();RenderContent(false);},
                    new[]{"蓝色","粉色","黄色","绿色","紫色","靛蓝"}[i]);
                color.Background=Ink(TileColor(index)); color.CornerRadius=new(18); color.Padding=new(0);
                color.Height=27; color.MinHeight=27; color.Width=27;
                palette.ColumnDefinitions.Add(new()); Grid.SetColumn(color,i); palette.Children.Add(color);
            }
            Panel.Children.Add(palette);
            Panel.Children.Add(Switch("显示应用名称",tile.Label,value=>{tile.Label=value;Save();RenderContent(false);}));
            int pos=visible.IndexOf(tile);
            void Move(int delta)
            {
                if (Space.MoveVisible(tile.Key,visible[pos+delta].Key,visible)) { Save(); RenderContent(false); }
            }
            var left=IconButton("\uE72B","前移",()=>Move(-1));
            var right=IconButton("\uE72A","后移",()=>Move(1));
            left.IsEnabled=pos>0; right.IsEnabled=pos<visible.Count-1;
            Panel.Children.Add(Pair(Text("磁贴位置"),Row(left,right)));
            Panel.Children.Add(Rule());
            Panel.Children.Add(ButtonOf("从布局移除",()=>{Space.Tiles.Remove(tile);Save();RenderContent(false);}));
            return;
        }
        var group = Text(State.Group(app),14,false,Muted);
        group.TextAlignment=TextAlignment.Center;
        Panel.Children.Add(group);
        var open=ButtonOf(Row(Glyph("\uE8A7",16),Text("打开应用")),()=>Launch(app),primary:true);
        open.HorizontalAlignment=Stretch; open.Margin=new(0,6,0,2); open.Height=42; open.CornerRadius=new(14);
        Panel.Children.Add(open); Panel.Children.Add(Rule());
        Panel.Children.Add(Text("安装位置",14,false,Muted));
        if (app.Target != null && Path.GetDirectoryName(app.Target) is string directory)
        {
            Panel.Children.Add(Pair(Text(directory,14),IconButton("\uE8C8","复制目录",()=>Copy(directory))));
            Panel.Children.Add(ButtonOf(Row(Glyph("\uE8B7",17,Blue),Text("在文件夹中显示",14)),()=>
            {
                if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("原目录已不存在。");
                Process.Start(new ProcessStartInfo(directory){ UseShellExecute=true });
            },flat:true));
        }
        else Panel.Children.Add(Text("由 Windows 管理，未提供路径",14,false,Muted));
        Panel.Children.Add(Text("所属分组",14,false,Muted));
        Panel.Children.Add(Choice(State.Groups.Append("未分组"),State.Group(app),value=>
        {
            State.Assignments[app.Key]=value;
            Save();RenderContent(false);
        },"所属分组"));
        Panel.Children.Add(Rule());
        if(app.Product is { } product)
            Panel.Children.Add(ButtonOf(Row(Glyph("\uE774",16,Blue),Text("访问官网")),()=>ShellLibrary.OpenSite(product.Site),product.Site.Host,flat:true));
        Panel.Children.Add(ButtonOf(Row(Glyph("\uE840",16,Blue),Text("固定到磁贴")),()=>_ = PinToSpace(app),flat:true));
        if (app.Manual) Panel.Children.Add(ButtonOf("从应用库移除",()=>
        {
            State.Shortcuts.Remove(app.Key);
            Save(); _ = Scan(); Notify("已移除快捷入口，原文件未改动。");
        },flat:true));
    }

    static string TileColor(int index) => new[]{"359BFA","F57AA4","F7BF3E","40C77B","9E7DF6","688FEA"}[index%6];
    void RenderTiles(List<Entry> items)
    {
        var workspaces = new StackPanel {Orientation=Orientation.Horizontal,Spacing=4};
        foreach (var w in State.Spaces)
        {
            var tab=ButtonOf(w.Name,()=>{State.SpaceIndex=State.Spaces.IndexOf(w);Save();RenderContent(true);});
            if (Space==w) {tab.Foreground=Blue;tab.Background=Surface;}
            else {tab.Background=Clear;tab.BorderBrush=Clear;}
            tab.ContextFlyout = SpaceMenu(w);
            workspaces.Children.Add(tab);
            if (w == Space) tab.Loaded += (_, _) => tab.StartBringIntoView();
        }
        var manage = IconButton("\uE712","管理工作空间",() => { });
        manage.Flyout = SpaceMenu(Space);
        var create = IconButton("\uE710","新建工作空间",()=>_ = NewGroup(true));
        var tabs = new ScrollViewer { Content=workspaces, HorizontalScrollMode=ScrollMode.Enabled,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, VerticalScrollMode=ScrollMode.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled };
        Bar.Children.Add(Pair(tabs,Row(create,manage,ButtonOf(editing?"完成布局":"编辑布局",()=>{
            editing=!editing;details=true; Render();
        },primary:editing))));
        var entries=items.ToDictionary(a=>a.Key);
        var tiles=Space.Tiles.Where(t=>entries.ContainsKey(t.Key)).ToList();
        if (tiles.Count == 0)
        {
            Page.Children.Add(Text("这里还没有匹配的磁贴",19,true));
            Page.Children.Add(Text("切换到图标视图，右键单击应用即可固定到工作空间。",14,false,Muted));
            Page.Children.Add(ButtonOf("选择应用",()=>{State.View=0; Save(); Navigate("我的应用");}));
            if (Query.Length > 0) Page.Children.Add(ButtonOf("去找软件",()=>Navigate("找软件")));
            Foot.Text=""; return;
        }
        if (!tiles.Any(t=>t.Key==model.Selected?.Key)) model.Selected=entries[tiles[0].Key];
        int columns=LibraryWidth<480 ? 4 : 8;
        var unit=Math.Floor((LibraryWidth-(columns-1)*8)/columns);
        var cells=TileGrid.Pack(tiles.Select(t=>t.Size),columns).ToArray();
        var grid=new Grid{ColumnSpacing=8,RowSpacing=8,HorizontalAlignment=Left};
        for(int i=0;i<columns;i++) grid.ColumnDefinitions.Add(new(){Width=new GridLength(unit)});
        for(int i=0;i<cells.Max(c=>c.Y+c.Height);i++) grid.RowDefinitions.Add(new(){Height=new GridLength(unit)});
        var buttons = new List<Button>();
        for(int i=0;i<tiles.Count;i++)
        {
            var tile=tiles[i]; var app=entries[tile.Key];
            var cell=cells[i];
            var content=new StackPanel{Spacing=5,VerticalAlignment=VerticalAlignment.Center};
            var pixels = cell.Height*unit;
            content.Children.Add(AppIcon(app, Math.Clamp(pixels*(tile.Label ? .48 : .58),24,90)));
            if(tile.Label && pixels>65)
            {
                var label=Text(app.ShortName,cell.Width==1?11:14,true);
                label.TextAlignment=TextAlignment.Center; label.MaxLines=1; label.TextTrimming=TextTrimming.CharacterEllipsis;
                content.Children.Add(label);
            }
            var b=ButtonOf(content,()=>{if(editing){model.Selected=app;RenderContent(false);}else Launch(app);},app.Name);
            b.Padding=new(3);b.HorizontalContentAlignment=Stretch;
            b.HorizontalAlignment=Stretch;b.VerticalAlignment=VerticalAlignment.Stretch;
            b.CornerRadius=new(Math.Min(18,unit/4)); b.BorderThickness=new(2);
            b.BorderBrush=app==model.Selected?Blue:Clear;
            b.Background=Ink(TileColor(tile.Color),Dark?(byte)58:(byte)42);
            if (!editing) BindAppMenu(b,app);
            buttons.Add(b);
            Grid.SetColumn(b,cell.X);Grid.SetRow(b,cell.Y);
            Grid.SetColumnSpan(b,cell.Width);Grid.SetRowSpan(b,cell.Height);
            grid.Children.Add(b);
        }
        if (editing) EnableReorder(grid, buttons, tiles, entries);
        Page.Children.Add(grid);
        RenderInspector(model.Selected!,tiles.First(t=>t.Key==model.Selected!.Key),tiles);
        Foot.Text=editing?"拖动磁贴调整位置，选择磁贴编辑外观":"单击磁贴打开应用";
    }

    // A single capture layer avoids Button press handling and keeps the drag inside this grid.
    void EnableReorder(Grid grid, List<Button> buttons, List<Tile> tiles, Dictionary<string,Entry> entries)
    {
        var layer = new Border { Background = Clear, ManipulationMode = ManipulationModes.None };
        Grid.SetColumnSpan(layer, grid.ColumnDefinitions.Count);
        Grid.SetRowSpan(layer, grid.RowDefinitions.Count);
        grid.Children.Add(layer);
        uint? pointer = null;
        int source = -1, target = -1;
        string hint = "";
        int Hit(PointerRoutedEventArgs args) => buttons.FindIndex(button =>
        {
            var point = args.GetCurrentPoint(button).Position;
            return point.X >= 0 && point.Y >= 0 && point.X < button.ActualWidth && point.Y < button.ActualHeight;
        });
        void Reset()
        {
            if (pointer == null) return;
            pointer = null;
            buttons[source].Opacity = 1;
            if (target >= 0) buttons[target].BorderBrush = entries[tiles[target].Key] == model.Selected ? Blue : Clear;
            Foot.Text = hint;
            source = target = -1;
        }
        layer.PointerPressed += (_, e) =>
        {
            if (pointer != null || !e.GetCurrentPoint(layer).Properties.IsLeftButtonPressed) return;
            int index = Hit(e);
            if (index < 0 || !layer.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            source = index;
            hint = Foot.Text;
            buttons[source].Opacity = .55;
            e.Handled = true;
        };
        layer.PointerMoved += (_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            int index = Hit(e);
            if (index == target) return;
            if (target >= 0) buttons[target].BorderBrush = entries[tiles[target].Key] == model.Selected ? Blue : Clear;
            target = index;
            if (target >= 0) buttons[target].BorderBrush = Blue;
            Foot.Text = target >= 0 && target != source
                ? $"松开移到「{entries[tiles[target].Key].ShortName}」的位置" : hint;
            e.Handled = true;
        };
        layer.PointerReleased += (_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            int from = source, to = Hit(e);
            Reset();
            layer.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            if (to < 0) return;
            var moved = tiles[from];
            model.Selected = entries[moved.Key];
            if (Space.MoveVisible(moved.Key, tiles[to].Key, tiles)) Save();
            RenderContent(false);
        };
        layer.PointerCanceled += (_, e) => { if (pointer == e.Pointer.PointerId) Reset(); };
        layer.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer.PointerId) Reset(); };
    }

    async Task PinToSpace(Entry entry)
    {
        if (State.Spaces.Count==0) return;
        var list = new ComboBox { ItemsSource = State.Spaces.Select(s=>s.Name).ToArray(), SelectedIndex=State.SpaceIndex,HorizontalAlignment=Stretch };
        if (!await Confirm("固定到磁贴",list,"固定")) return;
        State.SpaceIndex=list.SelectedIndex;
        Space.Pin(entry.Key); State.View=2;
        Save(); Navigate("我的应用");
    }

    async Task AddApp()
    {
        try
        {
            var picker=new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if(file==null) return;
            if (!State.Shortcuts.Contains(file.Path,StringComparer.OrdinalIgnoreCase)) State.Shortcuts.Add(file.Path);
            State.View=0; Save(); Navigate("我的应用"); await Scan();
            model.Selected=model.Apps.Find(a=>a.Key.Equals(file.Path,StringComparison.OrdinalIgnoreCase));
            Search.Text=Path.GetFileNameWithoutExtension(file.Path);
        }
        catch (Exception ex) {Notify(ex.Message,true);}
    }
}
