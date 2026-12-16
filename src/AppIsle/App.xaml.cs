using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;
using Microsoft.UI.Windowing;
using System.Security.Principal;

namespace AppIsle;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            VelopackApp.Build().Run();
            // Keep Velopack's maintenance callbacks ahead of single-instance activation.
            using var identity = WindowsIdentity.GetCurrent();
            using var activation = new EventWaitHandle(false, EventResetMode.AutoReset,
                App.Smoke ? null : $@"Local\AppIsle.Activate.{identity.User!.Value}.{(App.TestUI ? "test" : "main")}", out bool primary);
            if (!primary)
            {
                activation.Set();
                return 0;
            }
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App(activation);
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
    private RegisteredWaitHandle? registration;

    internal App(EventWaitHandle activation)
    {
        this.activation = activation;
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
        window.Activate();
        if (Smoke) return;
        var queue = window.DispatcherQueue;
        registration = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => queue.TryEnqueue(() =>
        {
            if (window == null) return;
            if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            window.Activate();
            window.AppWindow.Show(true);
        }), null, Timeout.Infinite, false);
        window.Closed += (_, _) =>
        {
            registration.Unregister(null);
            window = null;
        };
    }
}
