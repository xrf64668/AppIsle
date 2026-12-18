using AppIsle.Core;
using System.Security.Cryptography;
using System.Text.Json;

static class IdentityChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("AppIsle-Identity-");
        string Dir(params string[] parts)=>Directory.CreateDirectory(Path.Combine([temp.FullName,..parts])).FullName;
        const string title="Plume.Chat";
        var probe=new TestProbe(temp.FullName);
        var program=Path.Combine(Dir("Programs"),title);
        var app=new Installation("user:plume",title+" 4.20.0","4.20.0","Example Support");
        var package="test installer"u8.ToArray();
        var job=InstallJournal.Import(app) with {Name=title,ProductId="WinGet.PlumeChat.PlumeChat",
            PackageId="PlumeChat.PlumeChat",PackageName=title,InstallerVersion=app.Version,
            Started=DateTimeOffset.Now.AddMinutes(-1),Finished=null,PlannedPath=program,
            Status=InstallStatus.Installing,PackageHash=Convert.ToHexString(SHA256.HashData(package))};
        try
        {
            foreach(var area in new[]{TraceArea.Local,TraceArea.Roaming,TraceArea.Common})Directory.CreateDirectory(probe.Base(area));
            var trace=InstallTrace.Begin(job,probe)!;
            Directory.CreateDirectory(program);
            var file=Path.Combine(program,title+".exe");
            var icon=Path.Combine(program,"uninstallerIcon.ico");
            var uninstall=Path.Combine(program,"Uninstall "+title+".exe");
            foreach(var name in new[]{file,icon,uninstall})File.WriteAllText(name,"fixture");
            var updater=Path.Combine(Dir("Local","plumechat-updater"),"installer.exe");
            File.WriteAllBytes(updater,package);
            var launcher=new Entry("shell-key",title,file);
            app=app with {Icon=icon,Uninstaller=DesktopIdentity.UninstallFile('"'+uninstall+"\" /currentuser")};
            check(app.Uninstaller==uninstall && !JsonSerializer.Serialize(app).Contains("Uninstall Plume"),
                "retain only a transient uninstall path, never the command or arguments");
            check(DesktopIdentity.UninstallFile("msiexec.exe /x {test}")==null &&
                DesktopIdentity.UninstallFile(uninstall+" /S")==null &&
                DesktopIdentity.UninstallFile('"'+uninstall+"\"bad")==null &&
                DesktopIdentity.UninstallFile(Path.Combine(program,"..","Uninstall.exe"))==null,
                "reject ambiguous commands, relative segments and indirect launchers");
            check(DesktopIdentity.ProductName(app with {Name=title+" v4.20.0 (x64)"})==title &&
                DesktopIdentity.ProductName(app with {Name="Studio 2026"})=="Studio 2026",
                "remove only a suffix matching the registered version");
            var merged=Inventory.Merge([launcher],[app]);
            var entry=merged.Single();
            var identified=entry.Install!;
            check(identified.InferredLocation && identified.Location==program && entry.Key==launcher.Key &&
                entry.Target==file && identified.Icon==icon,"versioned registration, icon and sibling uninstaller recover the launcher identity");
            check(RuntimeCache.Targets(merged).Single().Key==file,"runtime recognizes recovered desktop identity");
            check(Inventory.Merge([launcher,launcher with {Key="second"}],[app]).Count==3 &&
                Inventory.Merge([launcher],[app,app with {Id="other"}]).Count==3,
                "ambiguous shortcut or registration does not inherit a location");
            check(Inventory.Merge([launcher],[app,new Installation("sibling","Studio",Location:program)]).Count==3,
                "shared program folders are not inferred as dedicated locations");
            var foreignTool=Path.Combine(program,"Uninstall Studio.exe");
            File.WriteAllText(foreignTool,"fixture");
            check(Inventory.Merge([launcher],[app with {Uninstaller=foreignTool}]).Count==2,
                "another product's real uninstall executable does not prove ownership");
            var generic=Path.Combine(program,"unins000.exe");
            File.WriteAllText(generic,"fixture");
            check(Inventory.Merge([launcher],[app with {Uninstaller=generic}]).Single().Install?.Location==program &&
                Inventory.Merge([launcher],[app with {Uninstaller=generic,Icon=null}]).Count==2,
                "generic uninstallers also need a matching product directory and local icon");
            foreach(var foreign in new[]{app with {Uninstaller=null},app with {Version="4.20.1"},
                app with {Publisher=null},app with {Icon=Path.Combine(temp.FullName,"other.ico")},
                app with {Location=temp.FullName+"-old"},app with {Uninstaller=Path.Combine(program,"Uninstall missing.exe")}})
                check(Inventory.Merge([launcher],[foreign]).Count==2,"conflicting or insufficient identity stays separate");
            foreach(var other in new[]{launcher with {Manual=true},launcher with {Company="Another"},
                launcher with {FileVersion="2.0"},launcher with {Target=uninstall},launcher with {Target=Path.Combine(temp.FullName,title+".exe")}})
                check(Inventory.Merge([other],[app]).Count==2,"unrelated executables cannot borrow an uninstall registration");

            var verifying=job with {Status=InstallStatus.Verifying,ExitCode=0};
            check(OnlineInstall.Inspect(verifying with {Publisher="Different"},merged).Status==InstallStatus.NeedsReview &&
                OnlineInstall.Inspect(verifying with {InstallerVersion="4.21.0"},merged).Status==InstallStatus.NeedsReview &&
                OnlineInstall.Inspect(verifying with {ExitCode=null},merged).Status==InstallStatus.NeedsReview,
                "inferred location requires matching package publisher, version and exit code");
            var completed=await trace.Finish(OnlineInstall.Inspect(verifying,merged));
            check(completed.Status==InstallStatus.Verified && completed.Changes is {Partial:false} &&
                InstallChanges.Match(identified,[completed])==completed,"recover a full receipt immediately after installation");
            var note=Path.Combine(program,"draft.custom");
            File.WriteAllText(note,"draft");
            var plan=RemovalProtection.Inspect(entry,merged,completed);
            check(plan.Scope==ProtectionScope.Compared && plan.Files.Single().Relative=="draft.custom",
                "protect new personal data in a recovered install directory");
            var backup=RemovalProtection.Backup(plan,Dir("copies"));
            check(RemovalProtection.BackupIntact(plan,backup),"recheck verified copy just before handoff");
            File.WriteAllText(Path.Combine(backup,"draft.custom"),"other");
            check(!RemovalProtection.BackupIntact(plan,backup),"same-length edit to saved backup prevents handoff");
            var unresolved=Inventory.Merge([],[app]).Single();
            check(RemovalProtection.Inspect(unresolved,[unresolved],null).Scope==ProtectionScope.Unresolved,
                "unresolved is different from no personal files");
            File.WriteAllText(Path.Combine(program,"request.bru"),"request");
            var selected=RemovalProtection.Inspect(unresolved,[unresolved],null,program);
            check(selected.Scope==ProtectionScope.CommonFiles && selected.Files.Any(f=>f.Relative=="request.bru") &&
                unresolved.Install?.Location==null && !plan.SameAs(RemovalProtection.Inspect(entry,merged,completed)),
                "manual check identifies common documents without giving cleanup authority, new files invalidate preview");
            check(RemovalProtection.Inspect(unresolved,[unresolved],null,temp.FullName).Root==null &&
                RemovalProtection.Inspect(unresolved,[unresolved,entry with {Install=identified with {Id="shared"}}],null,program).Root==null,
                "manual selection does not bypass dedicated folder checks");
            var review=RemovalReview.Begin(entry,merged,true) with {InstallId=completed.Id,Scope=plan.Scope};
            check(review.CoverageWarning(completed)==null && review.CoverageWarning(null)!=null &&
                (review with {Scope=ProtectionScope.Unresolved}).CoverageWarning(completed)!=null &&
                JsonSerializer.Deserialize<RemovalReview>(JsonSerializer.Serialize(review))?.Tracked([completed])==completed,
                "persist scope and distinguish a missing receipt from a clean scan");

            var local=probe.Base(TraceArea.Local);
            check(UpdaterResidue.Inspect(local,identified,completed,[]).Single().Verified,
                "compact updater alias uses the full installer fingerprint");
            check(!UpdaterResidue.Inspect(local,app,null,[]).Single().Verified &&
                !UpdaterResidue.Inspect(local,identified,completed,[new Entry("foreign","Plume Chat Preview",null)]).Single().Verified,
                "slug alone or another installed edition cannot authorize cleanup");
            File.WriteAllText(updater,"test installeX");
            check(!UpdaterResidue.Inspect(local,identified,completed,[]).Single().Verified,"replaced compact updater fails digest verification");

            var cache=Dir("Roaming",title,"Code Cache");
            var js=Dir("Roaming",title,"Code Cache","js");
            var block=Path.Combine(js,"1234567812345678_0");
            File.WriteAllText(Path.Combine(js,"index"),"index");
            File.WriteAllText(block,"block");
            var sample=RuntimeCache.Measure(identified,completed,null,probe,default)!;
            var folder=sample.Folders.Single();
            var doc=Path.Combine(js,"personal.txt");
            File.WriteAllText(doc,"personal");
            var early=RuntimeCache.Measure(identified,completed,sample,probe,default)!;
            check(early.Folders.Single().GeneratedStamp==folder.GeneratedStamp &&
                !JsonSerializer.Serialize(early).Contains("personal.txt"),"mixed documents do not enter the cache fingerprint");
            var mixed=CacheSafety.Inspect(cache,sample:folder);
            check(!sample.Partial && folder.GeneratedStamp!=null && mixed.Safe && mixed.Files.Count==2 &&
                mixed.Bytes==10 && mixed.Retained==1 && !mixed.Files.Contains(doc) && mixed.Folders.Count==0,
                "only sampled cache blocks are eligible, preserve the entire folder structure and documents");
            check(!CacheSafety.Inspect(cache).Safe && !CacheSafety.Inspect(cache,sample:folder with {GeneratedStamp=null}).Safe &&
                !CacheSafety.Inspect(cache,sample:folder with {Created=1}).Safe,
                "legacy stats or recreated directory cannot authorize mixed cache cleanup");
            File.AppendAllText(doc,"more");
            check(CacheSafety.Inspect(cache,sample:folder).Stamp!=mixed.Stamp,"retained document changes invalidate approval");
            File.AppendAllText(block,"changed");
            check(!CacheSafety.Inspect(cache,sample:folder).Safe,"a changed cache block vetoes cleanup");
            check(!JsonSerializer.Serialize(sample).Contains("1234567812345678_0"),"do not persist per-file cache names");
        }
        finally {temp.Delete(true);}
    }
}
