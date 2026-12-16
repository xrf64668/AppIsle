using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        var items = libraryQuery.Apply(model.Apps,State,Filter,Query,DateTimeOffset.Now);
        if (State.View == 2 && State.Spaces.Count > 0)
        {
            RenderTiles(items.Where(a=>a.CanOpen).ToList());
            return;
        }
        if (model.Selected == null || !items.Contains(model.Selected)) model.Selected = items.FirstOrDefault();
        var common = Query.Length == 0 && Filter == null && libraryQuery == new LibraryQuery()
            ? State.Frequent(items).ToList() : [];
        var others = items.Except(common).ToList();
        visibleRows = [.. common, .. others];
        selection.Keys.IntersectWith(visibleRows.Select(a => a.Key));
        LibraryToolbar();
        if (items.Count == 0)
        {
            var empty = new StackPanel { Spacing=13, HorizontalAlignment=Center, Margin=new(0,54,0,0) };
            bool filtered = libraryQuery != new LibraryQuery() || Query.Length > 0;
            empty.Children.Add(Glyph(filtered ? "\uE721" : "\uE8B7",36,Muted));
            var title = Text(model.Apps.Count==0 ? "正在读取应用…" : filtered ? "没有匹配的应用" : "还没有应用",19,true);
            title.HorizontalAlignment=Center;
            empty.Children.Add(title);
            if (filtered)
            {
                var reset=ButtonOf("清除搜索与筛选",()=>{Search.Text="";SetQuery(new());});
                reset.HorizontalAlignment=Center;
                empty.Children.Add(reset);
            }
            else if (IsGroup) empty.Children.Add(Text("在「我的应用」中选择应用，移入这个分组。",14,false,Muted));
            if (Query.Length>0 || !IsGroup)
            {
                var find=ButtonOf("去找软件",()=>Navigate("找软件"),flat:true);
                find.HorizontalAlignment=Center; find.Foreground=Blue; empty.Children.Add(find);
            }
            Page.Children.Add(empty);
        }
        else
        {
            if(common.Count>0) { Section("常用",common); Page.Children.Add(Rule()); }
            if(others.Count>0) Section(Query.Length>0 ? "搜索结果" : common.Count>0 ? "其他应用" :
                libraryQuery.Scope switch { AppScope.Installed=>"已安装软件", AppScope.Launchable=>"可启动应用", _=>"所有应用" },others);
        }
        RefreshSelection();
    }

    void Section(string label, List<Entry> entries)
    {
        var header=Row(Text(label,17,true), Text(entries.Count.ToString(),14,false,Muted));
        header.Margin=new(3,5,0,0);
        Page.Children.Add(header);
        var grid = new Grid { RowSpacing = 8, ColumnSpacing = 5 };
        var count = State.View == 1 ? 1 : Math.Clamp((int)(LibraryWidth/110),2,8);
        for(int i=0;i<count;i++) grid.ColumnDefinitions.Add(new());
        for(int i=0;i<entries.Count;i++)
        {
            if (i%count == 0) grid.RowDefinitions.Add(new(){Height = GridLength.Auto});
            var app = entries[i];
            var name = Text(State.View == 1 ? app.Name : app.ShortName,14,State.View==1);
            name.MaxLines=2; name.TextTrimming = TextTrimming.CharacterEllipsis;
            FrameworkElement content;
            if (State.View == 1)
            {
                var meta = new StackPanel { Spacing=3, VerticalAlignment=VerticalAlignment.Center };
                meta.Children.Add(name);
                var sub = Text(RowSubtitle(app),12,false,Muted);
                sub.MaxLines=1; sub.TextTrimming=TextTrimming.CharacterEllipsis;
                meta.Children.Add(sub);
                var line = new Grid { ColumnSpacing=12 };
                line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                line.ColumnDefinitions.Add(new());
                line.Children.Add(AppIcon(app,39));
                Grid.SetColumn(meta,1); line.Children.Add(meta);
                if (LibraryWidth>390)
                {
                    line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                    var badge=Text(RowValue(app),13,false,app.Missing ? Ink("D87530") : Muted);
                    badge.MaxWidth=LibraryWidth > 520 ? 146 : 105;
                    badge.MaxLines=1; badge.TextTrimming=TextTrimming.CharacterEllipsis;
                    Grid.SetColumn(badge,2); line.Children.Add(badge);
                }
                content=line;
            }
            else
            {
                name.TextAlignment = TextAlignment.Center;
                var stack = new StackPanel { Spacing=9 };
                stack.Children.Add(AppIcon(app, Math.Clamp(LibraryWidth/count*.54,46,77)));
                stack.Children.Add(name);
                if(app.InstallOnly || app.Missing)
                {
                    var hint=Text(app.Missing ? "路径失效" : "仅安装记录",11,false,Muted);
                    hint.TextAlignment=TextAlignment.Center;
                    stack.Children.Add(hint);
                }
                content=stack;
            }
            var b=ButtonOf(content,()=>Select(app),app.Name,flat:true);
            b.HorizontalAlignment=Stretch; b.HorizontalContentAlignment=Stretch;
            b.VerticalAlignment=VerticalAlignment.Stretch;
            b.Padding = State.View==1 ? new(12,8,12,8) : new(4,14,4,12);
            b.CornerRadius = new(14);
            if (!selectMode) BindAppMenu(b,app);
            var view = WrapSelectable(app,b);
            Grid.SetColumn(view,i%count); Grid.SetRow(view,i/count); grid.Children.Add(view);
        }
        Page.Children.Add(grid);
    }

    string? lastClickKey;
    long lastClick;
    void Select(Entry entry)
    {
        if (SelectMultiple(entry)) return;
        long now = Environment.TickCount64;
        if (entry.CanOpen && model.Selected==entry && lastClickKey==entry.Key && now-lastClick < 500)
        {
            lastClickKey=null;
            Launch(entry);
            return;
        }
        (lastClickKey,lastClick)=(entry.Key,now);
        if(model.Selected==entry && details) return;
        model.Selected=entry;
        if (!details) { details=true; Render(); }
        else RefreshSelection();
    }

    void Launch(Entry app)
    {
        if (App.Smoke) throw new InvalidOperationException("Unexpected launch in test mode");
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
        // Build workspace actions only for the item whose menu is actually opened.
        menu.Opening += (_,_) =>
        {
            menu.Items.Clear();
            if (app.CanOpen)
            {
                Add("打开应用",()=>Launch(app));
                foreach(var space in State.Spaces)
                    Add("固定到「"+space.Name+"」",()=>
                    {
                        space.Pin(app.Key);
                        if (Save()) Notify($"已固定到「{space.Name}」");
                        RenderContent(false);
                    });
            }
            if (State.View!=2) Add("选择多个",()=>StartSelecting(app));
            if (app.Install?.Removable==true) Add("在 Windows 中卸载…",()=>_ = OpenRemoval(app));
        };
        b.ContextFlyout = menu;
    }

    void RenderInspector(Entry app, Tile? tile = null, List<Tile>? visible = null)
    {
        Panel.Children.Add(AppIcon(app,tile != null && editing ? 98 : 78));
        var title=Text(app.Name,20,true);
        title.TextAlignment=TextAlignment.Center; title.MaxLines=3;
        title.TextTrimming=TextTrimming.CharacterEllipsis; Panel.Children.Add(title);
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
        RenderAppDetails(app);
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
            var b=ButtonOf(content,()=>ActivateTile(app),app.Name);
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
        tileDrag = new TileDrag(this, grid, buttons, tiles, entries, unit + grid.ColumnSpacing);
        Page.Children.Add(grid);
        RenderInspector(model.Selected!,tiles.First(t=>t.Key==model.Selected!.Key),tiles);
        Foot.Text=editing?"拖动调整位置，单击编辑外观":"单击打开应用，拖动调整位置";
    }

    void ActivateTile(Entry app)
    {
        if (editing) { model.Selected = app; RenderContent(false); }
        else Launch(app);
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
