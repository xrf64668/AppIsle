using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace AppIsle;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            VelopackApp.Build().Run();
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App();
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
    public static readonly string DataPath = Smoke
        ? Path.Combine(Path.GetTempPath(), $"AppIsle-test-{Environment.ProcessId}")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppIsle", "UserData");

    private MainWindow? window;

    public App()
    {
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
    }
}
