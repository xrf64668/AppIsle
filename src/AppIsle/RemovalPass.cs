using AppIsle.Core;

namespace AppIsle;

internal sealed class RemovalPass(List<Residue> first,List<Residue> latest)
{
    public static async Task<RemovalPass> Twice(Func<CancellationToken,Task<List<Residue>>> read,
        Action<List<Residue>> captured,TimeSpan delay,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var one=await read(token);
        token.ThrowIfCancellationRequested();
        captured(one);
        await Task.Delay(delay,token);
        token.ThrowIfCancellationRequested();
        var two=await read(token);
        token.ThrowIfCancellationRequested();
        return new(one,two);
    }

    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    readonly Dictionary<string,Residue> original=first.ToDictionary(r=>r.Path,Same);
    public List<Residue> Items {get;}=latest;
    public int Gone {get;}=first.Select(r=>r.Path).Except(latest.Select(r=>r.Path),Same).Count();
    public int Added=>Items.Count(item=>!original.ContainsKey(item.Path));
    public int Changed=>Items.Count(item=>original.TryGetValue(item.Path,out var before) && before!=item);
    public string? Label(Residue item)=>!original.TryGetValue(item.Path,out var before)?"新发现":
        before!=item?"已变化":null;
    public string Summary=>$"本次发现 {Items.Count} 项  ·  新发现 {Added}  ·  已变化 {Changed}  ·  未再发现 {Gone}";
}

public sealed partial class MainWindow
{
    RemovalReview? scanningRemoval;
    CancellationTokenSource? removalLifetime;
    List<Residue>? removalBaseline;
    RemovalPass? latestPass;
    Action? refreshRemoval;
    string? removalPhase;

    void StopRemovalScan()
    {
        removalLifetime?.Cancel();
        removalLifetime?.Dispose();
        removalLifetime=null;
        scanningRemoval=null;
        removalPhase=null;
        removalBaseline=null;
        latestPass=null;
        refreshRemoval=null;
    }

    // Re-read the inventory each time. Reinstall, a detached history entry or an offline
    // drive invalidates the pass. No scheduled task is allowed to clean anything.
    async Task<List<Residue>> ReadResidue(RemovalReview review,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state=State;
        var manual=state.Shortcuts.ToArray();
        var tracked=review.Tracked(state.InstallHistory);
        var runtime=review.Runtime(state);
        var entries=await ShellLibrary.OnSta(()=>ShellLibrary.Read(manual));
        token.ThrowIfCancellationRequested();
        var list=await Task.Run(()=>RemovalScan.Find(review,entries,tracked,runtime:runtime),token);
        token.ThrowIfCancellationRequested();
        if(desktopClosed || readOnly || state!=State || state.Removal!=review ||
            tracked!=review.Tracked(state.InstallHistory) || runtime!=review.Runtime(state))
            throw new InvalidOperationException("卸载记录发生变化，请重新扫描。");
        return list;
    }

    void StartRemovalScan(RemovalReview review)
    {
        if(scanningRemoval==review || !review.Reviewed || State.Removal!=review || desktopClosed ||
            App.Smoke || App.TestUI || readOnly || SetupBusy || updating)return;
        StopRemovalScan();
        scanningRemoval=review;
        removalLifetime=new();
        _=ObserveRemoval(review,removalLifetime.Token);
    }

    async Task ObserveRemoval(RemovalReview review,CancellationToken token)
    {
        try
        {
            latestPass=await RemovalPass.Twice(ct=>
            {
                if(SetupBusy || updating)throw new InvalidOperationException();
                removalPhase=removalBaseline==null?"首次扫描中":"二次扫描中";
                refreshRemoval?.Invoke();
                return ReadResidue(review,ct);
            },first=>
            {
                removalBaseline=first;
                removalPhase=first.Count==0?"初查结束 · 等待复查":$"初查 {first.Count} 项 · 等待复查";
                refreshRemoval?.Invoke();
            },TimeSpan.FromSeconds(5),token);
            removalPhase=null;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){return;}
        catch(Exception)
        {
            if(token.IsCancellationRequested)return;
            removalPhase=null;
            latestPass=null;
        }
        if(!token.IsCancellationRequested)refreshRemoval?.Invoke();
    }

    void FinishReview(RemovalReview review)
    {
        if(State.Removal!=review)return;
        State.Removal=null;
        if(!Save())State.Removal=review;
        else StopRemovalScan();
    }
}
