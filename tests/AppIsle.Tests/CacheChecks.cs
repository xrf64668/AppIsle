using AppIsle.Core;
using System.Text.Json;

static class CacheChecks
{
    public static void Run(Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("AppIsle-Runtime-").FullName;
        var probe=new TestProbe(temp);
        var local=Directory.CreateDirectory(probe.Base(TraceArea.Local)).FullName;
        var roaming=Directory.CreateDirectory(probe.Base(TraceArea.Roaming)).FullName;
        var appData=Directory.CreateDirectory(Path.Combine(local,"Canvas")).FullName;
        var cache=Directory.CreateDirectory(Path.Combine(appData,"Cache")).FullName;
        var nested=Directory.CreateDirectory(Path.Combine(cache,"v1")).FullName;
        var file=Path.Combine(nested,"private-name.txt");
        var outside=Path.Combine(appData,"my-document.txt");
        var program=Path.Combine(temp,"Editor");
        var exe=Path.Combine(program,"Canvas.exe");
        var app=new Installation("user:Canvas","Canvas","2.3","Example",Location:program,Icon:exe);
        var entry=new Entry("canvas","Canvas",exe){Install=app};
        var settings=JsonSerializer.Deserialize<Preferences>("{}")!;
        try
        {
            check(!settings.WatchRuntimeCache && settings.CacheHistory.Count==0,"runtime collection opt-in even after upgrade");
            check(RuntimeCache.Targets([entry]).Single().Key==exe,"path and registration matched exactly");
            check(RuntimeCache.Targets([entry with {Target=Path.Combine(temp,"EditorOld","Canvas.exe"),Install=app with {Icon=null}}]).Count==0,
                "same executable name in a sibling directory does not match");
            check(RuntimeCache.Targets([entry,entry with {Install=app with {Id="second"}}]).Count==0,
                "ambiguous executable never attributed");
            check(RuntimeCache.Targets([entry with {Install=app with {PackageFamily="Store"}},
                entry with {SystemPackage=true},entry with {Install=null},entry with {Install=app with {Publisher=null}}]).Count==0,
                "system, packaged and unidentified apps not monitored");
            check(RuntimeCache.Targets([entry with {Target=null,InstallOnly=true}]).ContainsKey(exe),
                "registered executable supports direct launch outside AppIsle");
            File.WriteAllBytes(file,[1,2,3]);
            File.WriteAllBytes(outside,[1,2,3,4,5,6]);
            var before=RuntimeCache.Measure(app,null,null,probe,default)!;
            check(before is {Partial:false,Bytes:3,Change:0} && before.Folders.Single() is {Kind:"Cache",Files:1},
                "nested cache totals exclude adjacent personal files");
            File.WriteAllBytes(file,[1,2,3,4,5]);
            var after=RuntimeCache.Measure(app,null,before,probe,default)!;
            check(after is {Bytes:5,Change:2} && !before.SameSample(after),"session growth measured from first sample");
            check(after.SameSample(RuntimeCache.Measure(app,null,after,probe,default)!),
                "unchanged totals do not need another persistence write");
            var partial=RuntimeCache.Measure(app,null,before,probe,default,limit:1)!;
            check(partial.Partial && partial.Change==null,"bounded scan reports partial totals without misleading delta");
            settings.WatchRuntimeCache=true;
            settings.CacheHistory=RuntimeCache.Merge([before],[after]);
            var text=JsonSerializer.Serialize(settings);
            check(!text.Contains("private-name") && !text.Contains("my-document") && !text.Contains("Canvas.exe") &&
                JsonSerializer.Deserialize<Preferences>(text)!.CacheHistory.Single().Bytes==5,
                "latest aggregate survives serialization without file or executable paths");
            var review=new RemovalReview(app,[],exe,true,true){CacheStamp=probe.Stamp};
            check(review.Runtime(settings)==after && (review with {CacheStamp=probe.Stamp+1}).Runtime(settings)==null &&
                (review with {App=app with {Version="3"}}).Runtime(settings)==null,
                "runtime evidence bound to the exact pre-uninstall registration");
            settings.WatchRuntimeCache=false;
            check(review.Runtime(settings)==null,"disabled tracking cannot supply evidence");
            File.Delete(file);
            var smaller=RuntimeCache.Measure(app,null,after,probe,default)!;
            check(smaller is {Change:-3,Bytes:0},"cache shrink reflected without deleting the user folder");
            probe.Stamp++;
            check(RuntimeCache.Measure(app,null,after,probe,default)?.Change==0,"reinstall resets baseline");
            probe.Stamp=0;
            check(RuntimeCache.Measure(app,null,after,probe,default)==null,"missing registration stops sampling");
            bool cancelled=false;
            try {RuntimeCache.Measure(app,null,null,probe,new CancellationToken(true));}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled,"samples respect cancellation");
            check(RuntimeCache.Merge([],Enumerable.Range(0,150).Select(i=>after with {Id=i.ToString()})).Count==100,
                "bounded runtime history");
        }
        finally
        {
            File.Delete(file);
            File.Delete(outside);
            foreach(var folder in new[]{nested,cache,appData,local,roaming,temp})Directory.Delete(folder);
        }
    }
}
