using AppIsle.Core;
using Microsoft.UI.Xaml;
using System.Diagnostics;

namespace AppIsle;

internal sealed record CachePoll(Dictionary<string,CacheReport> Active,List<CacheReport> Updates);

internal static class CacheTracking
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    internal static HashSet<string> Running(IEnumerable<string> targets,CancellationToken token)
    {
        var paths=targets.ToHashSet(Same);
        var names=paths.Select(Path.GetFileNameWithoutExtension).ToHashSet(Same);
        var running=new HashSet<string>(Same);
        if(paths.Count==0)return running;
        using var current=Process.GetCurrentProcess();
        int session=current.SessionId;
        var processes=Process.GetProcesses();
        try
        {
            foreach(var process in processes)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(!names.Contains(process.ProcessName) || process.SessionId!=session ||
                        process.MainModule?.FileName is not { } path || !paths.Contains(path) || running.Contains(path))continue;
                    if(new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Fixed &&
                        InstallTicket.IsDirectPath(Path.GetDirectoryName(path)!) &&
                        !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))running.Add(path);
                }
                catch(Exception){ /* Protected or already closed processes provide no evidence. */ }
            }
        }
        finally {foreach(var process in processes)process.Dispose();}
        return running;
    }

    internal static CachePoll Poll(Entry[] apps,InstallRecord[] history,Dictionary<string,CacheReport> active,
        string? skip,bool refresh,IInstallProbe probe,CancellationToken token,
        Func<IEnumerable<string>,CancellationToken,HashSet<string>> running)
    {
        var targets=RuntimeCache.Targets(apps);
        var live=running(targets.Keys,token);
        var next=new Dictionary<string,CacheReport>(Same);
        var updates=new List<CacheReport>();
        foreach(var group in targets.GroupBy(t=>t.Value.Id,Same))
        {
            token.ThrowIfCancellationRequested();
            var app=group.First().Value;
            if(Same.Equals(app.Id,skip))continue;
            bool open=group.Any(t=>live.Contains(t.Key));
            active.TryGetValue(app.Id,out var before);
            if(!open && before==null)continue;
            if(open && !refresh && before?.Matches(app)==true && DateTimeOffset.Now-before.Updated<TimeSpan.FromSeconds(45))
            {next[app.Id]=before;continue;}
            try
            {
                var sample=RuntimeCache.Measure(app,InstallChanges.Match(app,history),before,probe,token);
                if(sample==null || !open && sample.Stamp!=before!.Stamp)continue;
                if(open)next[app.Id]=sample;
                if(before==null || !open || !sample.SameSample(before))updates.Add(sample);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){ /* Skip an incomplete registration, not the rest of the applications. */ }
        }
        return new(next,updates);
    }
}

public sealed partial class MainWindow
{
    readonly DispatcherTimer cacheClock=new(){Interval=TimeSpan.FromSeconds(15)};
    CancellationTokenSource? cacheLifetime;
    Dictionary<string,CacheReport> cacheActive=new(StringComparer.OrdinalIgnoreCase);
    Entry[]? coldCacheEntries;
    bool pollingCache;
    Action? refreshCacheDialog;
    Action? refreshCacheLabel;

    void StopCacheTracking()
    {
        cacheClock.Stop();
        cacheLifetime?.Cancel();
        cacheLifetime?.Dispose();
        cacheLifetime=null;
        cacheActive.Clear();
        coldCacheEntries=null;
    }

    void StartCacheTracking()
    {
        StopCacheTracking();
        if(!State.WatchRuntimeCache || App.Smoke || App.TestUI || readOnly || desktopClosed)return;
        cacheLifetime=new();
        cacheClock.Start();
        _=CacheAfterDelay(1500);
    }

    async Task CacheAfterDelay(int ms)
    {
        if(cacheLifetime==null)return;
        try
        {
            var token=cacheLifetime.Token;
            await Task.Delay(ms,token);
            if(!token.IsCancellationRequested)await PollCache();
        }
        catch(OperationCanceledException){}
    }

    async Task PollCache(bool refresh=false)
    {
        if(pollingCache || cacheLifetime==null || SetupBusy || updating || readOnly || desktopClosed || !State.WatchRuntimeCache)return;
        var token=cacheLifetime.Token;
        var state=State;
        var removal=state.Removal;
        int generation=scanGeneration;
        bool Current()=>!token.IsCancellationRequested && !desktopClosed && !readOnly && state==State &&
            state.WatchRuntimeCache && state.Removal==removal && !SetupBusy && !updating && generation==scanGeneration;
        pollingCache=true;
        try
        {
            if(model.Apps.Count==0 && coldCacheEntries==null)
            {
                var manual=state.Shortcuts.ToArray();
                var cold=await ShellLibrary.OnSta(()=>ShellLibrary.Read(manual).ToArray());
                if(!Current())return;
                coldCacheEntries=cold;
            }
            var apps=model.Apps.Count>0 ? model.Apps.ToArray() : coldCacheEntries!;
            var records=state.InstallHistory.ToArray();
            var active=new Dictionary<string,CacheReport>(cacheActive,StringComparer.OrdinalIgnoreCase);
            var result=await Task.Run(()=>CacheTracking.Poll(apps,records,active,removal?.App.Id,refresh,
                WindowsInstallProbe.Instance,token,CacheTracking.Running),token);
            if(!Current())return;
            if(result.Updates.Count>0)
            {
                var previous=state.CacheHistory;
                state.CacheHistory=RuntimeCache.Merge(previous,result.Updates);
                if(!Save()){state.CacheHistory=previous;return;}
            }
            cacheActive=result.Active;
            refreshCacheDialog?.Invoke();
            refreshCacheLabel?.Invoke();
        }
        catch(OperationCanceledException){}
        catch(Exception){if(refresh && Current())Notify("暂时无法读取缓存，请稍后重试。",true);}
        finally {pollingCache=false;}
    }
}
