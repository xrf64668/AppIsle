using AppIsle.Core;

static class ResidueChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("AppIsle-Residue-");
        var probe=new TestProbe(temp.FullName);
        var root=Path.Combine(temp.FullName,"Canvas");
        var exe=Path.Combine(root,"Canvas.exe");
        var app=new Installation("user:Canvas","Canvas (User)","1","Example Studio",root,Icon:exe);
        var stamp=new string('a',64);
        var scheme=new AppAssociation("canvas",null){ProtocolStamp=stamp};
        var changes=new ChangeList([new(TraceArea.Program,"Canvas.exe",123,1,null)],[],[]);
        var record=InstallJournal.Import(app) with {Name="Canvas",ProductId="WinGet.Example.Canvas",
            PackageId="Example.Canvas",PackageName="Canvas",PlannedPath=root,Status=InstallStatus.Verified,ExitCode=0,
            RegisteredName=app.Name,RegistrationId=app.Id,Changes=InstallChanges.Pack(changes,false) with {RegistrationStamp=1}};
        var review=new RemovalReview(app,[],exe,false,true){InstallId=record.Id,Associations=[scheme]};
        bool Eligible(AppAssociation? link=null,string? proof=null,RemovalReview? status=null,Entry[]? other=null)=>
            ProtocolPolicy.CanOffer(link??scheme,proof??stamp,status??review,record,changes,other??[]);
        try
        {
            check(Eligible(),"independent evidence for an uninstalled product-named scheme");
            check(!Eligible(proof:new string('b',64)) && !Eligible(scheme with {ProtocolStamp=null}) &&
                !Eligible(scheme with {ProgramId="Canvas.Document"}) && !Eligible(scheme with {Name=".txt"}),
                "unchanged protocol snapshot required and no file defaults");
            check(!Eligible(status:review with {InstallId=null}) && !Eligible(status:review with {StaleChanges=true}) &&
                !Eligible(status:review with {Target=Path.Combine(root,"other","Canvas.exe")}) &&
                !Eligible(other:[new("other","Canvas Beta",null)]) &&
                !ProtocolPolicy.CanOffer(scheme,stamp,review,record,changes with {Files=[]},[]),
                "detached, moved, shared and untracked program handlers cannot be removed");
            check(!ProtocolPolicy.ProductScheme("https",app with {Name="HTTPS"},"https.exe") &&
                !ProtocolPolicy.ProductScheme("ms-view",app with {Name="ms-view"},"ms-view.exe") &&
                !ProtocolPolicy.ProductScheme("canvas",app,"Other.exe"),"system protocols and aliased executables stay review only");
            check(ProtocolPolicy.SimpleCommand($"\"{exe}\" \"%1\"",exe) &&
                ProtocolPolicy.SimpleCommand($"\"{exe}\" --open-url -- \"%1\"",exe) &&
                !ProtocolPolicy.SimpleCommand($"\"{exe}\" --arg=\"file\" \"%1\"",exe) &&
                !ProtocolPolicy.SimpleCommand($"{exe} \"%1\"",exe),"only simple quoted protocol handlers qualify");

            var data=Directory.CreateDirectory(Path.Combine(probe.Base(TraceArea.Roaming),"Canvas")).FullName;
            Directory.CreateDirectory(probe.Base(TraceArea.Local));
            var cached=Directory.CreateDirectory(Path.Combine(data,"CachedData")).FullName;
            var code=Directory.CreateDirectory(Path.Combine(data,"Code Cache")).FullName;
            var chrome=Path.Combine(cached,new string('c',40),"chrome");
            foreach(var group in new[]{Path.Combine(chrome,"js"),Path.Combine(chrome,"wasm"),Path.Combine(code,"js")})
            {
                Directory.CreateDirectory(Path.Combine(group,"index-dir"));
                File.WriteAllText(Path.Combine(group,"index"),"index");
                File.WriteAllText(Path.Combine(group,"index-dir","the-real-index"),"meta");
            }
            var block=Path.Combine(chrome,"js","0123456789abcdef_0");
            File.WriteAllText(block,"block");
            var preload=Directory.CreateDirectory(Path.Combine(code,"electron-preload")).FullName;
            var generated=Path.Combine(preload,stamp+"-"+stamp+".cache");
            File.WriteAllText(generated,"generated");
            var sample=RuntimeCache.Measure(app,null,null,probe,default)!;
            var versioned=sample.Folders.Single(f=>f.Kind=="CachedData");
            var codeSample=sample.Folders.Single(f=>f.Kind=="Code Cache");
            var user=Path.Combine(preload,"personal.cache");
            File.WriteAllText(user,"keep me");
            var mixed=CacheSafety.Inspect(code,sample:codeSample);
            check(!sample.Partial && mixed.Safe && mixed.Files.Contains(generated) && mixed.Retained==1 &&
                !mixed.Files.Contains(user) && mixed.Folders.Count==0,"sampled preload caches spare lookalike files");
            check(!CacheSafety.Inspect(code).Safe && !CacheSafety.Inspect(cached).Safe &&
                !CacheSafety.Inspect(cached,sample:versioned with {GeneratedStamp=null}).Safe,
                "extended cache layouts require matching runtime evidence");
            var eligible=CacheSafety.Inspect(cached,sample:versioned);
            check(eligible.Safe && eligible.Files.Count==5 && eligible.Files.Contains(block),
                "recognize revision-scoped chromium data and nested indexes");
            File.AppendAllText(generated,"changed");
            check(!CacheSafety.Inspect(code,sample:codeSample).Safe,"changed preload files veto cleanup");
            Directory.CreateDirectory(Path.Combine(cached,"work"));
            check(!CacheSafety.Inspect(cached,sample:versioned).Safe,"unknown cache subtrees remain protected");
            Directory.Delete(Path.Combine(cached,"work"));
            File.Delete(Path.Combine(chrome,"js","index"));
            check(!CacheSafety.Inspect(cached,sample:versioned).Safe,"unpaired revision blocks stay protected");
        }
        finally {temp.Delete(true);}
    }
}
