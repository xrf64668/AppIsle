using AppIsle.Core;
using System.IO.Compression;
using System.Text.Json;

static class LargeInstallChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("AppIsle-Large-");
        var probe=new TestProbe(temp.FullName);
        var root=Path.Combine(temp.FullName,"Canvas");
        var exe=Path.Combine(root,"Canvas.exe");
        var app=new Installation("user:Canvas","Canvas","1","Example Studio",root,Icon:exe);
        var entry=new Entry("canvas","Canvas",exe){Install=app};
        var job=InstallJournal.Import(app) with {ProductId="WinGet.Example.Canvas",PackageName="Canvas",
            PackageId="Example.Canvas",PlannedPath=root,ActualPath=null,Status=InstallStatus.Installing};
        try
        {
            foreach(var area in new[]{TraceArea.Local,TraceArea.Roaming,TraceArea.Common})
                Directory.CreateDirectory(probe.Base(area));
            probe.Denied.Add(new(TraceArea.Machine32,"Canvas"));
            var scan=InstallTrace.Begin(job,probe)!;
            Directory.CreateDirectory(root);
            File.WriteAllText(exe,"binary");
            for(int i=0;i<32;i++)
            {
                var dir=Directory.CreateDirectory(Path.Combine(root,"resources","bundle-"+i)).FullName;
                for(int j=0;j<100;j++)File.WriteAllText(Path.Combine(dir,$"resource-{j}.js"),"app");
            }
            var verified=OnlineInstall.Inspect(job with {ExitCode=0,Status=InstallStatus.Verifying},[entry]);
            var result=await scan.Finish(verified);
            var saved=JsonSerializer.Deserialize<InstallRecord>(JsonSerializer.Serialize(result))!;
            var manifest=saved.Changes!;
            var list=manifest.Read()!;
            check(manifest is {Partial:true,FileCount:3201,Pages.Length:4} && list.ProgramComplete==true,
                "3,201 files survive paging even if a machine registry probe fails");
            var other=manifest.Pages!.Reverse().ToArray();
            check((manifest with {Pages=other}).Read()==null &&
                (manifest with {Pages=manifest.Pages![..^1]}).Read()==null &&
                (manifest with {Pages=null}).Read()==null,"reject missing or reordered batches");
            var work=Directory.CreateDirectory(Path.Combine(root,"个人项目")).FullName;
            foreach(var file in new[]{"work.unlisted","draft","memo.md"})File.WriteAllText(Path.Combine(work,file),"user");
            var plan=RemovalProtection.Inspect(entry,[entry],saved);
            check(plan.Scope==ProtectionScope.Compared && plan.Files.Count==3 && plan.UncertainCount==0 &&
                plan.Files.All(f=>f.Relative.StartsWith("个人项目")),"exclude 3200 bundled scripts and include extensionless files");
            var output=Directory.CreateDirectory(Path.Combine(temp.FullName,"backup")).FullName;
            check(RemovalProtection.BackupIntact(plan,RemovalProtection.Backup(plan,output)),
                "verify copies of new files regardless of extension");
            var script=Path.Combine(root,"resources","bundle-31","resource-99.js");
            File.WriteAllText(script,"my own changes");
            check(RemovalProtection.Inspect(entry,[entry],saved).Files.Count==4,"detect an edit in a deep bundle");

            // Legacy JSON had neither the page envelope nor independent coverage.
            using var bytes=new MemoryStream();
            using(var compressor=new BrotliStream(bytes,CompressionLevel.Fastest,true))
                JsonSerializer.Serialize(compressor,new {Files=list.Files.Take(2500),Folders=Array.Empty<TraceFolder>(),Keys=Array.Empty<TraceKey>()});
            var legacy=new InstallChanges(2500,0,0,true,bytes.ToArray());
            var old=saved with {Changes=legacy,Finished=null};
            var fallback=RemovalProtection.Inspect(entry,[entry],old);
            check(legacy.Read()?.Files.Length==2500 && fallback.IncompleteBaseline && fallback.UncertainCount>=3 &&
                fallback.Files.Any(f=>f.Relative.EndsWith("work.unlisted")) && fallback.Files.Any(f=>f.Relative.EndsWith("draft")),
                "old truncated manifest no longer suppresses unknown formats");
            var noRecord=RemovalProtection.Inspect(entry,[entry],null);
            check(noRecord.IncompleteBaseline && !noRecord.Partial && noRecord.UncertainCount==3203,
                "more than 2000 uncertain candidates cannot hide personal files");
            File.WriteAllText(Path.Combine(work,"later"),"added after review");
            check(!fallback.SameAs(RemovalProtection.Inspect(entry,[entry],old)),"late unknown files invalidate review");
            File.WriteAllText(Path.Combine(work,"进度100%~草稿"),"literal");
            var literal=RemovalProtection.Inspect(entry,[entry],saved);
            check(literal.Files.Any(f=>f.Relative.EndsWith("进度100%~草稿")) &&
                RemovalProtection.BackupIntact(literal,RemovalProtection.Backup(literal,output)),
                "literal user names with percent and tilde survive backup verification");
            var invalid=new ProtectionPlan(root,[new(Path.Combine("..","outside"),1,0,0)],false);
            check(!RemovalProtection.BackupIntact(invalid,output),"reject traversing backup paths");
            var duplicate=saved with {Changes=InstallChanges.Pack(new([list.Files[0],list.Files[0]],[],[]),false)};
            var ambiguous=RemovalProtection.Inspect(entry,[entry],duplicate);
            check(ambiguous.IncompleteBaseline && ambiguous.Files.Count==3205,"ambiguous manifest still offers a fallback backup");

            var synthetic=Enumerable.Range(0,35_000).Select(i=>new TraceFile(TraceArea.Program,
                $"assets/{i/100}/script-{i}.js",i,i,null)).ToArray();
            var large=InstallChanges.Pack(new(synthetic,[],[]),false);
            check(!large.Partial && large.Read()!.Files.SequenceEqual(synthetic),"35,000 entries round trip above old raw byte ceiling");
            var oversized=InstallChanges.Pack(new(Enumerable.Range(0,100_001).Select(i=>
                new TraceFile(TraceArea.Program,$"file{i}",i,i,null)).ToArray(),[],[]){ProgramComplete=true},false);
            check(oversized.Partial && oversized.FileCount<=100_000 && oversized.Read()?.ProgramComplete==false,
                "record explicit incomplete program coverage when storage is bounded");
        }
        finally {temp.Delete(true);}
    }
}
