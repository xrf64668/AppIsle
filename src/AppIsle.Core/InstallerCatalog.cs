using System.Runtime.InteropServices;

namespace AppIsle.Core;

// Pin both payloads and the corresponding command line for every supported version.
// Hash references and upgrade checks are documented in docs/installer-sources.md.
public sealed record Payload(string Url, string Sha256);
public sealed record Installer(string ProductId, string Version, string Executable, string Cdn, Payload X64, Payload Arm64)
{
    public bool Machine => ProductId=="7-Zip";
    public string Scope => Machine?"所有用户 · 需要管理员确认":"当前用户";
    public Payload? For(Architecture arch) => arch switch
    {
        Architecture.X64=>X64, Architecture.Arm64=>Arm64, _=>null
    };

    public bool Allows(Uri uri, Payload payload) => uri.IsAbsoluteUri && uri.Scheme=="https" &&
        uri.IsDefaultPort && uri.UserInfo.Length==0 &&
        (uri.AbsoluteUri==payload.Url || (Cdn.Length>0 && uri.IdnHost==Cdn));

    // Invoke the EXE directly, never through cmd.exe, a script or a command read from user data.
    public string Arguments(string target)
    {
        if(!Path.IsPathFullyQualified(target) || target.Any(char.IsControl) ||
           target.IndexOfAny(['"','%'])>=0 || Path.EndsInDirectorySeparator(target))
            throw new ArgumentException("安装路径包含无法传递给安装器的字符。");
        return ProductId switch
        {
            "7-Zip" => $"/S /D=\"{target}\"",
            "SumatraPDF" => $"-install -s -d \"{target}\"",
            "Python" => "/quiet /norestart InstallAllUsers=0 Include_launcher=0 InstallLauncherAllUsers=0 "+
                "PrependPath=0 AppendPath=0 AssociateFiles=0 Include_test=0 "+
                $"TargetDir=\"{target}\" DefaultJustForMeTargetDir=\"{target}\"",
            "VSCode" => "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCLOSEAPPLICATIONS "+
                $"/MERGETASKS=\"!addtopath,!associatewithfiles,!runcode,!desktopicon\" /DIR=\"{target}\"",
            "Git" => "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCLOSEAPPLICATIONS "+
                $"/o:PathOption=BashOnly /DIR=\"{target}\"",
            _ => throw new NotSupportedException("此软件未适配智能安装。")
        };
    }
}

public static class InstallerCatalog
{
    public static IReadOnlyList<Installer> All { get; } = [
        new("Git", "2.56.1.2", "git-bash.exe", "release-assets.githubusercontent.com",
            new("https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/Git-2.56.1.2-64-bit.exe",
                "4666C08263A3D9E2B2631CC27A4B4B4FAC67CE9815470B8FE10219DC09BD8B1F"),
            new("https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/Git-2.56.1.2-arm64.exe",
                "5FF5BB442AD5CFEAD030B4A3E490DC7E7D74B83F3A6B1ED85C8E66529C36CBFF")),
        new("7-Zip", "26.06", "7zFM.exe", "release-assets.githubusercontent.com",
            new("https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.exe",
                "9B697F65ECC2D9B0152F5EE96D72DDE522A7827690349D9307935DACF40F42EC"),
            new("https://github.com/ip7z/7zip/releases/download/26.06/7z2606-arm64.exe",
                "036A00D478EF81F4B4B85FB37B0F934D558341F3F51AA7D36D2A26454740E625")),
        new("SumatraPDF", "3.6.1", "SumatraPDF.exe", "files.sumatrapdfreader.org",
            new("https://www.sumatrapdfreader.org/dl/rel/3.6.1/SumatraPDF-3.6.1-64-install.exe",
                "1EEE71CCCD2EA6E94D5BCEA54EE2F759844DA3E1A0EE2F6045035B1D17B94381"),
            new("https://www.sumatrapdfreader.org/dl/rel/3.6.1/SumatraPDF-3.6.1-arm64-install.exe",
                "758E6E870FFEB87EA44F4424F47043578CA35462CF026F43F6FF9FD334B3D0FA")),
        new("Python", "3.14.11", "python.exe", "",
            new("https://www.python.org/ftp/python/3.14.11/python-3.14.11-amd64.exe",
                "6151191BC5710E215E92EDD214056313415330105E563C8028B78054539DABAE"),
            new("https://www.python.org/ftp/python/3.14.11/python-3.14.11-arm64.exe",
                "8CDEFCF24CE2315A4C36D39A635FA89662D361ABCF8A4F9409B45643D5E2742E")),
        new("VSCode", "1.151.0", "Code.exe", "",
            new("https://vscode.download.prss.microsoft.com/dbazure/download/stable/b0a88f1ae0e77a6c2f8c67a67ff4f514ab307a97/VSCodeUserSetup-x64-1.151.0.exe",
                "591833ABD37E16767E97630DCD8A3D4695736B0AB813813864553E3C988ECC45"),
            new("https://vscode.download.prss.microsoft.com/dbazure/download/stable/b0a88f1ae0e77a6c2f8c67a67ff4f514ab307a97/VSCodeUserSetup-arm64-1.151.0.exe",
                "8AE306AE0E8AD82C3EC6EAA6A7C8DE17651358CF237838A70B12F360952212B3"))
    ];

    public static Installer? Find(string productId) => productId=="Git" && GitWebsite.Latest is { } git
        ? git : All.FirstOrDefault(i=>i.ProductId==productId);
    public static Installer? Native(string productId) =>
        Find(productId) is { } item && item.For(RuntimeInformation.OSArchitecture)!=null ? item : null;
}
