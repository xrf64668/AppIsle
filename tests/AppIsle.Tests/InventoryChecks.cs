using AppIsle.Core;

static class InventoryChecks
{
    public static void Run(Action<bool,string> check)
    {
        var state=new Preferences();
        var root=Path.GetFullPath("test-suite");
        string executable=Path.Combine(root,"editor.exe");
        var launcher=new Entry("legacy-key","Editor",executable);
        var info=new Installation("suite","Editor (User)","3.5","Acme",root,executable,
            Installation.SizeInBytes("2048"),new DateOnly(2026,2,18));
        var second=new Installation("second","Reader",Bytes:4096,Installed:new DateOnly(2022,12,1));
        var pack=new Entry("package!app","Calendar",null)
            {Install=new Installation("package","Calendar",PackageFamily:"package")};
        var stale=new Entry("missing","Old",executable,Manual:true){Missing=true};
        var apps=Inventory.Merge([launcher,pack,stale],[info,info,second]);
        var editor=apps.Single(a=>a.Key==launcher.Key);
        var reader=apps.Single(a=>a.Name=="Reader");
        check(apps.Count==4 && editor.Install==info && editor.CanOpen,"merge by executable and preserve launcher identity");
        check(apps.Single(a=>a.Key==pack.Key).Install==pack.Install,"package identity takes precedence");
        check(reader.InstallOnly && !reader.CanOpen && reader.Target==null,"installation record is never a launch command");
        check(stale.Missing && !stale.CanOpen,"missing manual entry remains manageable");
        check(Inventory.Merge([launcher],[info with {Icon=null}]).Single().Install==info with {Icon=null},
            "recognized display suffix matches within install directory");
        check(Inventory.Merge([launcher],[info with {Location=root+"-second",Icon=null}]).Count==2,
            "directory boundary prevents false joins");
        check(Inventory.Merge([launcher],[info,info with {Id="other"}]).Count==3,"ambiguous installations stay separate");
        check(Inventory.Merge([launcher,launcher with {Key="two"}],[info]).Count==3,"ambiguous launchers stay separate");
        check(Inventory.Merge([launcher with {Manual=true}],[info with {Icon=null,Location=null}]).Count==2,
            "manual executable cannot match by title alone");
        check(Installation.ParseDate("20260301")==new DateOnly(2026,3,1) && Installation.ParseDate("20260230")==null
            && Installation.ParseDate("19700101")==null,"parse reliable install dates only");
        check(Installation.SizeInBytes("0")==null && Installation.SizeInBytes("-1")==null &&
            Installation.SizeInBytes(long.MaxValue.ToString())==null && info.Bytes==2097152,"bounded estimated sizes");
        check(Installation.FormatSize(null)=="未提供","unknown size is distinct from zero");

        var now=new DateTimeOffset(2026,3,1,12,0,0,TimeSpan.Zero);
        List<Entry> View(LibraryQuery filter,string text="",string? group=null) => filter.Apply(apps,state,group,text,now);
        check(View(new(AppScope.Installed)).Count==3 && View(new(AppScope.Launchable)).Count==2,"installation and launch filters");
        check(View(new(Source:"Windows 应用包")).Single()==pack && View(new(Source:"手动添加")).Single()==stale,
            "source filters");
        check(View(new(Status:AppStatus.RecordOnly)).Single()==reader && View(new(Status:AppStatus.Missing)).Single()==stale,
            "record and offline filters");
        check(View(new(Status:AppStatus.Recent)).Single()==editor,"recent dates exclude unknown records");
        check(View(new(Order:AppOrder.Size)).Take(2).SequenceEqual([editor,reader]),"size sorting puts missing values last");
        check(View(new(Order:AppOrder.Installed)).Take(2).SequenceEqual([editor,reader]),"recent install sorting");
        state.Assignments[editor.Key]="开发工具";
        check(View(new(AppScope.Installed,Source:"桌面软件"),"acme","开发工具").Single()==editor &&
            View(new(),"3.5").Single()==editor,"combine publisher, version and group search");
        check(View(new(Status:AppStatus.Ungrouped)).Count==3,"exclude assigned apps from ungrouped filter");
        state.SeedSpaces(apps);
        check(state.Spaces.SelectMany(w=>w.Tiles).All(t=>t.Key!=stale.Key && t.Key!=reader.Key),
            "unlaunchable rows never seed tiles");
        state.Spaces[0].Pin(editor.Key);
        check(View(new(Status:AppStatus.Pinned)).Contains(editor),"pinned filter");
        state.Record(reader);state.Record(stale);
        check(state.LastLaunch.Count==0 && View(new(Status:AppStatus.Inactive)).Count==0,"unknown activity is not inactivity");
        state.Record(editor);state.Record(pack);
        state.LastLaunch[editor.Key]=now.AddDays(-31);
        state.LastLaunch[pack.Key]=now.AddDays(-2);
        check(View(new(Status:AppStatus.Inactive)).Single()==editor && View(new(Order:AppOrder.LastLaunch))[0]==pack,
            "inactive threshold uses recorded launches");
        state.SetRecording(false);state.Record(pack);
        check(state.LastLaunch.Count==0 && state.Launches.Count==0,"privacy toggle clears both time and counts");

        var selection=new LibrarySelection();
        selection.Select(apps,editor,false,false,null);
        selection.Select(apps,stale,true,false,null);
        check(selection.Keys.SetEquals([editor.Key,pack.Key,stale.Key]),"shift selects contiguous rows");
        selection.Select(apps,pack,false,true,null);
        check(selection.Keys.SetEquals([editor.Key,stale.Key]),"toggle without losing remaining selection");
        selection.All([pack,reader]);
        check(selection.Keys.SetEquals([pack.Key,reader.Key]),"select all stays inside visible results");
        var fileOnly=new Entry("local","Sample",executable,Manual:true){FileVersion="6.2",Company="File Publisher"};
        check(fileOnly.Install==null && fileOnly.CanOpen && state.Matches(fileOnly,"File Publisher") &&
            state.Matches(fileOnly,"6.2"),"file metadata is searchable without inventing an install record");
        var byDrive=launcher with {Install=info with {Location="X:"+Path.DirectorySeparatorChar+"Apps"}};
        check(new LibraryQuery(Drive:"X:").Apply([pack,byDrive],state,null,"",now).Single()==byDrive,"disk filter excludes unknown locations");
        var csv=LibraryExport.Csv([editor,reader with {Name="=1+1,\"test\""}],state).ToArray();
        check(csv.Length==3 && !csv[1].Contains(root) && !csv[1].Contains(editor.Key),"export omits local paths and keys");
        check(csv[2].StartsWith("\"'=1+1,\"\"test\"\"\""),"CSV escapes quoted text and formula prefixes");
    }
}
