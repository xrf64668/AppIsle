using System.Diagnostics;
using System.Runtime.InteropServices;
using AppIsle.Core;

namespace AppIsle;

// AppsFolder includes registered desktop applications and Store apps. Keep COM on an STA.
internal static class ShellLibrary
{
    public static Task<T> OnSta<T>(Func<T> read)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { done.SetResult(read()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    public static List<Entry> Read(string[] manual)
    {
        Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
        foreach (var path in manual)
        {
            bool missing = !File.Exists(path);
            entries[path] = new(path, Path.GetFileNameWithoutExtension(path), path, missing ? null : path, true)
                { Missing = missing };
        }
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            dynamic items = folder.Items();
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    string name = item.Name;
                    string id = item.Path;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) ||
                        name.StartsWith("卸载") || name.StartsWith("Uninstall ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string? target = null;
                    try { target = item.ExtendedProperty("System.Link.TargetParsingPath") as string; }
                    catch (COMException) { }
                    if (!File.Exists(target)) target = File.Exists(id) ? id : null;
                    string path = Path.IsPathFullyQualified(id) ? id : "shell:AppsFolder\\" + id;
                    entries.TryAdd(id, new(id, name, target, path));
                }
                catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException) { }
            }
        }
        catch (Exception ex) { App.Log(ex); }

        if (entries.Count <= manual.Length)
        {
            foreach (var kind in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                var dir = Environment.GetFolderPath(kind);
                if (!Directory.Exists(dir)) continue;
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var path in Directory.EnumerateFiles(dir, "*.lnk", options))
                    entries.TryAdd(path, new(path, Path.GetFileNameWithoutExtension(path), null, path));
            }
        }
        var launchers = entries.Values.OrderByDescending(a => a.Product != null)
            .ThenByDescending(a => a.SuggestedGroup != "未分组")
            .ThenBy(a => a.Name).ToList();
        return InstalledApps.Enrich(launchers);
    }

    public static void Start(Entry app)
    {
        if (!app.CanOpen) throw new InvalidOperationException("没有可用的启动入口。");
        if (app.Manual || Path.IsPathFullyQualified(app.Key))
        {
            if (!File.Exists(app.Key)) throw new FileNotFoundException("应用已移动，请刷新应用库。");
            Process.Start(new ProcessStartInfo(app.Key) { UseShellExecute = true });
        }
        else
        {
            var launch = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            launch.ArgumentList.Add("shell:AppsFolder\\" + app.Key);
            Process.Start(launch);
        }
    }

    public static void OpenSite(Uri site)
    {
        if (site.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("仅允许 HTTPS 页面。");
        Process.Start(new ProcessStartInfo(site.AbsoluteUri) { UseShellExecute = true });
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(System.Drawing.Size size, uint flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string name, IntPtr context, in Guid guid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern int GetObjectW(IntPtr obj, int size, out BitmapData data);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint count,
        [Out] byte[] pixels, ref BitmapInfo info, uint usage);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapData { public int Type, Width, Height, RowSize; public ushort Planes, Bits; public IntPtr Address; }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPixels, YPixels;
        public uint Used, Important;
    }
    internal record Pixels(int Width, int Height, byte[] Buffer);

    public static Pixels? Icon(string? path)
    {
        if (path == null || SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory) < 0)
            return null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            if (factory.GetImage(new(96,96), 0x04, out bitmap) < 0 ||
                GetObjectW(bitmap, Marshal.SizeOf<BitmapData>(), out var data) == 0 ||
                data.Width is < 1 or > 512 || data.Height is < 1 or > 512) return null;
            var info = new BitmapInfo { Size = 40, Width = data.Width, Height = -data.Height, Planes = 1, Bits = 32 };
            var result = new byte[data.Width * data.Height * 4];
            var dc = GetDC(IntPtr.Zero);
            try
            {
                if (GetDIBits(dc, bitmap, 0, (uint)data.Height, result, ref info, 0) == 0) return null;
                return new(data.Width, data.Height, result);
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            Marshal.ReleaseComObject(factory);
        }
    }
}
