using AppIsle.Core;
using System.Security.Cryptography;
using System.Text.Json;

static class DownloadChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        check(OnlineCatalog.SearchTerms(" 谷歌浏览器官网下载  ")==("Google Chrome","Google.Chrome") &&
            OnlineCatalog.SearchTerms("火狐 官网")==("Firefox","Mozilla.Firefox"),"local browser names resolve to publisher IDs");
        check(OnlineCatalog.SearchTerms("微信电脑版官方下载")==("Tencent.WeChat","Tencent.WeChat") &&
            OnlineCatalog.SearchTerms("腾讯QQ下载").PreferredId=="Tencent.QQ","localized communication apps");
        check(OnlineCatalog.SearchTerms("WizTree 下载")==("WizTree",null) &&
            OnlineCatalog.SearchTerms("Git.Git")==("Git.Git",null),"unlisted apps and package IDs pass through");
        check(OnlineCatalog.SearchTerms("浏览器").PreferredId==null && Catalog.ForName("谷歌浏览器")==null &&
            Catalog.Search("微软浏览器官网").First().Folder=="Edge","aliases cannot assign publisher identity to installed files");
        check(JsonSerializer.Deserialize<Preferences>("{}") is {Downloads.Count:0,DownloadFolder:""},"upgrade defaults");
        var folder=Directory.CreateTempSubdirectory("appisle-download-checks-").FullName;
        var db=Path.Combine(folder,"test.db");
        var path=Path.Combine(folder,"sample package.msi");
        check(LocalInstaller.Identify(".exe","MZ Inno Setup Setup Data (6.2)"u8)=="Inno Setup" &&
            LocalInstaller.Identify(".exe",[77,90,239,190,173,222,.."NullsoftInst"u8])=="NSIS","identify local installer hints without execution");
        check(LocalInstaller.Identify(".zip","PK\u0003\u0004data"u8).StartsWith("ZIP") &&
            LocalInstaller.Identify(".exe","PK\u0003\u0004data"u8).Contains("未确认"),"mismatched file names do not authorize installation");
        byte[] data=[1,2,3,4,5];
        string digest=Convert.ToHexString(SHA256.HashData(data));
        var package=new PackageDetails(new("Test.Sample","Sample","1.0"),"Example",new("https://example.org/"),
            null,"msi",new("https://cdn.example.org/file.msi?transient=value"),digest,true);
        try
        {
            File.WriteAllBytes(path,data);
            var unknown=await LocalInstaller.Inspect(path,default);
            check(unknown.Known==null && unknown.Digest==digest && unknown.Kind.Contains("未确认"),
                "a local file outside pinned payloads can only be inspected");
            var record=DownloadHistory.Saved(package.ToProduct(),path,package,null);
            check(DownloadHistory.Occupied(folder,Path.GetFileName(path)) && !DownloadHistory.Occupied(folder,package.DownloadName)
                && package.DownloadName=="Test.Sample-1.0-"+OnlineCatalog.ArchitectureName+".msi",
                "check the final package name before downloading");
            check(record is {Bytes:5,Host:"cdn.example.org",PackageId:"Test.Sample"} &&
                !JsonSerializer.Serialize(record).Contains("transient"),"no temporary download URLs retained");
            var copy=record with {Id=Guid.NewGuid(),FilePath=path.ToUpperInvariant()};
            check(DownloadHistory.Add([record],copy).Single()==copy,"replace duplicate Windows paths");
            var history=Enumerable.Range(1,150).Select(n=>record with {Id=Guid.NewGuid(),FilePath=path+n});
            var recent=DownloadHistory.Add(history,record);
            check(recent.Count==DownloadHistory.Limit && recent[0]==record,"bound history, newest first");
            var store=new LibraryStore(db);
            var state=store.Load();
            state.DownloadFolder=DownloadHistory.ValidateFolder(folder);
            state.Downloads=[record];
            store.Save(state);
            state=store.Load();
            check(state.DownloadFolder==folder && state.Downloads.Single()==record && state.InstallRoot=="",
                "independent download folder and history persist");
            check(await DownloadHistory.Check(record,default)==DownloadCheck.Match,"saved digest matches");
            var modified=File.GetLastWriteTimeUtc(path);
            File.WriteAllBytes(path,[1,2,3,4,0]);
            File.SetLastWriteTimeUtc(path,modified);
            check(await DownloadHistory.Check(record,default)==DownloadCheck.Mismatch,"detect same-size replacement with unchanged time");
            check(await DownloadHistory.Check(record with {FilePath="relative.exe"},default)==DownloadCheck.Unavailable &&
                await DownloadHistory.Check(record with {FilePath=db},default)==DownloadCheck.Unavailable &&
                await DownloadHistory.Check(record with {Sha256="?"},default)==DownloadCheck.Unavailable,
                "reject relative paths, unrelated files and invalid hashes");
            bool cancelled=false;
            try {await DownloadHistory.Check(record,new CancellationToken(true));}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled,"cancel a recheck");
            using(var locked=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                check(await DownloadHistory.Check(record,default)==DownloadCheck.Unavailable,"locked package is not a mismatch");
            state.Downloads.Clear();
            store.Save(state);
            check(store.Load().Downloads.Count==0 && File.Exists(path),"clear history without removing files");
            File.Delete(path);
            check(await DownloadHistory.Check(record,default)==DownloadCheck.Missing,"missing package");
            var unavailable=record with {FilePath=Path.Combine(folder,"not-present","app.exe")};
            check(await DownloadHistory.Check(unavailable,default)==DownloadCheck.Unavailable,"unavailable directory");
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
            Directory.Delete(folder);
        }
    }
}
