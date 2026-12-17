using AppIsle.Core;
using System.Text.Json;

sealed class TestProbe(string basePath):IInstallProbe
{
    public readonly Dictionary<TraceRoot,Dictionary<string,long>> Trees=[];
    public readonly HashSet<TraceRoot> Denied=[];
    public int Calls;
    public long Stamp=123;
    public long Registration(string id)=>Stamp;
    public string Base(TraceArea area)=>Path.Combine(basePath,area.ToString());
    public Dictionary<string,long> Keys(TraceRoot root)
    {
        Calls++;
        if(Denied.Contains(root))throw new UnauthorizedAccessException();
        return new(Trees.GetValueOrDefault(root)??[],StringComparer.OrdinalIgnoreCase);
    }
}

static class TraceChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("AppIsle-Trace-").FullName;
        var probe=new TestProbe(temp);
        var program=Path.Combine(temp,"target");
        var app=new Installation("user:Canvas","Canvas","1","Example Studio",program);
        var job=InstallJournal.Import(app) with {Name="Canvas",ProductId="WinGet.Example.Canvas",PackageName="Canvas",
            PackageId="Example.Canvas",PlannedPath=program,ActualPath=null,Status=InstallStatus.Installing};
        foreach(var area in new[]{TraceArea.Local,TraceArea.Roaming,TraceArea.Common})Directory.CreateDirectory(probe.Base(area));
        var prior=Directory.CreateDirectory(Path.Combine(probe.Base(TraceArea.Roaming),"Canvas")).FullName;
        var cache=Path.Combine(probe.Base(TraceArea.Local),"Canvas");
        var exe=Path.Combine(program,"Canvas.exe");
        var data=Path.Combine(cache,"default.json");
        var privateFile=Path.Combine(prior,"private.txt");
        var user=new TraceRoot(TraceArea.UserKey,@"Example\Canvas");
        var denied=new TraceRoot(TraceArea.Machine32,"Canvas");
        var existing=new TraceRoot(TraceArea.Machine64,"Canvas");
        try
        {
            var legacy=JsonSerializer.Deserialize<Preferences>("{}")!;
            check(legacy.RecordInstallChanges && legacy.InstallHistory.Count==0,"legacy settings accept installation receipts");
            check(InstallChanges.Names(job).Contains(user.Name) && !InstallChanges.Names(job).Contains("Example"),
                "WinGet derives product paths, not publisher roots");
            check(!InstallChanges.Segment("..") && !InstallChanges.Segment("abc:stream") && !InstallChanges.Segment(@"x\y") &&
                !InstallChanges.Segment("a~1") && !InstallChanges.Segment("x."),"reject non-literal path segments");
            check(!InstallChanges.Names(job with {Name="Microsoft",PackageName="Windows",PackageId="Classes.Windows"}).Any(),
                "system and shared names excluded");
            probe.Trees[existing]=new(){{"",3},{"old",2}};
            probe.Denied.Add(denied);
            var trace=InstallTrace.Begin(job,probe)!;
            Directory.CreateDirectory(program);
            Directory.CreateDirectory(cache);
            File.WriteAllText(privateFile,"user content");
            File.WriteAllText(data,"new data");
            File.WriteAllText(exe,"test binary");
            probe.Denied.Clear();
            probe.Trees[denied]=new(){{"",3}};
            probe.Trees[existing][""]=5;
            probe.Trees[user]=new(){{"",10},{"View",11}};
            var result=OnlineInstall.Inspect(job with {ExitCode=0,Status=InstallStatus.Verifying},
                [new("id",app.Name,null){Install=app}]);
            check(result is {RegistrationId:"user:Canvas",Status:InstallStatus.Verified},"WinGet identity returned after verification");
            check(InstallTrace.Begin(job,probe)==null,"preexisting files prevent starting a trace");
            check((await trace.Finish(result with {ExitCode=1})).Changes==null &&
                (await trace.Finish(result with {ActualPath=temp})).Changes==null &&
                (await trace.Finish(result with {Id=Guid.NewGuid()})).Changes==null &&
                (await trace.Finish(result with {Status=InstallStatus.NeedsReview})).Changes==null,
                "unverified, failed, mismatched or unrelated jobs cannot acquire a receipt");
            var recorded=await trace.Finish(result);
            var saved=JsonSerializer.Deserialize<InstallRecord>(JsonSerializer.Serialize(recorded))!;
            var changes=saved.Changes!;
            check(changes.StillRegistered(app.Id,probe),"uninstall registration timestamp captured");
            probe.Stamp++;
            check(!changes.StillRegistered(app.Id,probe),"a changed registration invalidates a same-version same-day install");
            var list=changes.Read()!;
            check(changes is {FileCount:2,FolderCount:1,KeyCount:3,Partial:true} &&
                list.Files.All(f=>!f.Relative.Contains("private") && !Path.IsPathRooted(f.Relative)) &&
                list.Folders.Single().Root.Area==TraceArea.Local,"bounded difference skips existing personal folders");
            check(list.Keys.Single(k=>k.Root==existing) is {Added:false,Subkey:""} &&
                list.Keys.All(k=>k.Root!=denied),"unreadable baseline never counts as absent, only key metadata changes included");
            check((changes with {Data=[0,1,2]}).Read()==null && (changes with {KeyCount=-1}).Read()==null,"unreadable manifests fail closed");
            var binary=list.Files.Single(x=>x.Area==TraceArea.Program);
            check(InstallChanges.Unchanged(program,binary) && !InstallChanges.Unchanged(program,binary with {Relative=".."+Path.DirectorySeparatorChar+"Canvas.exe"}) &&
                list.Files.Single(x=>x.Area==TraceArea.Local).Digest==null,"only scoped program binaries have fingerprints");
            File.WriteAllText(exe,"new content");
            File.SetLastWriteTimeUtc(exe,new DateTime(binary.Modified,DateTimeKind.Utc));
            check(!InstallChanges.Unchanged(program,binary),"hash detects replacement despite identical length and timestamp");
            var tracked=new RemovalReview(app,[],null,false,true){InstallId=saved.Id};
            check(tracked.Tracked([saved])==saved && tracked.Tracked([])==null && tracked.Tracked([saved with {Changes=null}])==null,
                "removing history or its manifest detaches cleanup");
            check(new[]{app with {Id="different"},app with {Name="Other"},app with {Publisher="Other"},app with {Version="2"},
                app with {Location=prior},app with {Installed=new(2026,1,1)}}.All(other=>InstallChanges.Match(other,[saved])==null),
                "binding requires exact registration, name, publisher, version, date and location");
            check(tracked.Tracked([saved,saved with {Id=Guid.NewGuid(),Started=saved.Created.AddDays(1)}])==null,
                "a later installation supersedes an earlier receipt");
            check(InstallChanges.Exclusive(saved,user.Name,[]) && !InstallChanges.Exclusive(saved,user.Name,[new("i","Canvas Beta",null)]) &&
                !InstallChanges.Exclusive(saved,"Other",[]) && !InstallChanges.Exclusive(saved with {Publisher="ExampleBad"},user.Name,[]),
                "sibling editions and unrelated vendors cannot claim shared cleanup paths");
            var captured=list.Keys.Where(x=>x.Root==user).ToList();
            check(InstallChanges.SameTree(captured,probe.Trees[user]) &&
                !InstallChanges.SameTree(list.Keys.Where(k=>k.Root==existing),probe.Trees[existing]),"only fully new unchanged key trees qualify");
            probe.Trees[user]["More"]=100;
            check(!InstallChanges.SameTree(captured,probe.Trees[user]),"later registry additions invalidate cleanup");
            probe.Trees[user].Remove("More");
            probe.Trees[user]["View"]++;
            check(!InstallChanges.SameTree(captured,probe.Trees[user]),"later registry edits invalidate cleanup");
        }
        finally
        {
            foreach(string path in new[]{exe,data,privateFile})File.Delete(path);
            foreach(string path in new[]{program,cache,prior,probe.Base(TraceArea.Local),probe.Base(TraceArea.Roaming),
                probe.Base(TraceArea.Common),temp})if(Directory.Exists(path))Directory.Delete(path);
        }
    }
}
