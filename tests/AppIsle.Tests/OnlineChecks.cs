using AppIsle.Core;
using System.Security.Cryptography;
using System.Text.Json;

static class OnlineChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        static bool Reject(Action action)
        {
            try {action();return false;}
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or ArgumentException){return true;}
        }
        const string source="""
            {"Name":"winget","Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Arg":"https://cdn.winget.microsoft.com/cache"}
            """;
        check(OnlineCatalog.IsCommunitySource(source) && !OnlineCatalog.IsCommunitySource(source.Replace(".com/",".com.example.org/"))
            && !OnlineCatalog.IsCommunitySource("{}"),"only designated community source");
        string[] rejected=["http://example.org/","https://localhost","https://a.localhost./","file:///app",
            "https://user@example.org","https://127.0.0.1","https://example.org:444/","https://ex ample.org/"];
        check(rejected.All(s=>OnlineCatalog.Website(s)==null),"reject invalid publisher links");
        const string list="""
            Name              Id                   Version
            ----------------------------------------------------
            工具 3.14         Example.Tool          1.2.3
            Git               Git.Git               2.56.1.2    Tag: git
            Git               Git.Git               2.56.1.2
            Incomplete        Bad.Exam…             1
            <Additional results truncated>
            """;
        var hits=OnlineCatalog.ReadHits(list);
        check(hits.Count==2 && hits[0]==new PackageHit("Example.Tool","工具 3.14","1.2.3")
            && hits[1].Id=="Git.Git","parse CJK results and ignore truncated or duplicate IDs");
        check(!OnlineCatalog.IsId("3.14") && !OnlineCatalog.IsId("--id.Foo") && OnlineCatalog.IsId("Notepad++.Notepad++"),
            "check package identifiers");
        var digest=Convert.ToHexString(SHA256.HashData("app"u8));
        var metadata=$"""
            Found Example Tool [Example.Tool]
            Version: 1.2.3
            Publisher: Example
            Homepage: https://example.org/
            License Url: https://example.org/license
            Installer:
              Installer Type: inno
              Installer Url: https://example.org/tool.exe
              Installer SHA256: {digest}
              Offline Distribution Supported: true
            """;
        PackageDetails Parse(string data)=>OnlineCatalog.ReadDetails("Example.Tool",data);
        var package=Parse(metadata);
        check(package.CanSave && package.CanInstall && package.Digest==digest,"Inno package offers both actions");
        var portable=Parse(metadata.Replace("inno","portable (zip)").Replace(".exe",".zip"));
        check(!portable.CanSave && !portable.CanInstall && portable.InstallHint.Contains("便携") &&
            OnlineCatalog.PreferInstaller(portable,package)==package,"prefer a verified setup over a portable ZIP");
        foreach(var different in new[]{
            package with {Hit=package.Hit with {Version="1.1.0"}},
            package with {Hit=package.Hit with {Id="Other.App"}},
            package with {Publisher="Other"},
            package with {Homepage=new("https://other.example.org/")},
            package with {License=null},
            package with {Digest=null},
            package with {Type="exe"}})
            check(OnlineCatalog.PreferInstaller(portable,different)==portable,"do not mix versions, publishers, IDs, or unverified installers");
        check(!Parse(metadata.Replace("License Url:","License:")).CanInstall,"no unattended install without license");
        var missing=Parse(metadata.Replace(digest,"123"));
        check(!missing.CanInstall && !missing.CanSave,"missing SHA disables download and install");
        var msi=Parse(metadata.Replace("inno","msi").Replace(".exe",".msi"));
        check(msi.CanSave && msi.CanInstall && msi.NeedsConsent && !package.NeedsConsent,
            "MSI location is best effort and needs separate consent");
        foreach(var otherType in new[]{"wix","nullsoft","burn"})
        {
            var typed=(otherType=="wix"?msi:package) with {Type=otherType};
            check(typed is {CanInstall:true,NeedsConsent:true} && typed.Family!=null &&
                !(typed with {License=null}).CanInstall && !(typed with {Digest=null}).CanInstall,"typed install "+otherType);
        }
        check(!(package with {Type="msi"}).CanInstall && !(msi with {Type="nullsoft"}).CanInstall &&
            !(package with {Type="exe"}).CanInstall && !(msi with {Type="msix"}).CanInstall,
            "no silent installation for unknown, mismatched or packaged apps");
        bool blocked=false;
        try {await OnlineCatalog.Install(msi,"",false);}
        catch(InvalidOperationException ex){blocked=ex.Message.Contains("未同意");}
        check(blocked,"refuse a generic location attempt before any network or process when consent is missing");
        check(!Parse(metadata.Replace("true","false")).CanSave,"offline distribution restriction");
        check(Reject(()=>OnlineCatalog.ReadDetails("Git.Git",metadata)) && Reject(()=>Parse(metadata.Replace("https:","http:"))),
            "mismatched identity or insecure homepage");
        var other=package with {Hit=new("Other.Git","Git","1")};
        check(OnlineInstall.ProductFor(other).Folder=="WinGet.Other.Git" &&
            OnlineInstall.ProductFor(other with {Hit=hits[1]}).Folder=="Git","only exact Git package maps to native recipe");

        var git=InstallerCatalog.Find("Git")!;
        const string tag="v2.56.1.windows.2";
        const string release="https://github.com/git-for-windows/git/releases/tag/"+tag;
        string json=JsonSerializer.Serialize(new {tag_name=tag,prerelease=false,draft=false,html_url=release,
            assets=new[]{git.X64,git.Arm64}.Select(p=>new {name=Path.GetFileName(p.Url),browser_download_url=p.Url,digest="sha256:"+p.Sha256})});
        check(GitWebsite.ReleaseTag($"<a href=\"{release}\">")==tag && GitWebsite.ReadRelease(tag,json)==git,
            "Git homepage, release tag and two architecture digests");
        check(Reject(()=>GitWebsite.ReleaseTag(release+"-rc1\"")) &&
            Reject(()=>GitWebsite.ReadRelease(tag,json.Replace("false","true"))),"reject Git prereleases");
        check(Reject(()=>GitWebsite.ReadRelease(tag,json.Replace(git.X64.Sha256,digest))) &&
            Reject(()=>GitWebsite.ReadRelease(tag,json.Replace(git.Arm64.Url,"https://example.org/setup.exe"))),
            "reject digest replacement and unrelated mirrors");
        const string old="v2.55.0.windows.1";
        check(Reject(()=>GitWebsite.ReadRelease(old,json.Replace(tag,old))),"reject older release");

        var root=Directory.CreateTempSubdirectory("appisle-online-").FullName;
        var product=package.ToProduct() with {Group="实用工具"};
        var state=new Preferences();
        state.CategoryRoots[product.Category]=root;
        var path=InstallPaths.Resolve(state,product);
        string target=path.Path!, exe=Path.Combine(target,"test.exe");
        string saved=Path.Combine(root,"saved.exe");
        try
        {
            check(target==Path.Combine(root,"Tool") && path.Rule.Contains("实用工具"),"new software uses category rule");
            var job=OnlineInstall.Create(product,package,path,null) with {Status=InstallStatus.Verifying,ExitCode=0};
            check(job.PackageId=="Example.Tool" && job.PackageHash==digest,"store exact download metadata");
            check(Reject(()=>OnlineInstall.Create(product,other,path,null)) && Reject(()=>OnlineInstall.Create(product,portable,path,null)),
                "refuse wrong or incompatible package");
            check(OnlineInstall.Create(product,msi,path,null).InstallerFamily=="Windows Installer","record detected installer family");
            var entry=new Entry("id","Example Tool",null){Install=new("key","Example Tool version 1.2.3","1.2.3","Example",target)};
            var pending=InstallJournal.Create(product,path,[entry.Install]);
            check(pending.PackageId==package.Hit.Id && InstallJournal.Review(pending,[entry.Install])==pending &&
                InstallJournal.Review(pending,[entry.Install with {Version="1.2.4"}]).Status==InstallStatus.Detected,
                "manual plans for new software track the original version");
            check(SmartInstall.Inspect(job,[entry]).Status==InstallStatus.NeedsReview,"registry without program file");
            Directory.CreateDirectory(target);
            string bin=Directory.CreateDirectory(Path.Combine(target,"bin")).FullName;
            string nested=Path.Combine(bin,"editor.exe");
            try
            {
                File.WriteAllText(nested,"marker");
                var registeredExe=entry with {Install=entry.Install with {Icon=nested}};
                check(OnlineInstall.Inspect(job,[registeredExe]).Status==InstallStatus.Verified &&
                    OnlineInstall.Inspect(job,[entry]).Status==InstallStatus.NeedsReview,
                    "confirm a registered nested executable only with evidence");
            }
            finally {File.Delete(nested);Directory.Delete(bin);}
            File.WriteAllText(exe,"app");
            var iconOnly=entry with {Install=entry.Install with {Location=null,Icon=exe}};
            check(OnlineInstall.Inspect(job,[iconOnly]).Status==InstallStatus.Verified,
                "exact registered EXE in the planned folder can verify a package without InstallLocation");
            var uninstaller=Path.Combine(target,"uninstall.exe");
            File.WriteAllText(uninstaller,"uninstaller");
            try
            {
                foreach(string pathOnly in new[]{uninstaller,Path.Combine(target,"missing.exe"),Path.Combine(root,"test.exe")})
                    check(OnlineInstall.Inspect(job,[entry with {Install=entry.Install with {Location=null,Icon=pathOnly}}])
                        .Status!=InstallStatus.Verified,"do not infer installation from an uninstaller, absent or foreign icon");
                check(OnlineInstall.Inspect(job with {ExitCode=null},[iconOnly]).Status==InstallStatus.NeedsReview,
                    "an icon cannot mask a missing installer result");
            }
            finally {File.Delete(uninstaller);}
            var sublimePackage=package with {Hit=new("SublimeHQ.SublimeText.4","Sublime Text 4","4.0.0.421500")};
            var sublime=OnlineInstall.ProductFor(sublimePackage);
            var sublimeTask=job with {PackageId=sublimePackage.Hit.Id,PackageName=sublimePackage.Hit.Name,ProductId=sublime.Folder};
            var registered=new Entry("s","Sublime Text",null){Install=new("s","Sublime Text","4.0.0.421500",Location:target)};
            var main=Path.Combine(target,"sublime_text.exe");
            try
            {
                check(sublime.Folder=="SublimeText" && OnlineInstall.Inspect(sublimeTask,[registered]).Status==InstallStatus.NeedsReview,
                    "Sublime Text must have its own main executable");
                File.WriteAllText(main,"marker");
                check(OnlineInstall.Inspect(sublimeTask,[registered]).Status==InstallStatus.Verified,
                    "WinGet Sublime Text 4 maps to the registered Sublime Text name");
                check(OnlineInstall.Inspect(sublimeTask,[registered with {Install=registered.Install with {Location=null,Icon=main}}])
                    .Status==InstallStatus.Verified,"Sublime Text icon fallback identifies the same executable");
                check(OnlineInstall.Inspect(sublimeTask with {ExitCode=null},[registered]).Status==InstallStatus.NeedsReview &&
                    OnlineInstall.Inspect(sublimeTask with {ExitCode=1},[registered]).Status==InstallStatus.Failed,
                    "a main file and registration cannot mask a missing or unsuccessful result");
                check(OnlineInstall.Inspect(sublimeTask,[registered,registered with {Install=registered.Install with {Id="other"}}])
                    .Status==InstallStatus.NeedsReview,"multiple copies cannot verify");
            }
            finally {File.Delete(main);}
            check(SmartInstall.Inspect(job,[entry]).Status==InstallStatus.Verified,"package registration and target verified");
            check(SmartInstall.Inspect(job,[entry with {Install=entry.Install with {Location=root}}]).Status==InstallStatus.Mismatch,
                "detect ignored install directory");
            check(SmartInstall.Inspect(job with {ExitCode=1},[entry]).Status==InstallStatus.Failed,"WinGet error wins over files");
            check(Reject(()=>OnlineInstall.Create(product,package,path,null)),"reject occupied folder");
            bool wrong=false,exists=false;
            try {await InstallerDownload.Save(exe,root,"saved.exe",git.X64.Sha256,default);}
            catch(InvalidDataException){wrong=true;}
            check(wrong && !Directory.EnumerateFiles(root).Any(),"wrong digest leaves no partial files");
            check(await InstallerDownload.Save(exe,root,"saved.exe",digest,default)==saved && File.ReadAllText(saved)=="app",
                "copy only checked package bytes");
            try {await InstallerDownload.Save(exe,root,"saved.exe",digest,default);}
            catch(IOException){exists=true;}
            check(exists,"never overwrite a user's download");
        }
        finally
        {
            File.Delete(saved);
            File.Delete(exe);
            if(Directory.Exists(target))Directory.Delete(target);
            Directory.Delete(root);
        }
    }
}
