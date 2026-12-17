using AppIsle.Core;
using System.Security.Cryptography;

static class ProtectionChecks
{
    public static void Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("isle-protection-");
        var root=temp.FullName;
        string Make(params string[] parts)=>Directory.CreateDirectory(Path.Combine([root,..parts])).FullName;
        bool Refuses(Action action)
        {
            try{action();return false;}
            catch(IOException){return true;}
        }
        try
        {
            var state=new Preferences();
            for(int i=0;i<23;i++)state.RememberCleanup(new("App"+i,DateTimeOffset.UtcNow,1,2,123,0));
            check(state.CleanupHistory.Count==20 && state.CleanupHistory[0].App=="App22" &&
                state.CleanupHistory[^1].App=="App3","local cleanup receipts are bounded and newest first");
            var program=Make("Canvas");
            var exe=Path.Combine(program,"Canvas.exe");
            File.WriteAllText(exe,"executable");
            var app=new Installation("user:canvas","Canvas","1.0","Example",Icon:exe);
            var entry=new Entry("canvas","Canvas",exe){Install=app};
            var personal=Path.Combine(Make("Canvas","我的文档"),"工作笔记.md");
            File.WriteAllText(personal,"不可删除");
            var plan=RemovalProtection.Inspect(entry,[entry],null);
            check(!plan.Partial && plan.Root==program && plan.Files.Single().Relative==Path.GetRelativePath(program,personal),
                "warn about a document under an icon-derived desktop install before handing off to Windows");
            var output=Make("backup");
            check(Refuses(()=>RemovalProtection.Backup(plan,program)),"never put a backup in the uninstall tree");
            var copy=RemovalProtection.Backup(plan,output);
            var saved=Path.Combine(copy,plan.Files.Single().Relative);
            check(File.ReadAllText(saved)==File.ReadAllText(personal) && File.Exists(exe) &&
                !File.Exists(Path.Combine(copy,"Canvas.exe")),"copy only selected data with relative folders and leave originals");
            File.AppendAllText(personal,"新内容");
            check(Refuses(()=>RemovalProtection.Backup(plan,output)) && File.ReadAllText(saved)=="不可删除",
                "stale backup plans fail without overwriting an existing backup");
            var shared=entry with {Install=app with {Location=root}};
            check(RemovalProtection.Inspect(shared,[shared,entry with {Install=app with {Id="other",Location=program}}],null).Root==null,
                "never treat a shared installation parent as an app's own folder");
            var settings=Path.Combine(program,"preferences.json");
            File.WriteAllText(settings,"{}");
            var baseline=new TraceFile(TraceArea.Program,"preferences.json",2,File.GetLastWriteTimeUtc(settings).Ticks,null);
            var history=InstallJournal.Import(app with {Location=program}) with {PlannedPath=program,
                Changes=InstallChanges.Pack(new([baseline],[],[]),false)};
            check(RemovalProtection.Inspect(entry,[entry],history).Files.Count==1,"skip unchanged bundled settings");
            File.AppendAllText(settings," ");
            var unknown=Path.Combine(program,"project.myformat");
            File.WriteAllText(unknown,"project");
            check(RemovalProtection.Inspect(entry,[entry],history).Files.Count==3,
                "offer changed settings and newly added files even in unknown formats");

            var cache=Make("Profile","Cache");
            var data=Make("Profile","Cache","Cache_Data");
            var block=Path.Combine(data,"data_0");
            File.WriteAllText(block,"block");
            check(!CacheSafety.Inspect(cache).Safe,"a cache-like file name is insufficient without a matching index");
            File.WriteAllText(Path.Combine(data,"index"),"index");
            var first=CacheSafety.Inspect(cache);
            check(first.Safe && first.Bytes==10 && first.Files.Count==2,"standard cache layout");
            var marker=Path.Combine(cache,"个人笔记.md");
            File.WriteAllText(marker,"keep");
            check(!CacheSafety.Inspect(cache).Safe,"a single document vetoes cleaning the entire cache");
            File.Delete(marker);
            foreach(var name in new[]{"000003.log","photos.zip","secret","draft.xyz","wallet.db","keys.json"})
            {
                var odd=Path.Combine(data,name);
                File.WriteAllText(odd,"keep");
                check(!CacheSafety.Inspect(cache).Safe,"unknown payloads and databases in nested cache folders are protected");
                File.Delete(odd);
            }
            var clean=CacheSafety.Inspect(cache);
            File.WriteAllText(block,"larger");
            check(CacheSafety.Inspect(cache).Stamp!=clean.Stamp,"nested file change invalidates approval");
            check(!CacheSafety.Inspect(cache,limit:1).Safe,"never clean a partial scan");
            check(!CacheSafety.Inspect(Make("Profile","CacheBackup")).Safe,"a similarly named folder is not a cache");
            var js=Make("Profile","Code Cache","js","index-dir");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(js)!,"index"),"index");
            File.WriteAllText(Path.Combine(js,"the-real-index"),"index");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(js)!,"1234abcde56789fa_0"),"data");
            check(CacheSafety.Inspect(Path.Combine(root,"Profile","Code Cache")).Safe,"recognize generated code cache names");

            var package=Path.Combine(Make("canvas-updater"),"installer.exe");
            File.WriteAllText(package,"known");
            var digest=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)));
            var verified=history with {Status=InstallStatus.Verified,ExitCode=0,PackageHash=digest,Name="Canvas",
                Started=DateTimeOffset.Now.AddMinutes(-1),Finished=DateTimeOffset.Now.AddMinutes(1)};
            check(UpdaterResidue.Inspect(root,app,verified,[]).Single().Verified,"exact installer digest in dedicated updater root");
            check(!UpdaterResidue.Inspect(root,app,null,[]).Single().Verified,"unknown installer is review only");
            check(!UpdaterResidue.Inspect(root,app,verified,[entry]).Single().Verified,"shared installer is review only");
            check(!UpdaterResidue.Inspect(root,app,verified with {Started=DateTimeOffset.Now.AddDays(1)},[]).Single().Verified,
                "a pre-existing installer is never eligible");
            File.WriteAllText(package,"other");
            check(!UpdaterResidue.Inspect(root,app,verified,[]).Single().Verified,"replacement package fails fresh hash check");
            check(!UpdaterResidue.Inspect(root,app with {Name=@"..\Canvas"},null,[]).Any(),"do not traverse arbitrary product paths");
        }
        finally {temp.Delete(true);}
    }
}
