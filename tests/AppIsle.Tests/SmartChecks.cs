using AppIsle.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

static class SmartChecks
{
    // Only the inventory and installer boundary is simulated. No vendor executable is launched.
    sealed class Driver : IInstallRuntime
    {
        public List<Entry> Before=[];
        public List<Entry> After=[];
        public Action? OnDownload;
        public int Launches;
        public Task<List<Entry>> Inventory()=>Task.FromResult(Launches==0?Before:After);
        public Task Download(CancellationToken token){OnDownload?.Invoke();return Task.CompletedTask;}
        public Task<int> Launch(){Launches++;return Task.FromResult(0);}
        public void Dispose(){}
    }

    static async Task<string[]> Probe(string arguments)
    {
        var exe=Environment.ProcessPath!;
        string host=Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase)
            ? "\""+typeof(SmartChecks).Assembly.Location+"\" ":"";
        using var child=Process.Start(new ProcessStartInfo(exe,host+"--probe-arguments "+arguments)
            { UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true })!;
        var output=await child.StandardOutput.ReadToEndAsync();
        await child.WaitForExitAsync();
        return JsonSerializer.Deserialize<string[]>(output)!;
    }

    public static async Task Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("appisle-smart-").FullName;
        const string leaf="应用 测试 & 1";
        var target=Path.Combine(temp,leaf);
        var other=Path.Combine(temp,"other");
        var db=Path.Combine(temp,"library.db");
        var python=Catalog.ById("Python")!;
        var state=new Preferences{InstallRoot=temp};
        state.ProductRules[python.Folder]=new(null,leaf);
        InstallTicket Create()=>InstallTicket.Create(python,state,Architecture.X64);
        static bool Reject(Action test)
        {
            try {test();return false;}
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or NotSupportedException){return true;}
        }
        try
        {
            foreach(var recipe in InstallerCatalog.All)
            {
                check(Catalog.ById(recipe.ProductId)!=null && recipe.For(Architecture.X86)==null,"known native recipe "+recipe.ProductId);
                foreach(var payload in new[]{recipe.X64,recipe.Arm64})
                {
                    check(recipe.Allows(new Uri(payload.Url),payload) && Convert.FromHexString(payload.Sha256).Length==32,
                        "pinned HTTPS payload "+recipe.ProductId);
                    check(!recipe.Allows(new Uri("http://example.org/setup.exe"),payload) &&
                        !recipe.Allows(new Uri("https://example.org/setup.exe"),payload),"reject unknown redirect");
                }
                var args=await Probe(recipe.Arguments(target));
                string expected=recipe.ProductId switch
                {
                    "7-Zip"=>"/D="+target,"VSCode" or "Git"=>"/DIR="+target,"Python"=>"TargetDir="+target,_=>target
                };
                check(args.Contains(expected) && !args.Contains("&"),"one path argument through a real child process "+recipe.ProductId);
                check(Reject(()=>recipe.Arguments(target+"\" bad")) && Reject(()=>recipe.Arguments("relative")),
                    "invalid path cannot append options");
            }
            check(InstallerCatalog.Find("Python")!.Arguments(target).Contains("PrependPath=0") &&
                InstallerCatalog.Find("VSCode")!.Arguments(target).Contains("!addtopath"),"no implicit PATH request");
            check(Reject(()=>InstallTicket.Create(Catalog.ById("Firefox")!,state,Architecture.X64)) &&
                Reject(()=>InstallTicket.Create(python,state,Architecture.Arm)),"unadapted package and architecture blocked");
            check(Reject(()=>InstallTicket.Create(python,new(),Architecture.X64)),"no silent fallback to default folder");
            using var bytes=new MemoryStream([1,2,3]);
            bool blocked=false;
            try {await InstallerDownload.Verify(bytes,Create().Payload.Sha256,default);}
            catch(InvalidDataException){blocked=true;}
            check(blocked,"corrupt package blocked");
            var ticket=Create();
            var local=Path.Combine(temp,"saved.exe");
            File.WriteAllText(local,"wrong bytes");
            try
            {
                var previous=DownloadHistory.Saved(ticket.Product,local,null,ticket.Recipe) with {Architecture="x64"};
                check(InstallerDownload.Matches(previous,ticket) &&
                    !InstallerDownload.Matches(previous with {Version="0"},ticket) &&
                    !InstallerDownload.Matches(previous with {Architecture="wrong"},ticket) &&
                    !InstallerDownload.Matches(previous with {LastCheck=DownloadCheck.Mismatch},ticket),
                    "reuse requires a current version, architecture and recipe");
                using var failed=await InstallerDownload.TryReuse(ticket,previous,default);
                check(failed==null && File.ReadAllText(local)=="wrong bytes","do not trust a saved digest or modify the original");
            }
            finally {File.Delete(local);}
            var pending=InstallJournal.Create(python,ticket.Plan,[]);
            check(ticket.Begin(pending).Id==pending.Id && Reject(()=>ticket.Begin(pending with {PlannedPath=other})),
                "same-path pending record reused without silently retargeting");
            check(ticket.Target==target && !Directory.Exists(target),"lock uses rule with no writes");
            state.ProductRules[python.Folder]=new(null,"changed");
            check(Reject(()=>ticket.Check(state,false)),"changed rules abort");
            state.ProductRules[python.Folder]=new(null,leaf);
            check(Reject(()=>ticket.Check(state,true)),"prevent overwrite of installed application");
            var baseline=ticket.Begin(null);
            var running=baseline with {Status=InstallStatus.Installing};
            check(InstallMonitor.Observe(running,()=>throw new Exception("registry read too early"))==InstallActivity.Preparing,
                "no expensive registration lookup before the target exists");
            check(InstallMonitor.DisplayTime(TimeSpan.FromSeconds(128))=="02:08" &&
                InstallMonitor.DisplayTime(TimeSpan.FromSeconds(3601))=="1:00:01","elapsed time does not wrap after an hour");
            check(ticket.Begin(pending with {Created=DateTimeOffset.Now.AddDays(-2)}) is {Started:{ } started}
                && started>DateTimeOffset.Now.AddMinutes(-1),"a pending plan starts its timer only when installation starts");
            check(SmartInstall.Interrupted(baseline,[]).Status==InstallStatus.Cancelled &&
                SmartInstall.Interrupted(baseline with { Status=InstallStatus.Installing },[]).Status==InstallStatus.NeedsReview,
                "interrupted download and interrupted process have distinct results");

            var store=new LibraryStore(db);
            var stages=new List<InstallStatus>();
            bool Commit(InstallRecord record)
            {
                stages.Add(record.Status);
                state.InstallHistory=[record];store.Save(state);
                return true;
            }
            Entry Installed(string? folder)=>new("id","Python",null){Install=new("py","Python 3.14.11 (64-bit)","3.14.11",Location:folder)};
            var runtime=new Driver {After=[Installed(target)]};
            using var cancel=new CancellationTokenSource();
            runtime.OnDownload=cancel.Cancel;
            var cancelled=await InstallEngine.Run(ticket,state,null,runtime,Commit,cancel.Token);
            check(cancelled.Status==InstallStatus.Cancelled && runtime.Launches==0,"cancel between verification and launch");
            runtime.OnDownload=()=>throw new InvalidDataException("wrong hash");
            var corrupt=await InstallEngine.Run(ticket,state,null,runtime,Commit,default);
            check(corrupt.Status==InstallStatus.Failed && runtime.Launches==0,"hash failure never executes");
            runtime.OnDownload=()=>runtime.Before=[Installed(other)];
            var race=await InstallEngine.Run(ticket,state,null,runtime,Commit,default);
            check(race.Status==InstallStatus.Failed && runtime.Launches==0,"detect new install while downloading");
            runtime.Before=[]; runtime.OnDownload=null;
            var storage=await InstallEngine.Run(ticket,state,null,runtime,r=>r.Status!=InstallStatus.Installing,default);
            check(storage.Status==InstallStatus.Failed && runtime.Launches==0,"persist before launch");
            runtime.OnDownload=()=>
            {
                Directory.CreateDirectory(target);
                File.WriteAllText(Path.Combine(target,"unrelated.txt"),"keep");
            };
            var occupied=await InstallEngine.Run(ticket,state,null,runtime,Commit,default);
            check(InstallMonitor.Observe(running,()=>[])==InstallActivity.Writing,"files in target are not a completed installation");
            check(occupied.Status==InstallStatus.Failed && runtime.Launches==0 && Reject(()=>Create()) &&
                File.ReadAllText(Path.Combine(target,"unrelated.txt"))=="keep","recheck directory after download, preserve content");
            File.Delete(Path.Combine(target,"unrelated.txt"));
            var verifying=baseline with {Status=InstallStatus.Verifying,ExitCode=0};
            check(SmartInstall.Inspect(verifying,[Installed(target)]).Status==InstallStatus.NeedsReview,
                "registration without a program is insufficient");
            var exe=Path.Combine(target,ticket.Recipe.Executable);
            File.WriteAllText(exe,"test marker");
            check(InstallMonitor.Observe(running,()=>[])==InstallActivity.ProgramPresent,"program written while installer still running");
            check(InstallMonitor.Observe(running,()=>[Installed(target)])==InstallActivity.Registered &&
                running.InProgress && running.ExitCode==null,"registration does not end the running job");
            check(InstallMonitor.Observe(running,()=>[Installed(other)])==InstallActivity.DifferentFolder,
                "early mismatch only reports evidence");
            check(SmartInstall.Interrupted(verifying,[Installed(target)]).Status==InstallStatus.Verified &&
                SmartInstall.Interrupted(verifying,[Installed(other)]).Status==InstallStatus.Mismatch,
                "resume verification from recorded exit without launching again");
            var iconOnly=Installed(null) with {Install=new("py","Python","3.14.11",Icon:exe)};
            check(SmartInstall.Inspect(verifying,[iconOnly]).ActualPath==target &&
                SmartInstall.Inspect(verifying,[Installed(exe)]).ActualPath==target,
                "normalize registration pointing at the main executable");
            check(SmartInstall.Inspect(verifying,[Installed(target+Path.DirectorySeparatorChar)]).PathMatches==true,
                "registered trailing separator is not a mismatch");
            runtime.OnDownload=null;
            check(SmartInstall.Inspect(verifying,[]).Status==InstallStatus.NeedsReview,"file alone cannot prove success");
            check(SmartInstall.Inspect(verifying,[Installed(other)]) is {Status:InstallStatus.Mismatch,PathMatches:false},
                "registered location wins over coincidental file");
            check(SmartInstall.Inspect(verifying,[Installed(target),Installed(other) with {Install=new("second","Python")}])
                .Status==InstallStatus.NeedsReview,"conflicting installation identities require review");
            check(SmartInstall.Inspect(verifying with {ExitCode=1},[Installed(target)]).Status==InstallStatus.Failed &&
                SmartInstall.Inspect(verifying with {ExitCode=1602},[]).Status==InstallStatus.Cancelled &&
                SmartInstall.Inspect(verifying with {ExitCode=3010},[]).Status==InstallStatus.NeedsReview,
                "failed, cancelled and reboot exit codes");
            check(SmartInstall.Inspect(verifying with {ExitCode=null},[Installed(target)]).Status==InstallStatus.NeedsReview,
                "no exit status after interruption is not success");
            File.Delete(exe);
            stages.Clear();
            using var successful=new SimulatedInstall(exe,Installed(target));
            var probe=new TestProbe(temp);
            var result=await InstallEngine.Run(ticket,state,pending,successful,Commit,default,probe);
            Commit(result);
            check(stages.SequenceEqual([InstallStatus.Downloading,InstallStatus.Installing,InstallStatus.Verifying,InstallStatus.Verified]),
                "full stage order");
            var saved=new LibraryStore(db).Load().InstallHistory.Single();
            check(saved.Changes?.Read()?.Files.Single().Digest is {Length:64} && saved.RegistrationId=="py" && probe.Calls>0,
                "built-in installation records a verified file and identity in SQLite");
            check(InstallMonitor.Timings(saved).Count()==3 && InstallMonitor.Timings(saved with {VerifyingAt=null}).Count()==0,
                "phase durations from persisted timestamps only");
            check(saved.Id==pending.Id && saved.PackageHash==ticket.Payload.Sha256 && saved.ExitCode==0 &&
                saved.ActualPath==target && saved.PathMatches==true && saved.Version=="3.14.11" && saved.Finished!=null,
                "persisted automatic evidence");
            File.Delete(exe);
            state.RecordInstallChanges=false;
            probe.Calls=0;
            var skipped=await InstallEngine.Run(ticket,state,null,successful,Commit,default,probe);
            check(skipped.Status==InstallStatus.Verified && skipped.Changes==null && probe.Calls==0,
                "disabled tracing skips probes without affecting installation");
        }
        finally
        {
            File.Delete(db);
            if(Directory.Exists(target))
            {
                File.Delete(Path.Combine(target,"unrelated.txt"));
                File.Delete(Path.Combine(target,"python.exe"));
                Directory.Delete(target);
            }
            Directory.Delete(temp);
        }
    }

    sealed class SimulatedInstall(string path,Entry installed) : IInstallRuntime
    {
        public Task<List<Entry>> Inventory()=>Task.FromResult<List<Entry>>(File.Exists(path)?[installed]:[]);
        public Task Download(CancellationToken token)=>Task.CompletedTask;
        public Task<int> Launch(){File.WriteAllText(path,"test marker");return Task.FromResult(0);}
        public void Dispose(){}
    }
}
