using AppIsle.Core;
using System.Text.Json;

static class InstallChecks
{
    public static void Run(Action<bool,string> check)
    {
        var python=Catalog.ById("Python")!;
        var code=Catalog.ById("VSCode")!;
        check(Catalog.All.Count>=50 && Catalog.Categories.Count==8,"catalog breadth");
        check(Catalog.All.DistinctBy(p=>p.Folder,StringComparer.OrdinalIgnoreCase).Count()==Catalog.All.Count &&
            Catalog.All.DistinctBy(p=>p.Name).Count()==Catalog.All.Count,"unique product keys and titles");
        check(Catalog.Categories.ToHashSet().SetEquals(Catalog.All.Select(p=>p.Category)),"complete category labels");
        check(Catalog.Search("python 官网").First()==python && Catalog.Search("python.org").Single()==python,
            "publisher suffix and domain search");
        check(Catalog.Search("vscode官方下载").Single()==code && Catalog.Search("编辑器 写代码").Contains(code),
            "keyword intersection and exact alias");
        check(Catalog.Search("C++").Single().Folder=="VisualStudio" &&
            Catalog.Search("C#").Any(p=>p.Folder=="dotnet"),"punctuation in language names");
        check(!Catalog.Search("www.python.org.evil.example").Any() && Catalog.ById("python.org")==null,
            "arbitrary URLs have no authority");
        check(Catalog.Search("Python","开发环境").Single()==python &&
            Catalog.Search("Python","开发工具").Single().Folder=="PyCharm","runtime and IDE separation");
        check(Catalog.Search("解压 文件").Count()>=2 && Catalog.Search("录屏").Count()>=2,"common use cases");
        check(!Catalog.Search("开发工具").Contains(python),"do not leak library grouping into discovery");
        check(Catalog.All.All(p=>Catalog.ForName(p.Name)==p && Catalog.ById(p.Folder)==p),"publisher identity round trips");

        var folder=Directory.CreateTempSubdirectory("appisle-rules-").FullName;
        var db=Path.Combine(folder,"test.db");
        try
        {
            var state=JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(new {InstallRoot=folder}))!;
            var original=InstallPaths.Resolve(state,python);
            check(original.Path==Path.Combine(folder,"Python") && state.InstallHistory.Count==0,"legacy root preserved");
            check(InstallPaths.Resolve(new(),code).Path==null,"default is installer controlled");
            state.CategoryRoots[python.Category]=AppContext.BaseDirectory;
            check(InstallPaths.Resolve(state,python).Path==Path.Combine(AppContext.BaseDirectory,"Python") &&
                InstallPaths.Resolve(state,code).Root==folder,"category priority and scope");
            state.ProductRules["Python"]=new(null,"Python SDK");
            check(InstallPaths.Resolve(state,python).Path==Path.Combine(AppContext.BaseDirectory,"Python SDK"),
                "custom leaf inherits category");
            state.ProductRules["Python"]=new(Path.GetTempPath(),"Python SDK");
            var plan=InstallPaths.Resolve(state,python);
            check(plan.Path==Path.Combine(Path.GetTempPath(),"Python SDK"),"specific root wins");
            state.ProductRules["Python"]=new(Path.Combine(folder,"missing"),"Python");
            check(InstallPaths.Resolve(state,python) is {Path:null,Error:not null},"missing override never redirects");
            state.ProductRules.Remove("Python");
            state.CategoryRoots.Remove(python.Category);
            check(InstallPaths.Resolve(state,python)==original,"removing rules restores default");
            foreach(var value in new[]{"..",".",@"..\escape","one/two","foo:bar","PRN.txt","LPT1","AUX","a."," b"," ","COM1.txt","*" })
            {
                bool rejected=false;
                try {InstallPaths.Target(folder,value);}
                catch(ArgumentException){rejected=true;}
                check(rejected,"reject invalid folder at index "+value.Length);
            }
            check(new[]{"relative",@"\\server\share","//host/share"}.All(root=>
            {
                try { InstallPaths.ValidateRoot(root);return false; }
                catch(ArgumentException){return true;}
            }),"reject network and relative roots");
            check(!Directory.EnumerateFileSystemEntries(folder).Any(),"rule previews do not write files");

            static Product? Identify(string title)=>InstallJournal.Identify(new Entry("k","unrelated",null)
                {Install=new("id",title)});
            check(Identify("Python 3.13.7 (64-bit)")==python && Identify("Microsoft Visual Studio Code (User)")==code,
                "versioned installer names");
            check(Identify("7-Zip 25.01 (x64)")?.Folder=="7-Zip" && Identify("Mozilla Firefox (x64 zh-CN)")?.Folder=="Firefox",
                "architecture and locale labels");
            check(Identify("Python 3.13.7 Tools")==null && Identify("Python Launcher")==null &&
                InstallJournal.Identify(new Entry("k","Python",null))==null,"related components and shortcuts ignored");
            var prior=new Installation("v1","Python","3.12",Location:folder);
            var other=new Installation("v2","Git","2.51");
            var imported=InstallJournal.Import(prior with {Publisher="Example", Installed=new(2026,1,2)});
            check(imported.ProductId==python.Folder && imported.ActualPath==folder && imported.PlannedPath==null &&
                imported.Status==InstallStatus.Imported && imported.Registered?.Day==2 && imported.Publisher=="Example",
                "import copies Windows metadata without inventing a plan");
            var unknownApp=InstallJournal.Import(new("unlisted","https://example.org"));
            check(unknownApp.ProductId.Length==0 && unknownApp.Domain.Length==0 &&
                Catalog.ById(unknownApp.ProductId)==null,"unlisted import cannot open a website");
            check(InstallJournal.AlreadyImported(imported with { Id=Guid.NewGuid() },[imported]) &&
                !InstallJournal.AlreadyImported(imported with {Version="3.14"},[imported]),"block duplicate snapshots only");
            var pending=InstallJournal.Create(python,original,[prior,other]);
            check(pending.Before.Length==1 && pending.Domain==python.Site.Host && pending.PathMatches==null &&
                pending.Status==InstallStatus.Pending,"record stores only its own baseline");
            check(InstallJournal.Review(pending,[prior,other])==pending &&
                InstallJournal.Review(pending,[])==pending,"unchanged or removed installation stays pending");
            check(InstallJournal.Review(pending,[prior with {Version=null}])==pending,"missing version is not a change");
            var candidate=prior with {Id="new",Location=original.Path+Path.DirectorySeparatorChar};
            var installed=InstallJournal.Review(pending,[prior,candidate]);
            check(installed.Status==InstallStatus.Detected && installed.PathMatches==true &&
                installed.Finished!=null && installed.Before.Length==0,"detect a single new identity");
            var changed=InstallJournal.Review(pending,[prior with {Version="3.13"}]);
            check(changed.Version=="3.13" && changed.PathMatches==false,"version change and path mismatch");
            check(InstallJournal.Review(pending,[candidate,prior with {Version="3.13"}])==pending,"ambiguous changes stay pending");
            var unknown=InstallJournal.Create(code,null,[]);
            var confirmed=unknown.Finish(InstallStatus.Confirmed);
            check(confirmed.PathMatches==null && confirmed.ActualPath==null && confirmed.PlannedPath==null,
                "manual confirmation does not invent locations");
            var cancelled=pending.Finish(InstallStatus.Cancelled,folder,"3.12");
            check(cancelled.ActualPath==null && cancelled.Version==null && InstallJournal.Review(cancelled,[candidate])==cancelled,
                "cancelled plan never becomes detected");
            bool blocked=false;
            try {confirmed.Finish(InstallStatus.Cancelled);}
            catch(InvalidOperationException){blocked=true;}
            check(blocked,"completed record cannot be rewritten");
            state.CategoryRoots[python.Category]=Path.GetTempPath();
            state.ProductRules[python.Folder]=new(null,"My SDK");
            state.SavedProducts.Add(code.Folder);
            state.InstallHistory=[pending,confirmed,installed,cancelled];
            var store=new LibraryStore(db);
            store.Save(state);
            var reload=new LibraryStore(db).Load();
            check(reload.InstallHistory[0].PlannedPath==original.Path && InstallPaths.Resolve(reload,python).Path!=original.Path,
                "rules never rewrite history");
            check(reload.SavedProducts.Contains(code.Folder) && reload.InstallHistory.Count==4 &&
                InstallJournal.Review(reload.InstallHistory[0],[prior]).Status==InstallStatus.Pending &&
                reload.InstallHistory[2].PathMatches==true,"catalog and journal persist across restarts");
            state.ProductRules[code.Folder]=new(folder,"test.db");
            check(InstallPaths.Resolve(state,code).Path==null,"existing file blocks a directory");
        }
        finally
        {
            File.Delete(db);
            Directory.Delete(folder);
        }
    }
}
