namespace AppIsle.Core;

public static class DesktopLaunch
{
    public static bool IsInstallerPath(string path)=>
        path.Length is >=4 and <=32000 && char.IsAsciiLetter(path[0]) && path[1]==':' && path[2]=='\\' &&
        !path.Any(char.IsControl) && path.AsSpan(2).IndexOfAny("\":/<>|*?")<0 &&
        !path.Split('\\').Any(part=>part is "" or "." or "..") &&
        LocalInstaller.Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);

    public static string? FileArgument(string[] args)=>args is ["--inspect",var path] && IsInstallerPath(path)?path:null;

    public static string LoginCommand(string executable)=>$"\"{executable}\" --background";
    public static string MenuCommand(string executable)=>$"\"{executable}\" --inspect \"%1\"";
}
