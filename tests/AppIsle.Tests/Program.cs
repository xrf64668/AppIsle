using AppIsle.Core;
using System.Text.Json;

if(args is ["--check-updates"])
{
    var list=OnlineCatalog.AvailableUpdates(default).GetAwaiter().GetResult();
    foreach(var item in list.Items)OnlineCatalog.RecheckUpgrade(item,default).GetAwaiter().GetResult();
    Console.WriteLine($"Read-only WinGet check · {list.Items.Count} rechecked, {list.Excluded} excluded");
    return;
}

if(args is ["--check-online"])
{
    async Task VerifyOnline()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(9));
        var token=timeout.Token;
        var git=await GitWebsite.Refresh(token);
        var hits=await OnlineCatalog.Search("Git",token);
        var match=hits.Single(h=>h.Id=="Git.Git");
        var details=await OnlineCatalog.Details(match.Id,token);
        if(details.Digest!=git.For(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture)?.Sha256)
            throw new InvalidDataException("Git publisher and WinGet disagree");
        Console.WriteLine($"Git publisher + WinGet {git.Version}, {hits.Count} results");
        foreach(var query in new[]{"谷歌浏览器官网下载","微信电脑版","火狐浏览器官网"})
        {
            var first=(await OnlineCatalog.Search(query,token)).First();
            if(first.Id!=OnlineCatalog.SearchTerms(query).PreferredId)throw new InvalidDataException("Wrong first result for "+query);
            Console.WriteLine(query+" → "+first.Id);
        }
        var temp=Directory.CreateTempSubdirectory("appisle-fetch-").FullName;
        try
        {
            if(OnlineCatalog.ArchitectureName=="x64")
            {
                foreach(var (id,family) in new[]{("Tencent.WeChat","NSIS"),("OBSProject.OBSStudio","NSIS"),
                    ("VideoLAN.VLC","WiX MSI"),("OpenJS.NodeJS.LTS","WiX MSI")})
                {
                    var candidate=await OnlineCatalog.Details(id,token);
                    if(!candidate.NeedsConsent || candidate.Family!=family)throw new InvalidDataException("Check new installer for "+id);
                    Console.WriteLine(id+" → "+candidate.Family);
                }
                var sublime=await OnlineCatalog.Details("SublimeHQ.SublimeText.4",token);
                if(!sublime.CanInstall || !sublime.CanSave || sublime.Link?.IdnHost!="download.sublimetext.com")
                    throw new InvalidDataException("Expected the matching Sublime Text setup executable");
                string setup=await OnlineCatalog.Download(sublime,temp,token);
                var identified=await LocalInstaller.Inspect(setup,token);
                if(identified.Kind!="Inno Setup" || identified.Digest!=sublime.Digest || identified.Known!=null)
                    throw new InvalidDataException("Local format probe failed: "+identified.Kind);
                Console.WriteLine("Downloaded and verified "+sublime.Link.AbsolutePath+" ("+sublime.Type+", "+new FileInfo(setup).Length+" bytes)");
            }
            var editor=await OnlineCatalog.Details("Notepad++.Notepad++",token);
            var path=await OnlineCatalog.Download(editor,temp,token);
            var local=await LocalInstaller.Inspect(path,token);
            if(local.Kind!="Windows Installer (MSI)" || local.Digest!=editor.Digest)
                throw new InvalidDataException("Local MSI format probe failed");
            var entry=DownloadHistory.Saved(OnlineInstall.ProductFor(editor),path,editor,null);
            if(await DownloadHistory.Check(entry,token)!=DownloadCheck.Match)throw new InvalidDataException("WinGet recheck failed");
            Console.WriteLine("Downloaded and verified "+Path.GetFileName(path));
            foreach(var package in new[]{git.X64,git.Arm64})
            {
                using var download=await InstallerDownload.Prepare(git,package,null,token);
                var saved=await InstallerDownload.Save(download.FileName,temp,Path.GetFileName(package.Url),package.Sha256,token);
                if(package==git.For(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture))
                {
                    var native=DownloadHistory.Saved(Catalog.ById("Git")!,saved,null,git);
                    if((await LocalInstaller.Inspect(saved,token)).Known?.Folder!="Git")
                        throw new InvalidDataException("Local Git digest lookup failed");
                    if(await DownloadHistory.Check(native,token)!=DownloadCheck.Match)throw new InvalidDataException("Git recheck failed");
                    var ticket=InstallTicket.Create(Catalog.ById("Git")!,new Preferences{InstallRoot=temp},
                        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    using var reused=await InstallerDownload.TryReuse(ticket,native,token);
                    if(reused==null || reused.FileName==saved || !File.Exists(reused.FileName))
                        throw new InvalidDataException("Git download was not reused");
                    Console.WriteLine($"Reused {native.Bytes} bytes via verified isolated copy in {clock.ElapsedMilliseconds} ms");
                }
                Console.WriteLine("Verified "+Path.GetFileName(saved));
            }
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(temp))File.Delete(file);
            Directory.Delete(temp);
        }
    }
    VerifyOnline().GetAwaiter().GetResult();
    return;
}

if(args is ["--probe-arguments",..])
{
    Console.WriteLine(JsonSerializer.Serialize(args.Skip(1)));
    return;
}

if(args is ["--check-installers"])
{
    // Optional network check. Download and hash both architectures, never launch a package.
    var packages=InstallerCatalog.All.SelectMany(r=>new[]{(r,r.X64),(r,r.Arm64)});
    Parallel.ForEachAsync(packages,new ParallelOptions { MaxDegreeOfParallelism=2 },async (pair,token)=>
    {
        using var download=await InstallerDownload.Prepare(pair.r,pair.Item2,null,token);
        Console.WriteLine("Verified "+Path.GetFileName(pair.Item2.Url));
    }).GetAwaiter().GetResult();
    return;
}

int passed = 0;
void Check(bool ok, string name)
{
    if(!ok) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
    passed++;
}

var entries = new[]
{
    new Entry("code","Visual Studio Code",null), new Entry("git","Git",null),
    new Entry("music","Spotify",null), new Entry("unknown","Local",null), new Entry("chat","微信",null)
};
var state=new Preferences();
Check(!state.KeepInTray && state.SkippedUpdates.Count==0,"desktop integration off by default");
var sampleFile=Path.Combine(Path.GetTempPath(),"安装 程序 (x64) & test.MSI");
if(OperatingSystem.IsWindows())
{
    Check(DesktopLaunch.FileArgument(["--inspect",sampleFile])==sampleFile,"one local installer with spaces");
    foreach(var path in new[]{@"\\server\file.exe","relative.zip",sampleFile+".lnk",sampleFile+":alt.exe",
        sampleFile+"\" --run x.exe",sampleFile+@"\..\file.exe"})
        Check(DesktopLaunch.FileArgument(["--inspect",path])==null,"reject unsupported shell argument");
    Check(DesktopLaunch.FileArgument(["--inspect",sampleFile,"--background"])==null,"reject extra shell flags");
}
Check(DesktopLaunch.MenuCommand("a b.exe")=="\"a b.exe\" --inspect \"%1\"" &&
    DesktopLaunch.LoginCommand("a b.exe")=="\"a b.exe\" --background","quoted shell commands");
const string updatesHeader="Name                 Id              Version   Available\n------------------------------------------------------\n";
var update=OnlineCatalog.ReadUpdates(updatesHeader+"编辑器 示例  Demo.Editor.4   2.0.0   2.1.0\n1 upgrade available.\n");
var editor=update.Items.Single();
UpdateChecks.Run(Check).GetAwaiter().GetResult();
Check(editor==new SoftwareUpdate("编辑器 示例","Demo.Editor.4","2.0.0","2.1.0") && update.Excluded==0,"localizable upgrade row");
Check(OnlineCatalog.ReadUpdates("No installed package found matching input criteria.").Items.Count==0,"empty update results");
Check(OnlineCatalog.ReadUpdates(updatesHeader+"Sample Sample.ID 1 2 winget\n1 upgrades available.\nPinned Demo.Pin 1 2").Items.Single().Id=="Sample.ID","ignore pinned section");
var excludedUpdates=OnlineCatalog.ReadUpdates(updatesHeader+"""
Duplicate A.B 1 2
Duplicate a.b 2 3
Missing Unknown.Id Unknown 3
Unsafe Bad.Id 1 --force
Same App.One 3 3
Trimmed… Some.Id 1 2
Invalid InvalidID 1 2
""");
Check(excludedUpdates.Items.Count==0 && excludedUpdates.Excluded==7,"exclude ambiguous and unsupported updates");
try{OnlineCatalog.ReadUpdates("Source failed");Check(false,"unknown table");}catch(InvalidDataException){Check(true,"fail closed on unexpected output");}
Check(OnlineCatalog.UpgradeArguments(editor,update).SequenceEqual(new[]{"upgrade","--id","Demo.Editor.4","--exact",
    "--source","winget","--version","2.1.0","--silent","--skip-dependencies"}),"upgrade only confirmed package and version");
foreach(var other in new[]{editor with{Installed="1"},editor with{Available="3"},editor with{Id="Other.Id"}})
{
    try{OnlineCatalog.UpgradeArguments(other,update);Check(false,"stale confirmation");}
    catch(InvalidOperationException){Check(true,"reject changed update");}
}
Check(OnlineCatalog.VerifyVersion(editor,"Name  Id  Version\n-------\nEditor Demo.Editor.4 2.1.0") &&
    !OnlineCatalog.VerifyVersion(editor,updatesHeader+"Editor Demo.Editor.4 2.0.0 2.1.0"),"verify installed column, not just available");
state.SkippedUpdates[editor.Id]=editor.Available;
Check(editor.Skipped(state) && !(editor with{Available="2.2.0"}).Skipped(state),"ignore a single target version");
var quick=new Preferences();
quick.Record(entries[4]);
Check(!quick.QuickHotKey && QuickSearch.Find(entries,quick,"")[0]==entries[4],"global hot key off by default, recent launch first");
Check(QuickSearch.Find(entries,quick,"vscode").Single()==entries[0] &&
    QuickSearch.Find(entries,quick,"weixin").Single()==entries[4],"launcher searches common names and aliases");
Check(QuickSearch.Find([new("unavailable","Git",null){Missing=true},new("only","Git",null){InstallOnly=true},..entries],
    quick,"git").Single()==entries[1],"only launchable results");
Check(QuickSearch.Find([new("other","Git Extensions",null),..entries],quick,"git",1).Single()==entries[1],"exact name before partial hits");
state.EnsureWorkspace();
Check(state.Spaces.Count==1 && state.Spaces.Single().Tiles.Count==0,"new workspace starts empty");
state.Spaces.Add(new(){Name="工作"});
state.Spaces.Add(new(){Name="娱乐"});
state.Spaces[1].Pin("code");state.Spaces[1].Pin("git");state.Spaces[1].Pin("chat");
state.Spaces[2].Pin("music");
var calculator=new Entry("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Calculator",null);
var allUsers=new Entry("userApp","Editor",null){Install=new("machine","Editor",Publisher:"Microsoft Corporation",Scope:"所有用户")};
Check(state.Origin(calculator)==AppOrigin.System && state.Origin(allUsers)==AppOrigin.Personal &&
    state.Origin(entries[3])==AppOrigin.Unknown,"distinguish system package, all-user desktop and unknown launcher");
Check(state.Origin(new("Microsoft.BingWeather_8wekyb3d8bbwe!App","Weather",null))==AppOrigin.System &&
    state.Origin(new("MicrosoftCorporationII.QuickAssist_8wekyb3d8bbwe!App","Quick Assist",null))==AppOrigin.System &&
    state.Origin(new("Microsoft.WindowsCalculator_other!App","Calculator",null))==AppOrigin.Unknown,
    "recognize inbox families without matching names from other publishers");
Check(state.Origin(new("sample","Store",null){Install=new("x","Store",PackageFamily:"Vendor.App_8wekyb3d8bbwe")})==
    AppOrigin.Personal,"not all Store apps are system apps");
Check(new LibraryQuery(Origin:AppOrigin.Personal).Apply([calculator,allUsers],state,null,"",DateTimeOffset.Now)
    .Single()==allUsers,"filter app origin");
state.OriginOverrides[calculator.Key]=AppOrigin.Personal;
Check(state.Origin(calculator)==AppOrigin.Personal && state.Spaces[0].Tiles.Count==0,"manual correction never pins");
var removalState=new Preferences{Spaces=[new(){Name="A"},new(){Name="B"}],Shortcuts=["preserve"]};
foreach(var space in removalState.Spaces){space.Pin(allUsers.Key);space.Pin("keep");}
var review=RemovalReview.Begin(allUsers,[allUsers,calculator],true);
Check(review.StillPresent([allUsers]) && review.StillPresent([allUsers with{Install=null}]) &&
    review.StillPresent([allUsers with{Key="new"}]) && !review.StillPresent([calculator]),"uninstall requires both record and launcher gone");
Check((review with{Unpin=false}).RemovePins(removalState)==0 && (review with{Reviewed=true}).RemovePins(removalState)==0,
    "respect pin retention and ignore a completed uninstall");
Check(review.RemovePins(removalState)==2 && removalState.Spaces.All(s=>s.Tiles.Single().Key=="keep") &&
    removalState.Shortcuts.Single()=="preserve","remove matched pins only across workspaces");
Check(ResidueProfile.For(new("a","7-Zip 24.09 (x64)","1","Igor Pavlov"))?.Settings.Single()=="7-Zip" &&
    ResidueProfile.For(new("b","7-Zip",Publisher:"Other"))==null &&
    ResidueProfile.For(new("c","7-Zip extension",Publisher:"Igor Pavlov"))==null &&
    ResidueProfile.For(new("d","Google Chrome",Publisher:"Google LLC"))?.Settings.Length==0,
    "strict product and publisher match, no shared browser registry cleanup");
Check(state.Group(entries[3])=="未分组", "unknown software");
Check(state.Matches(entries[0],"vs CODE") && state.Matches(entries[0],"写代码"), "search with aliases");
Check(state.Matches(entries[0],"vscode") && state.Matches(entries[0],"vs-code"), "compact code aliases");
Check(state.Matches(new Entry("zip","7-Zip File Manager",null),"7zip"),"compact zip alias");
Check(state.Matches(new Entry("calc","计算器",null),"jsq") && state.Matches(entries[4],"weixin"),"local search aliases");
Check(Catalog.All.Single(p=>p.Matches("火狐")).Name=="Firefox" && Catalog.All.Single(p=>p.Matches("nodejs")).Name=="Node.js","catalog normalized names");
Check(Catalog.ForName("VS-Code")==null && !state.Matches(entries[0],"!!!"),"search never broadens site identity");
Check(Catalog.All.Count(p=>p.Matches("解压文件"))>=2,"catalog search by intent");
Check(Catalog.ForName("Git malicious") == null, "only exact matches get publisher links");
Check(Catalog.All.All(p=>p.Site.Scheme=="https" && !p.Site.IsLoopback && string.IsNullOrEmpty(p.Site.UserInfo)), "publisher URLs");
state.Groups.Add("我的工具");
state.Assignments["git"]="我的工具";
Check(state.Group(entries[1])=="我的工具","manual grouping wins");
state.Record(entries[0]); state.Record(entries[1]); state.Record(entries[1]);
Check(state.Frequent(entries).First().Key=="git","frequent sort");
state.RecordLaunches=false; state.Record(entries[0]);
Check(state.Launches["code"]==1,"opt out of launch counting");
var work=state.Spaces[1];
work.Pin("git"); work.Pin("git");
Check(work.Tiles.Count==3,"no duplicate pins");
Check(work.Move("git",0) && work.Tiles.First().Key=="git" && !work.Move("git",-1),"reorder by key");
work.Pin("git").Color=4;
Check(state.Spaces[0].Pin("git").Color!=4, "workspace isolation");
state.EnsureWorkspace();
Check(state.Spaces.Count==3,"seeding does not reset layout");
var filtered = new Workspace { Name="filtered" };
var first=filtered.Pin("A"); var hidden=filtered.Pin("B"); var second=filtered.Pin("C"); var last=filtered.Pin("D");
Check(filtered.MoveVisible("A","D",[first,second,last]) && filtered.Tiles.SequenceEqual([second,hidden,last,first]),"drag preserves filtered-out slots");
Check(filtered.MoveVisible("A","C",[second,last,first]) && filtered.Tiles.SequenceEqual([first,hidden,second,last]),"drag reverse order");
Check(!filtered.MoveVisible("A","A",[first,last]) && !filtered.MoveVisible("A","B",[first,last]),"invalid drag is ignored");
var drag = new TileDragLayout([TileSize.Wide,TileSize.Medium,TileSize.Medium,TileSize.Medium],8,1);
Check(!drag.PointAt(4.5,.5) && !drag.PointAt(6.01,.5), "small movements and seams retain current slot");
Check(drag.PointAt(7,1) && drag.Target==2 && drag.Positions[1].X==6 && drag.Positions[2].X==4, "neighbor yields before release");
Check(!drag.PointAt(7,1) && !drag.PointAt(-1,1) && drag.Target==2, "stationary pointer cannot oscillate");
Check(drag.PointAt(7,3) && drag.Target==3, "drag into trailing whitespace appends");
Check(drag.PointAt(5,1) && drag.Positions.SequenceEqual(drag.Original), "return to source restores original layout");
var fast = new TileSpring();
var slow = new TileSpring();
for (int i=0;i<12;i++) fast.Advance(150,1.0/120);
for (int i=0;i<6;i++) slow.Advance(150,1.0/60);
Check(Math.Abs(fast.Value-slow.Value)<.001 && slow.Value>110 && slow.Value<150,"continuous motion at different frame rates");
slow.Advance(-50,.25);
Check(Math.Abs(slow.Value+50)<.5,"mid-flight retarget settles without a visible jump");
var groups = new Preferences();
groups.EnsureWorkspace();
groups.Spaces.Add(new(){Name="工作"});
groups.Spaces.Add(new(){Name="娱乐"});
groups.Spaces[0].Pin("code");
groups.Shortcuts.Add("custom");
groups.Assignments["unknown"]="开发工具";
var pinned = groups.Spaces.SelectMany(w=>w.Tiles).ToList();
int tint=groups.GroupColor("开发工具");
Check(groups.MoveGroup("开发工具",-1) && groups.Groups.IndexOf("开发工具")==2 && groups.GroupColor("开发工具")==tint,"reorder keeps group tint");
Check(!groups.MoveGroup("办公学习",-1) && !groups.ChangeGroup("开发工具","办公学习"),"reject invalid group operations");
Check(groups.ChangeGroup("开发工具","写代码") && groups.Group(entries[0])=="写代码" && groups.Group(entries[3])=="写代码","rename automatic and manual groups");
Check(!groups.Matches(entries[1],"开发工具") && groups.Matches(entries[1],"写代码"),"search follows renamed group");
Check(groups.ChangeGroup("写代码","编程") && groups.Group(new Entry("new","Python",null))=="编程","future apps follow renamed groups");
Check(groups.ChangeGroup("编程",null) && groups.Group(entries[0])=="未分组" && groups.Group(entries[3])=="未分组","deleted group becomes ungrouped");
Check(groups.Shortcuts.Single()=="custom" && groups.Spaces.SelectMany(w=>w.Tiles).SequenceEqual(pinned),"group deletion preserves shortcuts and tiles");
groups.SpaceIndex=2;
Check(groups.RemoveSpace(groups.Spaces[0]) && groups.SpaceIndex==1 && groups.Spaces[1].Name=="娱乐","preserve selected workspace");
Check(groups.RemoveSpace(groups.Spaces[1]) && groups.SpaceIndex==0 && !groups.RemoveSpace(groups.Spaces[0]),"retain final workspace");
var legacy=JsonSerializer.Deserialize<Preferences>("""{"Groups":["开发工具"],"View":2}""")!;
Check(legacy.Group(entries[0])=="开发工具" && legacy.GroupColor("开发工具")==0,"legacy preferences defaults");
var rng=new Random(13);
foreach(var columns in new[]{4,8})
{
    var sizes=Enumerable.Range(0,90).Select(_=>(TileSize)rng.Next(4)).ToArray();
    var grid=TileGrid.Pack(sizes,columns).ToList();
    bool consistent=true;
    for(int i=0;i<sizes.Length;i+=7)
    {
        var preview=new TileDragLayout(sizes,columns,i);
        int next=(i+19)%sizes.Length;
        var destination=grid[next];
        preview.PointAt(destination.X+.5, destination.Y+.5);
        var order=Enumerable.Range(0,sizes.Length).ToList();
        order.RemoveAt(i); order.Insert(next,i);
        consistent &= preview.Target==next && order.Select(k=>preview.Positions[k])
            .SequenceEqual(TileGrid.Pack(order.Select(k=>sizes[k]),columns));
    }
    Check(consistent,$"{columns}-column mixed-size preview agrees with drop");
    HashSet<(int,int)> cells=[];
    Check(grid.Count==sizes.Length && grid.All(c=>c.X+c.Width<=columns && c.X>=0),$"{columns}-column bounds");
    Check(grid.All(c=>Enumerable.Range(c.X,c.Width).All(x=>Enumerable.Range(c.Y,c.Height).All(y=>cells.Add((x,y))))), "no overlapping tiles");
}
string temp=Directory.CreateTempSubdirectory("appisle-tests-").FullName;
var dbFile=Path.Combine(temp,"library.db");
try
{
    var store=new LibraryStore(dbFile);
    Check(store.Load().Spaces.Count==0,"empty SQLite store");
    var other=new LibraryStore(dbFile);
    var empty=other.Load();
    store.Save(state);
    bool Conflicts(Preferences data)
    {
        try { other.Save(data); return false; }
        catch (LayoutConflictException) { return true; }
    }
    Check(Conflicts(empty),"reject competing first writer");
    var old=other.Load();
    var copy=store.Load();
    Check(JsonSerializer.Serialize(copy)==JsonSerializer.Serialize(state), "SQLite preferences roundtrip");
    copy.Launches.Clear(); store.Save(copy);
    Check(store.Load().Launches.Count==0,"forget history");
    old.View=2;
    Check(Conflicts(old) && store.Load().View==0 && store.Load().Launches.Count==0,"stale writer cannot roll back new data");
    var refreshed = other.Load();
    refreshed.View=1; other.Save(refreshed);
    Check(store.Load().View==1,"reloaded writer saves successfully");
    Check(Catalog.All.All(p=>Path.GetDirectoryName(Catalog.Plan(temp,p))==temp),"install plans remain under selected root");
    Check(Directory.GetDirectories(temp).Length==0,"planning does not create directories");
}
finally
{
    File.Delete(dbFile);
    Directory.Delete(temp);
}
InventoryChecks.Run(Check);
InstallChecks.Run(Check);
SmartChecks.Run(Check).GetAwaiter().GetResult();
TraceChecks.Run(Check).GetAwaiter().GetResult();
LargeInstallChecks.Run(Check).GetAwaiter().GetResult();
CacheChecks.Run(Check);
ResidueChecks.Run(Check);
ProtectionChecks.Run(Check);
IdentityChecks.Run(Check).GetAwaiter().GetResult();
OnlineChecks.Run(Check).GetAwaiter().GetResult();
DownloadChecks.Run(Check).GetAwaiter().GetResult();
Console.WriteLine($"{passed} checks passed.");
