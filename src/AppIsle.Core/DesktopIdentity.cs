namespace AppIsle.Core;

// A display name can suggest a candidate. Only independent, local evidence can supply a missing location.
public static class DesktopIdentity
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    public static string Title(string name)
    {
        foreach(var suffix in new[]{" (User)"," (System)"," (x64)"," (x86)"," (arm64)"," (64-bit)"," (32-bit)"})
            if(name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return name[..^suffix.Length].Trim();
        return name;
    }

    public static string ProductName(Installation app)
    {
        var title=Title(app.Name);
        if(app.Version is not {Length:>0 and <=60} version ||
            version.Split('.').Any(part=>part.Length==0 || !part.All(char.IsAsciiDigit)))return title;
        foreach(var prefix in new[]{" version "," v"," "})
        {
            var suffix=prefix+version;
            if(title.Length>suffix.Length && title.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
                return Title(title[..^suffix.Length].TrimEnd());
        }
        return title;
    }

    // Never expand, execute or store a registry command. Reject ambiguous unquoted arguments.
    public static string? UninstallFile(string? command)
    {
        if(string.IsNullOrWhiteSpace(command) || command.Any(char.IsControl))return null;
        var path=command.Trim();
        if(path.StartsWith('"'))
        {
            int end=path.IndexOf('"',1);
            if(end<2 || end+1<path.Length && path[end+1]!=' ')return null;
            path=path[1..end];
        }
        else if(!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                path.Contains(".exe ",StringComparison.OrdinalIgnoreCase))return null;
        return path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && Local(path) &&
            Path.GetFileName(path).StartsWith("unins",StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    static bool Local(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.StartsWith("//") &&
                !path.Contains('%') && !path.Contains('"') && !path.AsSpan(2).Contains(':') &&
                Same.Equals(Path.GetFullPath(path),path) && InstallChanges.Segment(Path.GetFileName(path));
        }
        catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){return false;}
    }

    static bool Regular(string file)=>new FileInfo(file) is {Exists:true,Length:>0} item &&
        (item.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0;

    static bool VersionAgrees(string? fileVersion,string version)
    {
        if(string.IsNullOrWhiteSpace(fileVersion) || Same.Equals(fileVersion.Trim(),version))return true;
        return Version.TryParse(fileVersion,out var actual) && Version.TryParse(version,out var expected) &&
            actual.Major==expected.Major && actual.Minor==expected.Minor && actual.Build==expected.Build &&
            Math.Max(0,actual.Revision)==Math.Max(0,expected.Revision);
    }

    static bool MetadataAgrees(string exe,Installation app)
    {
        if(!OperatingSystem.IsWindows())return true;
        var meta=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        return (string.IsNullOrWhiteSpace(meta.CompanyName) || Same.Equals(meta.CompanyName.Trim(),app.Publisher)) &&
            VersionAgrees(meta.FileVersion,app.Version!);
    }

    public static bool Corroborates(Entry launcher,Installation app)
    {
        if(launcher is not {Manual:false,Missing:false,InstallOnly:false,Target:{ } exe} ||
            app is not {PackageFamily:null,Removable:true,Location:null,Uninstaller:{ } uninstall,Version:{Length:>0},Publisher:{Length:>0}} ||
            !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
            !Same.Equals(Title(launcher.Name),ProductName(app)) ||
            !Same.Equals(Path.GetFileNameWithoutExtension(exe),ProductName(app)) ||
            launcher.Company!=null && !Same.Equals(launcher.Company,app.Publisher) ||
            !VersionAgrees(launcher.FileVersion,app.Version))return false;
        try
        {
            if(!Local(exe) || !Local(uninstall) || Same.Equals(exe,uninstall) ||
                Path.GetFileName(exe).StartsWith("unins",StringComparison.OrdinalIgnoreCase) ||
                Path.GetDirectoryName(exe) is not { } folder || Path.GetDirectoryName(folder)==null ||
                !Same.Equals(Path.GetDirectoryName(uninstall),folder) ||
                !Same.Equals(UninstallFile(uninstall),uninstall) ||
                OperatingSystem.IsWindows() && new DriveInfo(folder[..3]).DriveType!=DriveType.Fixed ||
                AppOrigins.Detect(launcher)==AppOrigin.System || !InstallTicket.IsDirectPath(folder))return false;
            var tool=Path.GetFileName(uninstall);
            var named=Same.Equals(tool,"Uninstall "+ProductName(app)+".exe");
            bool generic=Same.Equals(tool,"uninstall.exe") || tool.Length==12 &&
                tool[5..8].All(char.IsAsciiDigit) && Same.Equals(tool[8..],".exe");
            if(app.Icon is { } icon && (!Local(icon) || !Same.Equals(Path.GetDirectoryName(icon),folder) ||
                !icon.EndsWith(".ico",StringComparison.OrdinalIgnoreCase) || !Regular(icon)))return false;
            return (named || generic && app.Icon!=null && Same.Equals(Path.GetFileName(folder),ProductName(app))) &&
                Regular(exe) && Regular(uninstall) && MetadataAgrees(exe,app);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.ComponentModel.Win32Exception)
        {return false;}
    }
}
