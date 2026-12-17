using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace AppIsle;

public sealed partial class MainWindow
{
    async Task<string?> AskName(bool workspace, string? original = null)
    {
        var input = new TextBox { MaxLength = 12, Text = original ?? "",
            PlaceholderText = workspace ? "例如  视频剪辑" : "例如  摄影工具" };
        var kind = workspace ? "工作空间" : "分组";
        AutomationProperties.SetName(input, kind + "名称");
        var reserved = State.Groups.Concat(State.Spaces.Select(w => w.Name))
            .Where(name => name != original)
            .Concat(Destinations.Select(d => d.Name)).Concat(["未分组", "设置", "软件更新"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = (original == null ? "新建" : "重命名") + kind,
            Content = input, PrimaryButtonText = original == null ? "创建" : "保存",
            IsPrimaryButtonEnabled = false, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary
        };
        input.TextChanged += (_, _) =>
        {
            var name = input.Text.Trim();
            var duplicate = reserved.Contains(name);
            input.Header = duplicate ? "名称已被使用，请换一个名称" : null;
            dialog.IsPrimaryButtonEnabled = !duplicate && name.Length > 0 && name != original;
        };
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Text.Trim() : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    async Task NewGroup(bool workspace)
    {
        if (await AskName(workspace) is not string name) return;
        if (workspace)
        {
            State.Spaces.Add(new Workspace { Name = name });
            State.SpaceIndex = State.Spaces.Count - 1;
        }
        else State.Groups.Add(name);
        Save();
        if (workspace) Render(); else Navigate(name);
    }

    static MenuFlyoutItem MenuAction(string title, Action action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = title, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    MenuFlyout GroupMenu(string group)
    {
        int index = State.Groups.IndexOf(group);
        var menu = new MenuFlyout();
        menu.Items.Add(MenuAction("重命名分组", () => _ = EditGroup(group, false)));
        var colors = new MenuFlyoutSubItem { Text = "分组颜色" };
        string[] labels = ["橙色", "紫色", "粉色", "绿色", "蓝色", "青色"];
        for (int i = 0; i < Tints.Length; i++)
        {
            int tint = i;
            var choice = MenuAction(labels[i] + (State.GroupColor(group) == i ? "  ✓" : ""), () =>
            {
                State.GroupColors[group] = tint;
                Save(); Render();
            });
            choice.Icon = new FontIcon { Glyph = "\uE8D5", Foreground = Ink(Tints[i]) };
            colors.Items.Add(choice);
        }
        menu.Items.Add(colors);
        void Move(int delta)
        {
            if (State.MoveGroup(group, delta)) { Save(); Render(); }
        }
        menu.Items.Add(MenuAction("上移", () => Move(-1), index > 0));
        menu.Items.Add(MenuAction("下移", () => Move(1), index < State.Groups.Count - 1));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuAction("删除分组", () => _ = EditGroup(group, true)));
        return menu;
    }

    async Task EditGroup(string group, bool delete)
    {
        string? name = null;
        if (delete)
        {
            int count = model.Apps.Count(app => State.Group(app) == group);
            if (!await Confirm($"删除「{group}」？",
                $"分组内的 {count} 个应用将回到「未分组」。原文件、快捷方式和磁贴都会保留。", "删除分组")) return;
        }
        else if ((name = await AskName(false, group)) == null) return;
        if (!State.ChangeGroup(group, name)) return;
        for (int i = 0; i < history.Count; i++)
            if (history[i].Name == group) history[i] = (name ?? "未分组", history[i].Query, history[i].Filters);
        if (CurrentPage == group) model.PageName = name ?? "未分组";
        Save(); Render();
    }

    MenuFlyout SpaceMenu(Workspace space)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuAction("重命名工作空间", async () =>
        {
            if (await AskName(true, space.Name) is not string name) return;
            space.Name = name;
            Save(); RenderContent(false);
        }));
        var missing=space.Tiles.Where(t=>!model.Apps.Any(a=>a.Key==t.Key && a.CanOpen)).ToArray();
        if(inventoryReady && missing.Length>0)menu.Items.Add(MenuAction($"移除不可用磁贴 ({missing.Length})…",async ()=>
        {
            var summary=new StackPanel{Spacing=12};
            summary.Children.Add(Text("以下入口可能已卸载，也可能只是磁盘暂时离线。仅移除当前工作空间中的磁贴。",14));
            summary.Children.Add(new ScrollViewer{MaxHeight=220,Content=Text(string.Join("\n",missing.Select(t=>t.Key)),13,false,Muted)});
            if(!await Confirm("移除不可用磁贴？",summary,"移除磁贴"))return;
            var previous=space.Tiles.ToList();
            space.Tiles.RemoveAll(t=>missing.Contains(t) && !model.Apps.Any(a=>a.Key==t.Key && a.CanOpen));
            if(!Save())space.Tiles=previous;
            RenderContent(true);
        }));
        menu.Items.Add(MenuAction("清空磁贴…",async ()=>
        {
            if(!await Confirm($"清空「{space.Name}」？","仅移除这个工作空间的磁贴，保留应用、快捷方式和其他布局。","清空磁贴"))return;
            var previous=space.Tiles;
            space.Tiles=[];
            if(!Save())space.Tiles=previous;
            editing=false;
            RenderContent(true);
        },space.Tiles.Count>0));
        menu.Items.Add(MenuAction("删除工作空间", async () =>
        {
            if (!await Confirm($"删除「{space.Name}」？",
                $"将移除此工作空间的 {space.Tiles.Count} 个磁贴。应用、分组和其他工作空间都会保留。", "删除工作空间")) return;
            if (State.RemoveSpace(space)) { Save(); RenderContent(true); }
        }, State.Spaces.Count > 1));
        return menu;
    }
}
