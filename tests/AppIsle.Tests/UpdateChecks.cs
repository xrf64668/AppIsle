using AppIsle.Core;

static class UpdateChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        const string header="Name Id Version Available\n---------------------------\n";
        var rows=OnlineCatalog.ReadUpdates(header+"""
            Editor Demo.Editor 1.9 1.10
            Older Demo.Older 5.0 4.9
            Equal Demo.Equal 2.0 2.0.0
            Named Demo.Named 2.0-beta 2.0
            """);
        check(rows.Excluded==2 && rows.Items.Select(x=>x.Id).SequenceEqual(["Demo.Editor","Demo.Named"]),
            "reject numeric regressions and redundant zero segments without lexicographic version ordering");
        var item=new SoftwareUpdate("Studio","Vendor.Studio","1.2.3.0","1.2.4.0");
        string family="Vendor.Workbench_abcdefghijklm",full="Vendor.Workbench_1.2.3.0_x64__abcdefghijklm";
        var root=Path.Combine(Path.GetTempPath(),full);
        var exe=Path.Combine(root,"app","Studio.exe");
        var details=$"""
            Studio [Vendor.Studio]
            Version: 1.2.3.0
            Local Identifier: MSIX\{full}
            Package Family Name: {family.ToLowerInvariant()}
            Installed Location: {root}
            Available Upgrades:
              winget [1.2.4.0]
            """;
        var identity=UpdateIdentity.Parse(item,details)!;
        var app=new Installation(family,"Studio",item.Installed,"Vendor",root,PackageFamily:family);
        var entry=new Entry(family+"!App","Studio",null){Install=app};
        var target=identity.Resolve([entry])!;
        check(target.Owns(exe,full) && target.Owns(Path.Combine(root,"helpers","worker.exe"),full),
            "bind differently named MSIX family to correct apps and packaged helpers");
        check(!target.Owns(exe,null) && !target.Owns(exe,full+"x") &&
            !target.Owns(Path.Combine(root+"-other","Studio.exe"),full) &&
            !target.Owns(Path.Combine(root,"..","Studio.exe"),full),"reject sibling paths, traversal and wrong packages");
        check(identity.Resolve([entry,entry with {Key=family+"!Other"}])==null &&
            identity.Resolve([entry with {SystemPackage=true}])==null &&
            identity.Resolve([entry with {Install=app with {Version="other"}}])==null,
            "never close an ambiguous, system or stale package");
        check(UpdateIdentity.Parse(item,details.Replace("Version: 1.2.3.0","Version: 1.2.4.0"))==null &&
            UpdateIdentity.Parse(item,details.Replace("Package Family Name: ","Package Family Name: other"))==null &&
            UpdateIdentity.Parse(item,details+"\n"+details)==null && UpdateIdentity.Parse(item,"unknown format")==null,
            "reject mismatched and unparseable WinGet identities");
        var desktop=$"""
            Studio [Vendor.Studio]
            Version: 1.2.3.0
            Publisher: Vendor
            Local Identifier: ARP\User\X64\Studio_1
            Installed Location: {root}
            """;
        var arp=UpdateIdentity.Parse(item,desktop)!;
        var local=new Entry("studio","Studio",exe)
            {Install=new("user:Studio_1","Studio",item.Installed,"Vendor",root,exe)};
        var desktopTarget=arp.Resolve([local])!;
        check(desktopTarget.Owns(exe,null) && !desktopTarget.Owns(exe,full) &&
            !desktopTarget.Owns(Path.Combine(root,"alt","Studio.exe"),null),"desktop ownership requires exact registered executable path");
        check(arp.Resolve([local with {Manual=true}])==null && arp.Resolve([local with {Install=local.Install with {Publisher="Other"}}])==null &&
            arp.Resolve([local,local with {Install=local.Install with {Id="user:other"}}])==null,
            "manual entries, publisher conflicts and shared executables cannot authorize closing");
        var old=OnlineCatalog.InstalledVersion(item,header+"Studio Vendor.Studio 1.2.3.0 1.2.4.0");
        check(old==item.Installed && OnlineCatalog.Outcome(item,0,old,false) is {Verified:false,State:UpgradeState.Pending} &&
            OnlineCatalog.Outcome(item,0,null,false) is {Verified:false,State:UpgradeState.Pending},
            "even an installer success must wait for the installed column");
        check(OnlineCatalog.Outcome(item,0,old,true).State==UpgradeState.Running &&
            OnlineCatalog.Outcome(item,unchecked((int)0x80073D02),old,false).Message.Contains("0x80073D02") &&
            OnlineCatalog.Outcome(item,0,item.Available,true).Verified,"diagnose locked packages without treating a new version reopening as failure");

        var first=new UpdateProcess(101,10,exe,full);
        var replaced=first with {Started=20};
        UpdateProcess[] active=[first];
        int prompts=0,closed=0,forced=0;
        Task<UpdateProcess[]> Scan(CancellationToken token)=>Task.FromResult(active);
        Task<ExitChoice> Ask(UpdateProcess[] seen,bool retry)
        {
            prompts++;
            return Task.FromResult(retry?ExitChoice.Force:ExitChoice.RequestClose);
        }
        Task Close(UpdateProcess[] approved,bool force,CancellationToken token)
        {
            if(force){forced++;active=[];}else closed++;
            return Task.CompletedTask;
        }
        var cancelled=await UpdateExit.Prepare(Scan,(_,_)=>Task.FromResult(ExitChoice.Cancel),Close,default);
        check(cancelled?.State==UpgradeState.Skipped && closed+forced==0,"skip without closing or updating");
        var unsafeStart=await UpdateExit.Prepare(Scan,(_,_)=>Task.FromResult(ExitChoice.Force),Close,default);
        check(unsafeStart?.State==UpgradeState.Skipped && forced==0,"force unavailable on first dialog");
        check(await UpdateExit.Prepare(Scan,Ask,Close,default)==null && prompts==2 && closed==1 && forced==1,
            "background process needs a separate second decision before force");
        check(await UpdateExit.Prepare(Scan,Ask,Close,default)==null && prompts==2,"no running processes need no prompt");
        active=[first];
        var restarted=await UpdateExit.Prepare(Scan,(_,retry)=>
        {
            if(retry)active=[replaced];
            return Task.FromResult(retry?ExitChoice.Force:ExitChoice.RequestClose);
        },Close,default);
        check(restarted?.State==UpgradeState.Running && forced==1,"PID reuse after confirmation invalidates the force decision");
        var stopped=await UpdateExit.Prepare(Scan,(_,_)=>{active=[];return Task.FromResult(ExitChoice.Recheck);},Close,default);
        check(stopped==null && forced==1 && closed==2,"manual exit needs no process action");
        active=[first];
        using var cancel=new CancellationTokenSource();
        bool aborted=false;
        try
        {
            await UpdateExit.Prepare(Scan,(_,_)=>{cancel.Cancel();return Task.FromResult(ExitChoice.RequestClose);},Close,cancel.Token);
        }
        catch(OperationCanceledException){aborted=true;}
        check(aborted && forced==1 && closed==2,"cancelling a batch while choosing never closes the app");
    }
}
