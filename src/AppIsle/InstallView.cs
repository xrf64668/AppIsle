using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static Microsoft.UI.Xaml.HorizontalAlignment;

namespace AppIsle;

public sealed partial class MainWindow
{
    int installTab;
    Guid? selectedRecord;
    InstallStatus? recordFilter;

    void PlanFor(Product product,int tab=0)
    {
        plan=WithPackageCategory(product);
        installTab=tab;
        Navigate("安装管理");
    }

    void ChangeInstallTab(int value)
    {
        installTab=value;
        RenderContent(true);
    }

    void RenderInstall()
    {
        var tabs=Tabs(["安装计划","目录规则","安装记录","下载中心"],installTab,ChangeInstallTab);
        var action=installTab==2
            ? IconButton("\uE72C","刷新应用库并核对记录",()=>_ = Scan())
            : IconButton("\uE721","去找软件",()=>Navigate("找软件"));
        Bar.Children.Add(Pair(tabs,action));
        if(installTab==2) { RenderRecords(); return; }
        if(installTab==DownloadsTab) { RenderDownloads(); return; }
        var path=InstallPaths.Resolve(State,plan);
        if(installTab==0)RenderPlan(path); else RenderRules();
        ProductHeading(plan);
        SourceCard(plan);
        var local=OnDevice(plan).FirstOrDefault();
        if(local!=null)
        {
            Panel.Children.Add(Text("本机已有"+(local.Version==null?"":"  ·  "+local.Version),14,true));
            if(local.Install?.Location is { } actual)
            {
                Panel.Children.Add(Text(actual,13,false,Muted));
                if(path.Path!=null && !string.Equals(path.Path,actual,StringComparison.OrdinalIgnoreCase))
                    Panel.Children.Add(Text("现有安装位置与建议路径不同。修改规则不会迁移已安装的软件。",13,false,Muted));
            }
        }
        if(installTab==1)
        {
            Panel.Children.Add(Text("当前软件预览",13,false,Muted));
            Panel.Children.Add(Text(path.Path??path.Error!,14,true));
            if(path.Path!=null) Panel.Children.Add(Tag(path.Rule,true));
            DetailAction("\uE896","返回安装计划",()=>ChangeInstallTab(0));
        }
        else
        {
            Panel.Children.Add(Rule());
            if(InstallerCatalog.Native(plan.Folder) is { } supported)
            {
                Panel.Children.Add(Text("智能安装助手",15,true));
                var payload=supported.For(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture)!;
                Panel.Children.Add(Text("安装包来源  ·  "+new Uri(payload.Url).IdnHost,13,false,Muted));
                DetailAction("\uE8C8","复制下载链接",()=>Copy(payload.Url),payload.Url);
                Panel.Children.Add(Text("确认后下载指定版本，核对 SHA-256，通过安装器参数锁定主程序目录。",13,false,Muted));
                if(plan.Folder=="Git")Panel.Children.Add(Text("使用 Git Bash，不要求安装器修改 PATH。",13,false,Muted));
                Panel.Children.Add(Text(supported.Scope+"。配置、缓存与系统组件可能存放在其他位置。",13,false,Muted));
                Panel.Children.Add(Text("若位置不同，归屿会保留实际路径并提醒你，不自动搬动文件。",13,false,Muted));
            }
            else if(sources.TryGetValue(plan.Folder,out var package) && package.CanInstall)
            {
                Panel.Children.Add(Text(package.InstallAction,15,true));
                Panel.Children.Add(Text(package.InstallHint+" 由 WinGet 传入路径，完成后核对实际位置。",13,false,Muted));
            }
            else if(!sources.ContainsKey(plan.Folder))
            {
                Panel.Children.Add(Text("检查安装方式",15,true));
                Panel.Children.Add(Text("查询发布者的安装包后，可查看是否支持指定目录。查询不会下载或安装软件。",13,false,Muted));
            }
            else
            {
                Panel.Children.Add(Text("手动安装",15,true));
                Panel.Children.Add(Text(sources[plan.Folder].InstallHint,13,false,Muted));
                Panel.Children.Add(Text("安装后按 F5 核对。未登记的软件可以手动确认位置。",13,false,Muted));
            }
        }
        DetailAction("\uE8A7","单独打开官网",()=>OpenProduct(plan));
    }

    void PlanSection(string name)
    {
        var heading=Text(name,17,true);
        heading.Margin=new(3,12,0,1);Page.Children.Add(heading);
    }

    void RenderPlan(InstallPath path)
    {
        PlanSection("选择软件");
        var labels=Catalog.All.ToDictionary(p=>p.Name,p=>p);
        string current=plan.Name;
        if(Catalog.ById(plan.Folder)==null)
        {
            current=plan.Name+"  ·  "+plan.Folder.Replace("WinGet.","",StringComparison.Ordinal);
            labels[current]=plan;
        }
        var productBox=Choice(labels.Keys.Order(StringComparer.CurrentCultureIgnoreCase),
            current,name=>{plan=labels[name];RenderContent(false);},"计划安装的软件");
        var chooser=ButtonOf("去找软件",()=>Navigate("找软件"),flat:true);chooser.Foreground=Blue;
        Page.Children.Add(Pair(productBox,chooser));
        if(Catalog.ById(plan.Folder)==null)
        {
            const string fallback="使用默认目录";
            var category=Choice(Catalog.Categories.Prepend(fallback),plan.Group=="其他"?fallback:plan.Group,name=>
            {
                var key=plan.Folder;
                var previous=State.PackageCategories.GetValueOrDefault(key);
                if(name==fallback)State.PackageCategories.Remove(key);
                else State.PackageCategories[key]=name;
                if(!Save())
                {
                    if(previous==null)State.PackageCategories.Remove(key);else State.PackageCategories[key]=previous;
                }
                plan=WithPackageCategory(plan);
                RenderContent(false);
            },"选择软件分类");
            category.IsEnabled=!SetupBusy && !readOnly;
            Page.Children.Add(Leading(Text("安装分类",14,false,Muted),category));
        }
        PlanSection("建议安装位置");
        var preview=new StackPanel{Spacing=11};
        var heading=Row(Glyph("\uE8B7",18,Blue),Text(path.Path==null?"安装目录":path.Rule,14,true));
        var edit=ButtonOf("单独设置",()=>_ = EditRule(plan),flat:true);edit.Foreground=Blue;
        if(LibraryWidth<405){preview.Children.Add(heading);preview.Children.Add(edit);}
        else preview.Children.Add(Pair(heading,edit));
        bool unset=path.Root.Length==0;
        var value=Text(path.Path??(unset?"尚未设置目录，使用安装向导的默认位置。":path.Error!),15,path.Path!=null);
        value.IsTextSelectionEnabled=true;
        preview.Children.Add(value);
        if(path.Path!=null)
        {
            var copy=ButtonOf(Row(Glyph("\uE8C8",15,Blue),Text("复制路径",14)),()=>Copy(path.Path));
            AutomationProperties.SetName(copy,"复制建议路径");
            preview.Children.Add(copy);
            if(Directory.Exists(path.Path))
                preview.Children.Add(Text("目标目录已存在，请检查内容并在安装向导中核对，避免重复创建同名子目录。",13,false,Muted));
        }
        else if(unset) preview.Children.Add(ButtonOf("设置默认目录",()=>_ = EditRule()));
        else preview.Children.Add(Text("原规则指向 "+path.Root+"，不会自动改用其他磁盘。",13,false,Muted));
        Page.Children.Add(new Border{Background=Surface,Child=preview,Padding=new(16),CornerRadius=new(15)});
        var manage=ButtonOf("管理全部目录规则",()=>ChangeInstallTab(1),flat:true);
        manage.Foreground=Blue;Page.Children.Add(manage);
        var pending=State.InstallHistory.FirstOrDefault(r=>r.ProductId==plan.Folder && r.Status==InstallStatus.Pending);
        SmartSection(path,pending);
        if(pending!=null)
        {
            PlanSection("已有待核对计划");
            Page.Children.Add(Text(pending.PlannedPath??pending.Rule,14,false,Muted));
            Page.Children.Add(PrimaryAction("查看待核对记录",()=>ShowRecord(pending),"\uE81C"));
            Page.Children.Add(Text("如需改用新路径，请先取消原计划再创建。",13,false,Muted));
        }
        else
        {
            PlanSection(SupportsSmart(plan)?"其他安装方式":"手动安装");
            Page.Children.Add(Text("保存时记录当前版本和建议路径。打开官网后仍需自行下载和安装。",14,false,Muted));
            var both=ButtonOf("保存并去官网",()=>_ = StartPlan(true),primary:!SupportsSmart(plan) && sources.ContainsKey(plan.Folder));
            var save=ButtonOf("只保存计划",()=>_ = StartPlan(false));
            both.IsEnabled=save.IsEnabled=inventoryReady && !SetupBusy && transfer==null && (unset || path.Path!=null);
            if(LibraryWidth>415) Page.Children.Add(Row(both,save));
            else {Page.Children.Add(both);Page.Children.Add(save);}
        }
        Foot.Text=runningJob!=null?runningJob.Name+" · "+StatusName(runningJob.Status):
            "可拖入本地安装包识别格式  ·  安装前需单独确认";
    }

    void RenderRules()
    {
        PlanSection("默认目录");
        Page.Children.Add(Text("优先使用软件专属设置，其次使用分类目录，最后使用默认目录。",14,false,Muted));
        RuleRow("所有软件",State.InstallRoot,()=>_ = EditRule(),"\uE8B7");
        PlanSection("分类目录");
        foreach(var category in Catalog.Categories.OrderByDescending(c=>c==plan.Category))
        {
            var root=State.CategoryRoots.GetValueOrDefault(category);
            RuleRow(category,root??"沿用默认目录",()=>_ = EditRule(category:category),
                category==plan.Category?"\uE73E":"\uE8D5");
        }
        PlanSection("软件专属设置");
        var add=ButtonOf(Row(Glyph("\uE710",15,Blue),Text("选择软件并添加规则",14)),()=>_ = AddRule(),flat:true);
        AutomationProperties.SetName(add,"选择软件并添加规则");
        Page.Children.Add(add);
        foreach(var item in Catalog.All.Concat(sources.Values.Select(OnlineInstall.ProductFor).Select(WithPackageCategory))
            .DistinctBy(p=>p.Folder).Where(p=>State.ProductRules.ContainsKey(p.Folder)))
        {
            var path=InstallPaths.Resolve(State,item);
            RuleRow(item.Name,path.Path??path.Error!,()=>_ = EditRule(item),"\uECAA");
        }
        foreach(var key in State.ProductRules.Keys.Where(k=>k.StartsWith("WinGet.") && !sources.ContainsKey(k)))
        {
            var id=key["WinGet.".Length..];
            if(OnlineCatalog.IsId(id))RuleRow(id,"重新查询后编辑目录",()=>_ = FindPackage(id,id),"\uE774");
        }
        Foot.Text="规则只影响新计划，已保存的记录和现有文件保持原样";
    }

    void RuleRow(string name,string? value,Action edit,string glyph)
    {
        var lines=new StackPanel{Spacing=5};
        lines.Children.Add(Text(name,14,true));
        lines.Children.Add(TrimLine(Text(string.IsNullOrEmpty(value)?"尚未设置":value,13,false,Muted),2));
        var button=ButtonOf(Pair(Leading(Glyph(glyph,17,Blue),lines),Glyph("\uE76C",13,Muted)),edit,
            "编辑"+name+"目录规则",flat:true);
        button.Background=Surface;button.CornerRadius=new(13);
        button.HorizontalAlignment=button.HorizontalContentAlignment=Stretch;
        button.Padding=new(15,11,15,11);Page.Children.Add(button);
        ToolTipService.SetToolTip(button,string.IsNullOrEmpty(value)?"设置目录":value);
    }

    async Task AddRule()
    {
        var choices=new ComboBox { ItemsSource=Catalog.All.Select(p=>p.Name).Order().ToList(),
            SelectedItem=plan.Name,HorizontalAlignment=Stretch };
        AutomationProperties.SetName(choices,"软件名称");
        if(!await Confirm("选择软件",choices,"下一步") || choices.SelectedItem is not string name)return;
        plan=Catalog.All.Single(p=>p.Name==name);
        RenderContent(false);
        await EditRule(plan);
    }

    async Task BrowseInto(TextBox input)
    {
        try
        {
            var picker=new FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            if(await picker.PickSingleFolderAsync() is { } folder)input.Text=folder.Path;
        }
        catch(Exception) { Notify("无法打开目录选择器，也可以粘贴本机目录。",true); }
    }

    async Task EditRule(Product? product=null,string? category=null)
    {
        if(SetupBusy){Notify("任务进行中，完成后可调整目录规则。");return;}
        var current=State;
        var oldProduct=product==null?null:State.ProductRules.GetValueOrDefault(product.Folder);
        var previous=product!=null ? oldProduct?.Root :
            category==null ? State.InstallRoot : State.CategoryRoots.GetValueOrDefault(category);
        var title=product?.Name??category??"默认";
        var body=new StackPanel{Spacing=11};
        var root=new TextBox { Text=previous??"",PlaceholderText=product==null?"选择或粘贴已有文件夹":"留空以沿用分类或默认目录" };
        AutomationProperties.SetName(root,"安装根目录");
        body.Children.Add(Text("安装根目录",14,true));
        body.Children.Add(Pair(root,ButtonOf("浏览…",()=>_ = BrowseInto(root))));
        var leaf=new TextBox{ Header="子文件夹名",Text=oldProduct?.DirectoryName??product?.DirectoryName??"",MaxLength=255 };
        if(product!=null)body.Children.Add(leaf);
        body.Children.Add(Text(product==null?"每款软件会在此目录下规划独立的子文件夹。":
            "只修改子文件夹名时，根目录会沿用上级规则。",13,false,Muted));
        var sample=product??(category==null || category==plan.Category?plan:Catalog.All.First(p=>p.Category==category));
        var preview=Text("",14,true);
        body.Children.Add(Text(sample.Name+" 的路径预览",13,false,Muted));
        body.Children.Add(preview);
        bool existing=oldProduct!=null || !string.IsNullOrEmpty(previous);
        var dialog=new ContentDialog{Title=title+"目录规则",Content=body,XamlRoot=Root.XamlRoot,
            RequestedTheme=Root.RequestedTheme,PrimaryButtonText="保存",CloseButtonText="取消",
            SecondaryButtonText=existing?(product==null && category==null?"清除默认目录":"移除规则"):""};
        var error=Text("",13,false,Ink(Dark?"FFB879":"B85410"));
        body.Children.Add(error);
        string? ValidRoot() => string.IsNullOrWhiteSpace(root.Text) && product!=null ? null : InstallPaths.ValidateRoot(root.Text);
        string Inherit() => State.CategoryRoots.GetValueOrDefault(sample.Category,State.InstallRoot);
        string? validated=null;
        void PreviewPath()
        {
            error.Text="";
            string parent=product!=null && string.IsNullOrWhiteSpace(root.Text)?Inherit():root.Text.Trim();
            preview.Text=parent.Length==0?"请选择根目录":parent.TrimEnd('\\','/')+Path.DirectorySeparatorChar+
                (product==null?sample.DirectoryName:leaf.Text);
            dialog.IsPrimaryButtonEnabled=parent.Length>0 && (product==null || !string.IsNullOrWhiteSpace(leaf.Text));
        }
        root.TextChanged+=(_,_)=>PreviewPath();
        leaf.TextChanged+=(_,_)=>PreviewPath();
        dialog.PrimaryButtonClick+=(_,args)=>
        {
            try
            {
                validated=ValidRoot();
                InstallPaths.Target(validated??Inherit(),product==null?sample.DirectoryName:leaf.Text);
            }
            catch(Exception ex) { args.Cancel=true;error.Text=ex.Message; }
        };
        PreviewPath();
        ContentDialogResult result;
        try { result=await dialog.ShowAsync(); }
        catch(System.Runtime.InteropServices.COMException) {return;}
        if(result==ContentDialogResult.None || current!=State)return;
        bool remove=result==ContentDialogResult.Secondary;
        if(product!=null)
        {
            if(remove)State.ProductRules.Remove(product.Folder);
            else State.ProductRules[product.Folder]=new(validated,leaf.Text);
        }
        else if(category!=null)
        {
            if(remove)State.CategoryRoots.Remove(category);
            else State.CategoryRoots[category]=validated!;
        }
        else State.InstallRoot=remove?"":validated!;
        if(Save())Notify(remove?"已移除目录设置，原有文件保持不变。":"已保存目录规则");
        else if(product!=null)
        {
            if(oldProduct==null)State.ProductRules.Remove(product.Folder);else State.ProductRules[product.Folder]=oldProduct;
        }
        else if(category!=null)
        {
            if(previous==null)State.CategoryRoots.Remove(category);else State.CategoryRoots[category]=previous;
        }
        else State.InstallRoot=previous??"";
        RenderContent(false);
    }
}
