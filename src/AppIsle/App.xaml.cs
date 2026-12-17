using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;
using AppIsle.Core;
using System.Security.Principal;

namespace AppIsle;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            VelopackApp.Build().OnBeforeUninstallFastCallback(_=>DesktopIntegration.Uninstall()).Run();
            // Keep Velopack's maintenance callbacks ahead of single-instance activation.
            using var identity = WindowsIdentity.GetCurrent();
            var channel=$"AppIsle.Inspect.{identity.User!.Value}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
            var file=DesktopLaunch.FileArgument(args);
            var background=args is ["--background"];
            using var activation = new EventWaitHandle(false, EventResetMode.AutoReset,
                App.Smoke ? null : $@"Local\AppIsle.Activate.{identity.User!.Value}.{(App.TestUI ? "test" : "main")}", out bool primary);
            if (!primary)
            {
                if(background)return 0;
                if(file==null || !InstallerActivation.Send(channel,file).GetAwaiter().GetResult())activation.Set();
                return 0;
            }
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App(activation,channel,file,background);
            });
            return Environment.ExitCode;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return 1;
        }
    }
}

public partial class App : Application
{
    public static bool Smoke => Environment.GetCommandLineArgs().Contains("--smoke-test");
    internal static bool TestUI => Environment.GetCommandLineArgs().Contains("--test-ui");
    public static readonly string DataPath = Smoke || TestUI
        ? Directory.CreateTempSubdirectory($"AppIsle-test-{Environment.ProcessId}-").FullName
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppIsle", "UserData");

    private MainWindow? window;

    private readonly EventWaitHandle activation;
    private readonly string channel;
    private readonly string? file;
    private readonly bool background;
    private readonly CancellationTokenSource stop=new();
    private RegisteredWaitHandle? registration;

    internal App(EventWaitHandle activation,string channel,string? file,bool background)
    {
        this.activation = activation;
        this.channel=channel;
        this.file=file;
        this.background=background;
        InitializeComponent();
        UnhandledException += (_, e) => Log(e.Exception);
    }

    internal static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(DataPath);
            File.WriteAllText(Path.Combine(DataPath, "last-error.txt"), ex.ToString());
            Console.Error.WriteLine(ex);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.StartDesktop(background,file);
        if (Smoke) return;
        var queue = window.DispatcherQueue;
        if(!TestUI)_=InstallerActivation.Listen(channel,path=>queue.TryEnqueue(()=>window?.OpenDesktop(path)),stop.Token);
        registration = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => queue.TryEnqueue(()=>window?.OpenDesktop()), null, Timeout.Infinite, false);
        window.Closed += (_, _) =>
        {
            registration.Unregister(null);
            stop.Cancel();
            window = null;
        };
    }
}
