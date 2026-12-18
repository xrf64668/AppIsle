using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AppIsle;

public sealed partial class MainWindow
{
    sealed class MockInstallProbe(string root):IInstallProbe
    {
        public string Base(TraceArea area)=>root;
        public Dictionary<string,long> Registry=new(){{"",8},{"View",9}};
        public Dictionary<string,long> Keys(TraceRoot key)=>Registry;
        public long Registration(string id)=>1;
    }

    static void CheckRunningCache(string folder)
    {
        var probe=new MockInstallProbe(folder);
        string exe=Path.Combine(folder,"Canvas.exe");
        var app=new Installation("user:Canvas","Canvas","1.0","Example",Location:folder,Icon:exe);
        var entry=new Entry("Canvas","Canvas",exe){Install=app};
        var cache=Directory.CreateDirectory(Path.Combine(folder,app.Name,"Cache")).FullName;
        var file=Path.Combine(cache,"test.bin");
        bool running=true;
        CachePoll Sample(Dictionary<string,CacheReport> active)=>CacheTracking.Poll([entry],[],active,null,true,probe,default,
            (_,_)=>running?[exe]:[]);
        var first=Sample([]);
        if(first.Active.Count!=1 || first.Updates.Single().Bytes!=0)throw new InvalidOperationException("Runtime baseline");
        File.WriteAllBytes(file,[1,2,3]);
        var growth=Sample(first.Active);
        // Duplicate bases must never double count the same folder.
        if(growth.Updates.Single().Change!=3)throw new InvalidOperationException("Incorrect runtime growth");
        running=false;
        var end=Sample(growth.Active);
        if(end.Active.Count!=0 || end.Updates.Count!=1 || Sample(end.Active).Updates.Count!=0)
            throw new InvalidOperationException("Expected one exit sample");
        var report=end.Updates.Single();
        var found=new Dictionary<string,Residue>();
        RemovalScan.AddRuntime(app,null,report,found,probe);
        if(found[cache].Kind!=ResidueKind.Review || !found[cache].Evidence!.Contains("运行时记录"))
            throw new InvalidOperationException("Runtime observation must not authorize cleanup");
        found[cache]=new(cache,ResidueKind.Cache);
        RemovalScan.AddRuntime(app,null,report with {Folders=[report.Folders[0] with {Created=1}]},found,probe);
        if(found[cache].Kind!=ResidueKind.Review)throw new InvalidOperationException("Replaced cache was eligible");
        File.Delete(file);
        Directory.Delete(cache);
        Directory.Delete(Path.GetDirectoryName(cache)!);
    }

    static void CheckAppData(string folder,InstallRecord record)
    {
        var probe=new MockInstallProbe(folder);
        var user=new TraceRoot(TraceArea.UserKey,@"Example\Canvas");
        var root=new TraceRoot(TraceArea.Local,user.Name);
        var cache=Directory.CreateDirectory(Path.Combine(folder,root.Name,"Cache")).FullName;
        var appData=Path.GetDirectoryName(cache)!;
        var mock=record with {Name="Canvas",PackageId="Example.Canvas",PackageName="Canvas",
            Finished=DateTimeOffset.Now.AddDays(-1)};
        var delta=new ChangeList([],[],[new(user,"",8,true),new(user,"View",9,true)]){MissingFolders=[root]};
        var found=new Dictionary<string,Residue>();
        void ScanTest(ChangeList list,params Entry[] other)
        {
            found.Clear();
            RemovalScan.AddTracked(mock,list,other,found,null,probe);
        }
        ScanTest(delta);
        if(found[appData].Kind!=ResidueKind.Review || found[cache].Kind!=ResidueKind.Cache ||
            found.Values.Single(r=>r.Kind==ResidueKind.Settings).Path!=@"HKCU\Software\Example\Canvas")
            throw new InvalidOperationException("Later cache or new app settings not recognized");
        ScanTest(delta,new Entry("beta","Canvas Beta",null));
        if(found.Values.Any(r=>r.Kind!=ResidueKind.Review))throw new InvalidOperationException("Shared data eligible");
        var direct=new TraceRoot(TraceArea.Local,"Canvas");
        var directCache=Directory.CreateDirectory(Path.Combine(folder,direct.Name,"Cache")).FullName;
        var directChange=new ChangeList([],[],[]){MissingFolders=[direct]};
        ScanTest(directChange);
        if(found[directCache].Kind!=ResidueKind.Review)throw new InvalidOperationException("No runtime evidence for late local folder");
        var observed=new CacheReport("test","Canvas","1","Example",55,DateTimeOffset.Now,0,
            [new(direct,"Cache",Directory.GetCreationTimeUtc(directCache).Ticks,20,2)],false);
        RemovalScan.AddTracked(mock,directChange,[],found,null,probe,observed);
        if(found[directCache].Kind!=ResidueKind.Cache)throw new InvalidOperationException("Missing combined evidence");
        Directory.Delete(directCache);
        Directory.Delete(Path.GetDirectoryName(directCache)!);
        probe.Registry["View"]++;
        ScanTest(delta with {Folders=[new(root,1)],MissingFolders=[]});
        if(found.Values.Any(r=>r.Kind!=ResidueKind.Review))throw new InvalidOperationException("Recreated directory or changed registry eligible");
        Directory.Delete(cache);
        Directory.Delete(appData);
        Directory.Delete(Path.GetDirectoryName(appData)!);
    }

    async Task<UpgradeResult> SimulateUpgrade(SoftwareUpdate item,CancellationToken token)
    {
        if(!App.Smoke || !SetupBusy)throw new InvalidOperationException("Expected an isolated queue");
        await Task.Delay(50,token);
        if(item.Id=="7zip.7zip")
        {
            Navigate("我的应用");
            if(taskBanner==null)throw new InvalidOperationException("Missing update progress");
            upgradeQueue!.Cancel();
            return new(false,"测试未核对");
        }
        return new(true,"测试已核对");
    }

    // Exercise WinUI's actual form validation and commit handlers inside the isolated test window.
    Task SubmitDialog(Task operation,params string[] fields)=>ClickDialog(operation,"PrimaryButton",fields);

    async Task ClickDialog(Task operation,string button,params string[] fields)
    {
        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        {
            yield return root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var node in Walk(VisualTreeHelper.GetChild(root,i)))yield return node;
        }
        await Task.Delay(450);
        var controls=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Where(p=>p.Child!=null).SelectMany(p=>Walk(p.Child)).ToList();
        if(fields.Length>0)
        {
            var inputs=controls.OfType<TextBox>().Where(t=>t.ActualWidth>0).ToList();
            if(inputs.Count!=fields.Length)throw new InvalidOperationException($"Expected {fields.Length} dialog fields, found {inputs.Count}");
            for(int i=0;i<fields.Length;i++)inputs[i].Text=fields[i];
        }
        await Task.Delay(120);
        var save=controls.OfType<Button>().Single(b=>b.Name==button && b.IsEnabled);
        ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
        await operation.WaitAsync(TimeSpan.FromSeconds(4));
    }

    // Standalone test mode uses an isolated database and never starts an app or updater.
    async Task SmokeTest()
    {
        try
        {
            var capture = Environment.GetEnvironmentVariable("APPISLE_CAPTURE");
            async Task Capture(string name,UIElement? element=null)
            {
                await Task.Delay(350);
                if (string.IsNullOrWhiteSpace(capture)) return;
                if(CurrentPage=="安装管理" && element==null && Nav.Children[2] is Button navigation)
                {
                    navigation.Focus(FocusState.Pointer);
                    Notice.IsOpen=false;
                    await Task.Delay(150);
                }
                Directory.CreateDirectory(capture);
                var bitmap=new RenderTargetBitmap();
                await bitmap.RenderAsync(element??Root);
                var pixels=await bitmap.GetPixelsAsync();
                using var stream=new InMemoryRandomAccessStream();
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,
                    (uint)bitmap.PixelHeight,96,96,pixels.ToArray());
                await encoder.FlushAsync();
                stream.Seek(0);
                using var file=File.Create(Path.Combine(capture,name+".png"));
                await stream.AsStreamForRead().CopyToAsync(file);
            }
            await Capture("library");
            if(Environment.GetCommandLineArgs().Contains("--check-hotkey"))
                QuickHotKey.CheckWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            var beforeQuick=model.Apps;
            var samples=beforeQuick.Where(a=>a.CanOpen && a.Name is "记事本" or "计算器" or "画图" or
                "终端" or "截图工具" or "Visual Studio Code" or "Google Chrome" or "Microsoft Edge").ToList();
            if(samples.Count>=3)model.Apps=samples;
            ShowQuick();
            await Capture("quick",quick!.Content);
            if(quickItems.Count>1)
            {
                SelectQuick(-1);
                if(quickIndex!=quickItems.Count-1)throw new InvalidOperationException("Keyboard selection failed");
            }
            quickQuery!.Text="no-result-"+Guid.NewGuid();
            await Task.Delay(150);
            if(quickItems.Count!=0 || hotKey?.Registered==true)throw new InvalidOperationException("Quick filter failed");
            HideQuick();
            model.Apps=beforeQuick;
            if(quickVisible || quickQuery.Text!="")throw new InvalidOperationException("Quick dismissal failed");
            ShowQuick();
            await Task.Delay(200);
            HideQuick();
            State.View=1; Render();
            SetQuery(new(AppIsle.Core.AppScope.Installed,AppIsle.Core.AppOrder.Size));
            if(visibleRows.Any(a=>a.Install==null))throw new InvalidOperationException("Scope filter failed");
            await Capture("installed");
            SetQuery(new(AppIsle.Core.AppScope.Launchable));
            if(visibleRows.Any(a=>!a.CanOpen))throw new InvalidOperationException("Launch filter failed");
            if(visibleRows.Count>=3)
            {
                StartSelecting(visibleRows[0]);
                selection.Select(visibleRows,visibleRows[2],true,false,null);
                RefreshSelection();
                if(selection.Keys.Count!=3 || !selectMode)throw new InvalidOperationException("Selection failed");
                await Capture("selection");
            }
            SetQuery(new());
            if(selectMode || selection.Keys.Count!=0)throw new InvalidOperationException("Selection escaped filter");
            var demoApps=model.Apps;
            model.Apps=samples;
            State.View=0;model.Selected=null;details=false;Render();
            await Capture("origins");
            SetQuery(new(Origin:AppOrigin.System));
            if(visibleRows.Any(e=>State.Origin(e)!=AppOrigin.System))throw new InvalidOperationException("Origin filter failed");
            SetQuery(new());
            details=true;
            State.View=2;Render();
            if(Space.Tiles.Count!=0)throw new InvalidOperationException("Unexpected automatic pins");
            await Capture("personal-empty");
            static IEnumerable<CheckBox> FindChoices(DependencyObject node)
            {
                if(node is CheckBox box)yield return box;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var match in FindChoices(VisualTreeHelper.GetChild(node,i)))yield return match;
            }
            if(samples.Count>0)
            {
                var picker=ChooseTiles();
                await Task.Delay(500);
                var popupRoot=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
                await Capture("personal-picker",popupRoot.Child);
                foreach(var box in FindChoices(popupRoot.Child).Take(7))
                    ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)).Toggle();
                await SubmitDialog(picker);
                if(Space.Tiles.Count!=Math.Min(7,samples.Count))throw new InvalidOperationException("Tile picker selection failed");
            }
            var example=new Entry("example-removal","示例应用",null){Install=new("user:Example","示例应用")};
            var sampleFolder=Directory.CreateDirectory(Path.Combine(App.DataPath,"test-removal")).FullName;
            var cacheFolder=Directory.CreateDirectory(Path.Combine(sampleFolder,"Cache")).FullName;
            var unknownApp=new Installation("machine:Registry64:"+Guid.NewGuid(),"AppIsle Mock "+Guid.NewGuid(),Location:sampleFolder);
            var probeReview=new RemovalReview(unknownApp,["mock-key"],null,false,true);
            var probeRows=RemovalScan.Find(probeReview,[example]);
            if(!probeRows.Any(r=>r.Path==cacheFolder) || probeRows.Any(r=>r.Kind!=ResidueKind.Review))
                throw new InvalidOperationException("Unknown product cache must remain view-only");
            var sampleBinary=Path.Combine(sampleFolder,"sample.dll");
            File.WriteAllText(sampleBinary,"test binary");
            RecycleFiles.TestQueue(sampleBinary);
            if(!File.Exists(sampleBinary))throw new InvalidOperationException("Queue performed an unapproved operation");
            var generated=Path.Combine(cacheFolder,"data_0");
            var index=Path.Combine(cacheFolder,"index");
            File.WriteAllText(generated,"block");
            File.WriteAllText(index,"index");
            var eligible=RemovalScan.InspectCache(new(cacheFolder,ResidueKind.Cache),null);
            if(eligible.Kind!=ResidueKind.Cache || eligible.Stamp==null || eligible.Bytes!=10)
                throw new InvalidOperationException("Generated cache not recognized");
            var note=Path.Combine(cacheFolder,"工作笔记.md");
            File.WriteAllText(note,"keep");
            if(RemovalScan.InspectCache(eligible,null) is not {Kind:ResidueKind.Review,Protected:true})
                throw new InvalidOperationException("Unexpected document was not protected");
            File.Delete(note);
            File.Delete(generated);
            File.Delete(index);
            var fixtureFile=new FileInfo(sampleBinary);
            var markerEntry=new TraceFile(TraceArea.Program,fixtureFile.Name,fixtureFile.Length,fixtureFile.LastWriteTimeUtc.Ticks,
                InstallChanges.Fingerprint(fixtureFile));
            var mockInstall=unknownApp with {Version="1.0",Publisher="Example Studio"};
            var history=InstallJournal.Import(mockInstall) with {Status=InstallStatus.Verified,RegistrationId=mockInstall.Id,
                RegisteredName=mockInstall.Name,PlannedPath=sampleFolder,ExitCode=0,Changes=InstallChanges.Pack(new([markerEntry],[],[]),false)};
            var verifiedReview=probeReview with {App=mockInstall,InstallId=history.Id};
            if(!RemovalScan.Find(verifiedReview,[example],history).Any(r=>r.Path==sampleBinary && r.Kind==ResidueKind.Binary))
                throw new InvalidOperationException("Tracked binary missing from review");
            File.WriteAllText(sampleBinary,"new binary!");
            if(RemovalScan.Find(verifiedReview,[example],history).Any(r=>r.Kind==ResidueKind.Binary))
                throw new InvalidOperationException("Updated binary incorrectly eligible");
            File.Delete(sampleBinary);
            CheckAppData(sampleFolder,history);
            CheckRunningCache(sampleFolder);
            if(Environment.ProcessPath is not { } self || !CacheTracking.Running([self],default).Contains(self))
                throw new InvalidOperationException("Current executable not detected");
            var registryFixture=new TraceRoot(TraceArea.Machine64,@"Microsoft\AppIsleTest-"+Guid.NewGuid().ToString("N"));
            if(WindowsInstallProbe.Instance.Keys(registryFixture).Count!=0)throw new InvalidOperationException("Expected missing probe key");
            using(var software=Microsoft.Win32.Registry.LocalMachine.OpenSubKey("Software"))
                if(software==null || WindowsInstallProbe.Written(software)<=0)throw new InvalidOperationException("Missing registry timestamp");
            Directory.Delete(cacheFolder);
            Directory.Delete(sampleFolder);
            Space.Pin(example.Key);
            var review=RemovalReview.Begin(example,[example],true);
            ConfirmRemoval(review);
            if(store.Load().Removal?.Reviewed!=true || Space.Tiles.Any(t=>t.Key==example.Key))
                throw new InvalidOperationException("Confirmed removal retained a pin");
            State.Removal=null;
            Save();
            Notice.IsOpen=false;
            var rootKey=new TraceRoot(TraceArea.UserKey,@"Example\Canvas");
            var mockChanges=InstallChanges.Pack(new(
                [new(TraceArea.Program,"Canvas.exe",32,12,new string('A',64)),new(TraceArea.Program,@"bin\Render.dll",99,12,new string('B',64)),
                 new(TraceArea.Roaming,@"Example\Canvas\settings.json",12,12,null)],
                [new(new(TraceArea.Roaming,@"Example\Canvas"),1)],
                [new(rootKey,"",1,true),new(rootKey,"Preferences",2,true)]),false);
            var showChanges=ShowChanges(history with {Name="Canvas",Changes=mockChanges});
            await Task.Delay(550);
            var changePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("install-changes",changePopup.Child);
            await SubmitDialog(showChanges,"Render.dll");
            var locate=LocateForProtection(new("user:Canvas","Canvas 4.2.0","4.2.0","Example"),"Canvas.exe",false);
            await Task.Delay(500);
            var locatePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("locate-before-removal",locatePopup.Child);
            await SubmitDialog(locate);
            if(await locate!=ContentDialogResult.Primary)throw new InvalidOperationException("Directory review unavailable");
            var protection=ReviewPersonalFiles("Canvas",new(@"D:\Applications\Canvas",
                [new(@"我的项目\工作笔记.md",12466,1,1),new(@"我的项目\界面草图.png",2637010,2,2),
                 new(@"工作区\设计存档.custom",3540,3,3){Uncertain=true}],false){IncompleteBaseline=true});
            await Task.Delay(550);
            var protectionPopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("file-protection",protectionPopup.Child);
            await SubmitDialog(protection);
            if(await protection!=ContentDialogResult.Primary)throw new InvalidOperationException("Backup is not the primary choice");
            var cacheApp=new Installation("user:Canvas","Canvas","1.0","Example");
            var cacheRoot=new TraceRoot(TraceArea.Roaming,@"Example\Canvas");
            var cacheReport=new CacheReport(cacheApp.Id,cacheApp.Name,"1.0","Example",1,DateTimeOffset.Now,18*1048576,
                [new(cacheRoot,"Cache",1,24*1048576,124),new(cacheRoot,"GPUCache",1,5*1048576,31),
                    new(cacheRoot,"Code Cache",1,2*1048576,16)],false);
            State.WatchRuntimeCache=true;
            cacheActive[cacheApp.Id]=cacheReport;
            var cacheDialog=ShowRuntimeCache(cacheApp);
            await Task.Delay(500);
            var cachePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("runtime-cache",cachePopup.Child);
            await SubmitDialog(cacheDialog);
            cacheActive.Clear();
            State.WatchRuntimeCache=false;
            var cache=new Residue(@"%APPDATA%\Example\Canvas\Cache",ResidueKind.Cache,
                "仅回收与运行记录一致的 124 个缓存文件，保留其他 2 个文件及目录",Bytes:24*1048576,Retained:2);
            var installer=new Residue(@"%LOCALAPPDATA%\canvas-updater\installer.exe",ResidueKind.Installer,
                "安装期间生成 · 与原安装包 SHA-256 一致",Bytes:86*1048576);
            var protectedCache=new Residue(@"%APPDATA%\Example\Canvas\Code Cache",ResidueKind.Review,
                "含文档或无法识别的文件，已保护整个目录",Protected:true);
            var registry=new Residue(@"HKCU\Software\Example\Canvas",ResidueKind.Settings,"安装时新增 · 键结构与时间均未改变");
            var protocol=new Residue(@"HKCU\Software\Classes\canvas",ResidueKind.Protocol,
                "专属协议仍指向已移除的程序 · 已核对卸载前的注册信息",Stamp:new string('A',64));
            var binary=new Residue(@"安装目录\bin\Render.dll",ResidueKind.Binary,"安装时新增 · 大小、时间与 SHA-256 一致");
            var dataFolder=new Residue(@"%APPDATA%\Example\Canvas",ResidueKind.Review);
            int passes=0;
            var second=await RemovalPass.Twice(_=>Task.FromResult<List<Residue>>(++passes==1?
                [installer,protectedCache,registry,protocol,binary,dataFolder,new("gone",ResidueKind.Review)]:
                [cache,installer,protectedCache,registry,protocol,binary,dataFolder]),
                _=>{},TimeSpan.FromMilliseconds(20),default);
            if(second.Gone!=1 || second.Added!=1 || second.Changed!=0 ||
                new RemovalPass([cache],[cache with {CacheCreated=99}]).Changed!=1)
                throw new InvalidOperationException("Incorrect second pass");
            using(var cancelReview=new CancellationTokenSource())
            {
                try
                {
                    await RemovalPass.Twice(_=>{passes++;return Task.FromResult<List<Residue>>([cache]);},
                        _=>cancelReview.Cancel(),TimeSpan.FromSeconds(1),cancelReview.Token);
                    throw new InvalidOperationException("A cancelled removal review returned results");
                }
                catch(OperationCanceledException) when(cancelReview.IsCancellationRequested){}
                if(passes!=3)throw new InvalidOperationException("Cancelled second scan ran");
            }
            var inspectResidue=ReviewResidue("Canvas",second.Items,mockChanges,second);
            await Task.Delay(500);
            var residuePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            var choices=FindChoices(residuePopup.Child).ToArray();
            if(choices.Length!=5 || choices.Any(c=>c.IsChecked!=false))throw new InvalidOperationException("Unsafe cleanup default");
            ((IToggleProvider)new CheckBoxAutomationPeer(choices[0]).GetPattern(PatternInterface.Toggle)).Toggle();
            await Capture("residue",residuePopup.Child);
            await SubmitDialog(inspectResidue);
            if(await inspectResidue is not [var picked] || picked!=cache)throw new InvalidOperationException("Cleanup selection changed");
            var unstable=ReviewResidue("Canvas",[protocol],pass:new([protocol with {Stamp=null}],[protocol]));
            await Task.Delay(450);
            var unstablePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            if(FindChoices(unstablePopup.Child).Any())throw new InvalidOperationException("Changed protocol eligible");
            await ClickDialog(unstable,"SecondaryButton");
            if(await unstable is not [])throw new InvalidOperationException("Expected protocol rescan");
            State.Theme="深色";SetTheme();
            var limited=ReviewResidue("Canvas",[],warning:probeReview.CoverageWarning(null));
            await Task.Delay(500);
            var limitedPopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            if(FindChoices(limitedPopup.Child).Any())throw new InvalidOperationException("Unexpected cleanup action on limited scan");
            await Capture("limited-scan",limitedPopup.Child);
            await ClickDialog(limited,"SecondaryButton");
            if(await limited is not [])throw new InvalidOperationException("Expected another scan");
            State.Theme="浅色";SetTheme();
            model.Apps=demoApps;
            if(Space.Tiles.Count<3)foreach(var entry in model.Apps.Where(a=>a.CanOpen).Take(4))Space.Pin(entry.Key);
            editing=true; Render();
            await Capture("tiles");
            if (tileDrag is { } drag && Space.Tiles.Count >= 3)
            {
                var initial = Space.Tiles.ToArray();
                int from = Math.Clamp(initial.Length / 2, 0, initial.Length - 3);
                var to = from + 2;
                drag.Begin(from, drag.CenterOf(from));
                var point = drag.CenterOf(to);
                drag.Move(new(point.X - 12, point.Y - 14));
                await Capture("drag");
                if (!Space.Tiles.SequenceEqual(initial)) throw new InvalidOperationException("Preview persisted too early");
                drag.Cancel();
                await Task.Delay(400);
                if (!Space.Tiles.SequenceEqual(initial) || tileDrag == null || tileDrag == drag)
                    throw new InvalidOperationException("Drag cancellation failed");
                editing = false;
                RenderContent(false);
                drag = tileDrag ?? throw new InvalidOperationException("Missing normal tile view");
                drag.Begin(from, drag.CenterOf(from));
                drag.Move(drag.CenterOf(to));
                drag.End(true);
                await Task.Delay(400);
                if (Space.Tiles[to] != initial[from] || tileDrag == drag || store.Load().Spaces[State.SpaceIndex].Tiles[to].Key != initial[from].Key)
                    throw new InvalidOperationException("Drop failed");
            }
            State.View=1; Render();
            await Task.Delay(150);
            Search.Text="火狐";
            SetQuery(new(AppIsle.Core.AppScope.Installed,AppIsle.Core.AppOrder.Name));
            Navigate("找软件");
            if(Query!="火狐" || CatalogResults().Single().Folder!="Firefox")throw new InvalidOperationException("Library search handoff failed");
            Search.Text="vscode";
            Traverse(-1);
            if(Query!="火狐" || !IsLibrary || libraryQuery.Scope!=AppIsle.Core.AppScope.Installed ||
                libraryQuery.Order!=AppIsle.Core.AppOrder.Name)throw new InvalidOperationException("Back search failed");
            Traverse(1);
            if(Query!="vscode" || CurrentPage!="找软件" || CatalogResults().Single().Folder!="VSCode")throw new InvalidOperationException("Forward search failed");
            Search.Text="解压文件";
            await Capture("search");
            if(Page.Children.Count<2)throw new InvalidOperationException("Search failed");
            Search.Text="";
            await Capture("discovery");
            catalogScope=3;
            RenderContent(true);
            if(CatalogResults().Count!=InstallerCatalog.All.Count)throw new InvalidOperationException("Installer filter failed");
            await Capture("smart");
            catalogScope=0;
            if(Environment.GetCommandLineArgs().Contains("--check-online"))
            {
                State.InstallRoot=Environment.GetEnvironmentVariable("APPISLE_TEST_ROOT")??App.DataPath;
                await FindPublisher(Catalog.ById("Git")!);
                if(selectedPackage?.Hit.Id!="Git.Git")throw new InvalidOperationException("Git lookup failed: "+lookupError);
                await GitWebsite.Refresh(default);
                PlanFor(OnlineInstall.ProductFor(selectedPackage));
                await Capture("git-plan");
                if(ArchLabel=="x64")
                {
                    var sublime=Catalog.ById("SublimeText")!;
                    var previous=State.InstallRoot;
                    State.InstallRoot=Environment.GetEnvironmentVariable("APPISLE_TEST_IDE")??App.DataPath;
                    PlanFor(sublime);
                    await QueryInstaller(sublime);
                    if(!SupportsSmart(sublime) || sources[sublime.Folder] is not {Type:"inno",CanSave:true} ||
                        !InstallPaths.Resolve(State,sublime).Path!.EndsWith("SublimeText"))
                        throw new InvalidOperationException("Sublime Text installer lookup failed");
                    await Capture("sublime-plan");
                    State.InstallRoot=previous;
                    var obs=Catalog.ById("OBS")!;
                    PlanFor(obs);
                    await QueryInstaller(obs);
                    if(sources.GetValueOrDefault(obs.Folder) is not {Family:"NSIS",NeedsConsent:true} detectedPackage)
                        throw new InvalidOperationException("Generic installer recognition failed");
                    await Capture("nsis-plan");
                    var consentPanel=new StackPanel();
                    var consent=ConfirmInstaller(consentPanel,detectedPackage);
                    await Task.Delay(450);
                    var checkbox=consentPanel.Children.OfType<CheckBox>().Single();
                    if(checkbox.IsChecked==true || consent.IsCompleted)throw new InvalidOperationException("Consent must be opt-in");
                    checkbox.IsChecked=true;
                    await SubmitDialog(consent);
                    if(await consent!=(true,true) || SetupBusy)throw new InvalidOperationException("Consent validation failed");
                }
                Navigate("找软件");
                Search.Text="谷歌浏览器官网下载";
                await Task.Delay(250);
                await SearchWeb();
                if(selectedPackage?.Hit.Id!="Google.Chrome")throw new InvalidOperationException("Localized search failed: "+lookupError);
                await Capture("online-localized");
                Search.Text="WizTree";
                await Task.Delay(250);
                await SearchWeb();
                if(hits.All(h=>h.Id!="AntibodySoftware.WizTree"))throw new InvalidOperationException("Online search failed: "+lookupError);
                await SelectHit("AntibodySoftware.WizTree");
                if(selectedPackage is not { CanInstall:true })throw new InvalidOperationException("Package lookup failed: "+lookupError);
                await Capture("online");
                PlanFor(OnlineInstall.ProductFor(selectedPackage));
                if(!InstallPaths.Resolve(State,plan).Path!.EndsWith("WizTree"))throw new InvalidOperationException("WinGet folder failed");
                await Capture("online-plan");
                State.InstallRoot="";
                Navigate("找软件");
            }
            Search.Text="Python";
            await Capture("python");
            if(focusedProduct?.Folder!="Python")throw new InvalidOperationException("Selection failed");
            var python=focusedProduct;
            State.SavedProducts.Add(python.Folder);
            catalogScope=1;
            RenderContent(true);
            if(CatalogResults().Single()!=python)throw new InvalidOperationException("Favorites failed");
            PlanFor(python);
            await Capture("plan");
            var categoryRoot=Environment.GetEnvironmentVariable("APPISLE_TEST_ROOT")??App.DataPath;
            await SubmitDialog(EditRule(category:python.Category),categoryRoot);
            await SubmitDialog(EditRule(python),"","Python SDK");
            if(store.Load().ProductRules[python.Folder].Root!=null)throw new InvalidOperationException("Rule inheritance failed");
            ChangeInstallTab(1);
            await Capture("rules");
            ChangeInstallTab(0);
            await Capture("custom");
            var ticket=InstallTicket.Create(python,State,System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
            var confirmation=ConfirmLocked(ticket);
            await Task.Delay(450);
            var popup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("confirmation",popup.Child);
            await SubmitDialog(confirmation);
            if(!await confirmation)throw new InvalidOperationException("Consent dialog failed");
            await BeginSmart();
            if(SetupBusy || State.InstallHistory.Count>0)throw new InvalidOperationException("Smoke must never execute an installer");
            Notice.IsOpen=false;
            await StartPlan(false);
            var record=State.InstallHistory.Single();
            if(record.PlannedPath!=InstallPaths.Target(categoryRoot,"Python SDK") || record.Status!=InstallStatus.Pending ||
                installTab!=2 || store.Load().InstallHistory.Single().Id!=record.Id)
                throw new InvalidOperationException("Plan persistence failed");
            ChangeInstallTab(0);
            await StartPlan(false);
            if(State.InstallHistory.Count!=1 || installTab!=2)throw new InvalidOperationException("Duplicate pending plan");
            if(!UpdateRecord(record,record.Finish(InstallStatus.Cancelled)) || UpdateRecord(record,null))
                throw new InvalidOperationException("Stale changes must not overwrite newer records");
            Notice.IsOpen=false;
            if(!UpdateRecord(State.InstallHistory.Single(),null))throw new InvalidOperationException("History removal failed");
            State.InstallRoot="";
            State.CategoryRoots.Clear();
            State.ProductRules.Clear();
            PlanFor(Catalog.ById("VSCode")!);
            await StartPlan(false);
            if(State.InstallHistory.Single().PlannedPath!=null)throw new InvalidOperationException("Installer default failed");
            var fixture=new Installation("demo","7-Zip","1.0");
            var imported=InstallJournal.Import(fixture);
            var pending=InstallJournal.Create(python,InstallPaths.Resolve(new(){InstallRoot=categoryRoot},python),[]);
            WriteHistory([pending,imported,..State.InstallHistory]);
            RefreshInstallations([new("demo","Python",null){Install=new("test","Python","3.13",Location:pending.PlannedPath)}]);
            var detected=store.Load().InstallHistory.First();
            if(detected.Status!=InstallStatus.Detected || detected.PathMatches!=true)
                throw new InvalidOperationException("Automatic reconciliation failed");
            RefreshInstallations(model.Apps);
            ShowRecord(detected);
            Notice.IsOpen=false;
            await Capture("records");
            recordFilter=InstallStatus.Imported;
            RenderContent(true);
            if(selectedRecord!=imported.Id || Page.Children.Count!=1)throw new InvalidOperationException("Record filter failed");
            var manual=State.InstallHistory.Single(r=>r.Status==InstallStatus.Pending);
            ShowRecord(manual);
            await SubmitDialog(ConfirmInstallation(manual),App.DataPath,"1.0");
            if(store.Load().InstallHistory.Single(r=>r.Id==manual.Id).Status!=InstallStatus.Confirmed)
                throw new InvalidOperationException("Manual confirmation failed");
            var library=model.Apps;
            model.Apps=[new("demo","Example",null){Install=new("demo","Example","2.0")}];
            await SubmitDialog(ImportInstallation());
            model.Apps=library;
            if(store.Load().InstallHistory.First() is not {Name:"Example", Status:InstallStatus.Imported})
                throw new InvalidOperationException("Import failed");
            // Render in-flight and completed views with isolated fixtures, without executing a vendor EXE.
            using(var simulated=new CancellationTokenSource())
            {
                setupCancellation=simulated;
                downloadPercent=64;
                var job=ticket.Begin(null);
                State.InstallHistory.Clear();
                if(!SaveStage(job) || UpdateRecord(job,null))throw new InvalidOperationException("Running job lost");
                await Capture("progress");
                var folder=Directory.CreateDirectory(Path.Combine(App.DataPath,"Git")).FullName;
                var marker=Path.Combine(folder,"git-bash.exe");
                File.WriteAllText(marker,"fixture");
                try
                {
                    var running=job with {ProductId="Git",Name="Git",Domain="gitforwindows.org",Status=InstallStatus.Installing,
                        PlannedPath=folder,Rule="测试目录",InstallerVersion=InstallerCatalog.Find("Git")!.Version,
                        Started=DateTimeOffset.Now.AddSeconds(-95),Created=DateTimeOffset.Now.AddSeconds(-95)};
                    if(!SaveStage(running))throw new InvalidOperationException("Installing stage lost");
                    await ObserveInstallation(running);
                    var first=activityTime?.Text;
                    File.AppendAllText(marker," progress");
                    // A 1 s tick can land just before the displayed full second changes.
                    for(int pass=0;pass<50 && (first==activityTime?.Text || activityWrite?.Visibility!=Visibility.Visible);pass++)
                        await Task.Delay(100);
                    if(activityWrite?.Visibility!=Visibility.Visible)
                        throw new InvalidOperationException("No file activity detected");
                    if(activityTime==null || activityTime.Text==first)
                        throw new InvalidOperationException($"Installation timer did not advance ({first}, {installClock.IsEnabled})");
                    if(activityCaption==null || activity!=InstallActivity.ProgramPresent)
                        throw new InvalidOperationException($"Expected program observation, found {activity}");
                    if(store.Load().InstallHistory.Single().Status!=InstallStatus.Installing)
                        throw new InvalidOperationException("Live status prematurely verified a running job");
                    await Capture("install-activity");
                    Navigate("找软件");
                    if(!tracking || taskBanner==null)throw new InvalidOperationException("Navigation interrupted the monitor");
                    Navigate("安装管理");
                    ShowRecord(running);
                    if(activityTime==null)throw new InvalidOperationException("Progress not restored");
                    if(!SaveStage(running with {Status=InstallStatus.Verifying,ExitCode=0}) || folderChanges!=null)
                        throw new InvalidOperationException("File watcher remained after the installer finished");
                }
                finally {File.Delete(marker);Directory.Delete(folder);}
                var final=SmartInstall.End(job,InstallStatus.Verified,"已核对 Windows 登记信息和主程序文件，位置与锁定路径一致。")
                    with {ExitCode=0,Version=ticket.Recipe.Version,ActualPath=job.PlannedPath};
                if(!SaveStage(final) || tracking || installClock.IsEnabled || store.Load().InstallHistory.Single().PathMatches!=true)
                    throw new InvalidOperationException("Verified record not saved");
                setupCancellation=null;
                runningJob=null;
                await Capture("checked");
            }
            ShowDownloads();
            if(State.Downloads.Count!=0 || installTab!=DownloadsTab)throw new InvalidOperationException("Empty downloads failed");
            await Capture("downloads-empty");
            var untrusted=Path.Combine(App.DataPath,"Example-setup.exe");
            try
            {
                File.WriteAllBytes(untrusted,"MZ test Inno Setup Setup Data (test)"u8.ToArray());
                using var listenStop=new CancellationTokenSource();
                var pipeName="AppIsle.Smoke."+Guid.NewGuid();
                var arrived=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var listening=InstallerActivation.Listen(pipeName,arrived.TrySetResult,listenStop.Token);
                if(!await InstallerActivation.Send(pipeName,untrusted) || await arrived.Task!=untrusted)
                    throw new InvalidOperationException("Installer activation failed");
                listenStop.Cancel();
                await listening.WaitAsync(TimeSpan.FromSeconds(4));
                OpenDesktop(await arrived.Task);
                if(CurrentPage!="安装管理" || installTab!=0)throw new InvalidOperationException("Shell route failed");
                await Task.Delay(450);
                var inspectionPopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
                await Capture("identify-local",inspectionPopup.Child);
                await SubmitDialog(Task.CompletedTask,"Example");
                await Task.Delay(500);
                if(CurrentPage!="找软件" || Query!="Example" || pickedInstaller!=null || SetupBusy || onlineQuery!=null)
                    throw new InvalidOperationException("Unknown local file should only prefill local search");
                ShowDownloads();
            }
            finally {File.Delete(untrusted);}
            var rootBefore=State.InstallRoot;
            SetDownloadFolder(App.DataPath);
            if(store.Load().DownloadFolder!=App.DataPath || State.InstallRoot!=rootBefore)
                throw new InvalidOperationException("Download location changed the install root");
            var confirmSave=ConfirmDownload(new StackPanel());
            await SubmitDialog(confirmSave);
            if(await confirmSave!=App.DataPath)throw new InvalidOperationException("Remembered download directory failed");
            SetDownloadFolder("");
            if(Environment.GetCommandLineArgs().Contains("--check-downloads"))
            {
                // Explicit opt-in network test. Only verified copies in the new smoke-test folder, never run.
                var saved=new List<string>();
                try
                {
                    foreach(var id in new[]{"7-Zip","SumatraPDF","Git"})
                    {
                        var recipe=InstallerCatalog.Native(id)!;
                        var payload=recipe.For(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture)!;
                        using var temp=await InstallerDownload.Prepare(recipe,payload,null,default);
                        var file=await InstallerDownload.Save(temp.FileName,App.DataPath,Path.GetFileName(payload.Url),payload.Sha256,default);
                        saved.Add(file);
                        DownloadComplete(Catalog.ById(id)!,file,null,recipe);
                    }
                    ShowDownloads();
                    await Recheck(State.Downloads[0]);
                    if(store.Load().Downloads is not [{LastCheck:DownloadCheck.Match},_,_])
                        throw new InvalidOperationException("Published packages failed verification");
                    await Capture("downloads");
                    await SubmitDialog(RemoveDownloads());
                    if(saved.Any(file=>!File.Exists(file)))throw new InvalidOperationException("Clearing history removed a file");
                }
                finally {foreach(var path in saved)File.Delete(path);}
            }
            var samplePath=Path.Combine(App.DataPath,"sample.msi");
            File.WriteAllBytes(samplePath,new byte[2048]);
            var sample=new PackageDetails(new("Example.Sample","示例应用","1.0"),"Example",new("https://example.org/"),
                null,"msi",new("https://example.org/sample.msi"),
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(samplePath))),true);
            DownloadComplete(sample.ToProduct(),samplePath,sample,null);
            ShowDownloads();
            await Recheck(State.Downloads.Single());
            if(store.Load().Downloads.Single().LastCheck!=DownloadCheck.Match)throw new InvalidOperationException("Recheck failed");
            File.WriteAllText(samplePath,"replaced");
            await Recheck(State.Downloads.Single());
            if(store.Load().Downloads.Single().LastCheck!=DownloadCheck.Mismatch)throw new InvalidOperationException("Missed changed file");
            await Capture("download-warning");
            State.Theme="深色";SetTheme();
            await Capture("download-warning-dark");
            await SubmitDialog(RemoveDownloads(State.Downloads.Single()));
            if(!File.Exists(samplePath) || store.Load().Downloads.Count!=0)throw new InvalidOperationException("History removal failed");
            File.Delete(samplePath);
            Navigate("环境变量"); await Task.Delay(150);
            Navigate("目录整理"); await Task.Delay(150);
            if(tray?.Visible==true)
            {
                State.KeepInTray=true;
                if(!HideToTray() || AppWindow.IsVisible)throw new InvalidOperationException("Hide to tray failed");
                TrayCommand(TrayAction.Updates);
                await Task.Delay(250);
                if(!AppWindow.IsVisible || CurrentPage!=UpdatesPage)throw new InvalidOperationException("Tray restore failed");
                State.KeepInTray=false;
                tray.Dispose();
                if(tray.Visible)throw new InvalidOperationException("Tray cleanup failed");
            }
            State.Theme="浅色";SetTheme();
            Navigate(UpdatesPage);
            Notice.IsOpen=false;
            await Capture("updates-empty");
            var demoUpdate=new SoftwareUpdate("Visual Studio Code","Microsoft.VisualStudioCode","1.94.1","1.95.0");
            UpdateProcess[] runningDemo=[new(12,34,@"D:\Demo\Editor.exe",null),new(13,35,@"D:\Demo\Editor.exe",null)];
            var normalExit=AskForExit(demoUpdate,runningDemo,false);
            await Task.Delay(450);
            var normalPopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            await Capture("update-exit",normalPopup.Child);
            await SubmitDialog(normalExit);
            if(await normalExit!=ExitChoice.RequestClose)throw new InvalidOperationException("Expected a graceful exit request");
            var forceExit=AskForExit(demoUpdate,runningDemo,true);
            await Task.Delay(450);
            var forcePopup=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).First(p=>p.Child!=null);
            var forceChoice=FindChoices(forcePopup.Child).Single();
            if(forceChoice.IsChecked!=false)throw new InvalidOperationException("Unexpected force consent");
            await Capture("update-force",forcePopup.Child);
            ((IToggleProvider)new CheckBoxAutomationPeer(forceChoice).GetPattern(PatternInterface.Toggle)).Toggle();
            await ClickDialog(forceExit,"SecondaryButton");
            if(await forceExit!=ExitChoice.Force)throw new InvalidOperationException("Force choice unavailable after consent");
            updateList=new([demoUpdate,new("7-Zip","7zip.7zip","24.08","24.09"),
                new("Git","Git.Git","2.47.0","2.48.0"),new("VLC media player","VideoLAN.VLC","3.0.20","3.0.21")],0);
            checkedAt=DateTime.Now;
            chosenUpdates.Add(demoUpdate.Id);
            chosenUpdates.Add("Git.Git");
            Render();
            await Capture("updates");
            SkipUpdate(demoUpdate);
            if(AvailableCount!=3 || !demoUpdate.Skipped(store.Load()) || chosenUpdates.Contains(demoUpdate.Id))
                throw new InvalidOperationException("Skip version failed");
            showSkipped=true;RenderContent(false);
            SkipUpdate(demoUpdate);
            if(AvailableCount!=4 || demoUpdate.Skipped(store.Load()))throw new InvalidOperationException("Restore version failed");
            showSkipped=false;
            Search.Text="7zip";
            await Task.Delay(150);
            if(updateFocus!="7zip.7zip")throw new InvalidOperationException("Update filter failed");
            Search.Text="";
            State.Theme="深色";SetTheme();
            await Capture("updates-dark");
            Search.Text="";
            await SubmitDialog(StartUpgrades(updateList.Items.ToList()));
            if(SetupBusy || taskBanner!=null || upgradeResults.Count!=2 || !upgradeResults[demoUpdate.Id].Verified ||
                upgradeResults["7zip.7zip"].Verified || !chosenUpdates.Contains("Git.Git"))
                throw new InvalidOperationException("Queue completion, failure or stop failed");
            upgradeResults.Clear();
            Notice.IsOpen=false;
            updateList=null;
            State.Theme="浅色";SetTheme();
            Navigate("设置");
            await Capture("integration");
            Navigate("设置"); State.Theme="深色"; SetTheme();
            await Capture("settings");
            File.WriteAllText(Path.Combine(App.DataPath,"smoke.txt"),$"Apps={model.Apps.Count}; Icons={icons.Count}; Installed={model.Apps.Count(a=>a.Install!=null)}; Packaged={model.Apps.Count(a=>a.Install?.PackageFamily!=null)}; Records={model.Apps.Count(a=>a.InstallOnly)}; OK");
        }
        catch(Exception ex){App.Log(ex);Environment.ExitCode=2;}
        finally{setupCancellation=null;tray?.Dispose();Close();}
    }
}
