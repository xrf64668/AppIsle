using AppIsle.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppIsle;

public sealed partial class MainWindow
{
    readonly DispatcherTimer installClock=new(){Interval=TimeSpan.FromSeconds(1)};
    TextBlock? activityCaption,activityText,activityTime,activityReminder,activityWrite,activityRow;
    FolderChanges? folderChanges;
    InstallActivity activity;
    InstallRecord? probing;
    Grid? taskBanner;
    long nextObservation;
    bool tracking;

    // Keep only a timestamp. No file names, contents, or repeated recursive directory scans.
    sealed class FolderChanges : IDisposable
    {
        readonly FileSystemWatcher watcher;
        long last;
        public long Last=>Interlocked.Read(ref last);

        public FolderChanges(string folder)
        {
            watcher=new FileSystemWatcher(folder)
            {
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite,
                IncludeSubdirectories=true
            };
            watcher.Created+=Changed;
            watcher.Changed+=Changed;
            watcher.Renamed+=Changed;
            watcher.Error+=(_,_)=>Interlocked.Exchange(ref last,0);
            try {watcher.EnableRaisingEvents=true;}
            catch {watcher.Dispose();throw;}
        }
        void Changed(object sender,FileSystemEventArgs e)=>Interlocked.Exchange(ref last,Environment.TickCount64);
        public void Dispose()=>watcher.Dispose();
    }

    void TrackStage(InstallRecord job)
    {
        if(!job.InProgress){StopTracking();return;}
        folderChanges?.Dispose();
        folderChanges=null;
        activity=InstallActivity.Preparing;
        nextObservation=0;
        if(tracking)return;
        tracking=true;
        installClock.Tick+=InstallationTick;
        installClock.Start();
    }

    void StopTracking()
    {
        folderChanges?.Dispose();
        folderChanges=null;
        if(tracking)
        {
            tracking=false;
            installClock.Stop();
            installClock.Tick-=InstallationTick;
        }
        ClearProgressLabels();
        if(taskBanner!=null)Bar.Children.Remove(taskBanner);
        taskBanner=null;
    }

    void UpdateTaskBanner()
    {
        if(taskBanner!=null)Bar.Children.Remove(taskBanner);
        taskBanner=null;
        if(upgradeQueue!=null && CurrentPage!=UpdatesPage)
        {
            taskBanner=Pair(TrimLine(Text(queueLabel,14,true,Blue)),
                ButtonOf("查看进度",()=>Navigate(UpdatesPage),flat:true));
            Bar.Children.Insert(0,taskBanner);
            return;
        }
        if(runningJob is not {InProgress:true} job ||
            CurrentPage=="安装管理" && installTab==2 && selectedRecord==job.Id)return;
        taskBanner=Pair(TrimLine(Text(job.Name+"  ·  "+StatusName(job.Status),14,true,Blue)),
            ButtonOf("查看进度",()=>{Navigate("安装管理");ShowRecord(job);},flat:true));
        Bar.Children.Insert(0,taskBanner);
    }

    void ClearProgressLabels()
    {
        activityCaption=activityText=activityTime=activityReminder=activityWrite=activityRow=null;
    }

    void InstallationTick(object? sender,object e)
    {
        if(runningJob is not { InProgress:true } job)return;
        ShowActivity(job);
        if(job.Status==InstallStatus.Installing && Environment.TickCount64>=nextObservation)
            _=ObserveInstallation(job);
    }

    async Task ObserveInstallation(InstallRecord job)
    {
        if(!tracking || !ReferenceEquals(job,runningJob) || ReferenceEquals(probing,job))return;
        probing=job;
        try
        {
            var value=await Task.Run(()=>InstallMonitor.Observe(job,()=>App.Smoke?[]:InstalledApps.Enrich([])));
            if(!tracking || !ReferenceEquals(job,runningJob))return;
            activity=value;
            ShowActivity(job);
            if(value!=InstallActivity.Preparing && job.PlannedPath!=null)
                folderChanges??=new FolderChanges(job.PlannedPath);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { /* The installer may be replacing files. Retry without changing the recorded result. */ }
        finally
        {
            if(ReferenceEquals(probing,job))
            {
                probing=null;
                if(ReferenceEquals(job,runningJob))nextObservation=Environment.TickCount64+
                    (activity==InstallActivity.Preparing || activity==InstallActivity.Writing ? 2000 : 5000);
            }
        }
    }

    void ShowActivity(InstallRecord job)
    {
        var elapsed=DateTimeOffset.Now-(job.Started??job.Created);
        if(activityTime!=null)activityTime.Text="已用时  "+InstallMonitor.DisplayTime(elapsed);
        if(activityRow!=null)activityRow.Text=InstallMonitor.DisplayTime(elapsed);
        if(job.Status!=InstallStatus.Installing)return;
        if(activityCaption!=null)activityCaption.Text=InstallMonitor.Caption(activity,job.PackageId!=null);
        if(activityText!=null)activityText.Text=InstallMonitor.Explanation(activity,job.PackageId!=null);
        long last=folderChanges?.Last??0;
        long age=(Environment.TickCount64-last)/1000;
        if(activityWrite!=null)
        {
            activityWrite.Visibility=last==0?Visibility.Collapsed:Visibility.Visible;
            var since=age<60?$"{age} 秒":$"{age/60} 分 {age%60} 秒";
            activityWrite.Text=age<5?"目标目录刚有文件变化":$"{since}前检测到文件变化";
        }
        if(activityReminder!=null)
            activityReminder.Visibility=elapsed.TotalSeconds>=90 && (last==0 || age>=30) ? Visibility.Visible : Visibility.Collapsed;
    }

    void RunningDetails(InstallRecord record)
    {
        var card=new StackPanel{Spacing=8};
        activityTime=Text("",13,true,Blue);
        card.Children.Add(activityTime);
        if(record.Status==InstallStatus.Installing)
        {
            activityCaption=Text("",16,true);
            activityText=Text("",14);
            activityWrite=Text("",13,false,Blue);
            activityReminder=Text("如果长时间没有变化，请查看任务栏中是否有等待确认的安装窗口。",13,false,Muted);
            card.Children.Add(activityCaption);
            card.Children.Add(activityWrite);
            card.Children.Add(activityText);
            card.Children.Add(activityReminder);
        }
        else if(record.Message!=null)card.Children.Add(Text(record.Message,14));
        ShowActivity(record);
        Panel.Children.Add(new Border{Child=card,Padding=new(14),CornerRadius=new(14),Background=Surface});
        if(record.Status==InstallStatus.Installing)
        {
            DetailAction("\uE72C","立即检查进度",()=>_ = ObserveInstallation(record));
            DetailAction("\uE921","最小化到任务栏",()=>
            {
                if(AppWindow.Presenter is OverlappedPresenter presenter)presenter.Minimize();
            });
            Panel.Children.Add(Text("可以切换页面或最小化归屿，安装会继续进行。",13,false,Muted));
        }
    }
}
