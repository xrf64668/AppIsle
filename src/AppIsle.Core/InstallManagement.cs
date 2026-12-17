using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record ProductRule(string? Root, string DirectoryName);
public sealed record InstallPath(string Root, string DirectoryName, string Rule, string? Path, string? Error);

public static class InstallPaths
{
    public static string ValidateRoot(string value)
    {
        var root = value.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
            root.StartsWith(@"\\") || root.StartsWith("//"))
            throw new ArgumentException("请选择本机磁盘上的完整目录。");
        var full = Path.GetFullPath(root);
        if (OperatingSystem.IsWindows() && (!char.IsAsciiLetter(full[0]) || full[1]!=':' ||
            new DriveInfo(full[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)))
            throw new ArgumentException("请选择可用的本机磁盘。");
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("目录不存在或暂时不可用，请重新选择。");
        return Path.TrimEndingDirectorySeparator(full);
    }

    public static string Target(string root, string name)
    {
        var target = Child(root,name);
        if (File.Exists(target)) throw new IOException("目标位置已有同名文件，请修改子文件夹名。");
        return target;
    }

    internal static string Child(string root,string name)
    {
        var parent = ValidateRoot(root);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name != name.Trim() ||
            name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(['\\','/',':','*','?','"','<','>','|']) >= 0 ||
            Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("请填写一个有效的子文件夹名，不能含路径、保留名称或末尾的点和空格。");
        var target = Path.GetFullPath(Path.Combine(parent, name));
        if (!string.Equals(Path.GetDirectoryName(target),parent,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("目标必须位于所选目录内。");
        return target;
    }

    public static InstallPath Resolve(Preferences state, Product item)
    {
        state.ProductRules.TryGetValue(item.Folder,out var custom);
        state.CategoryRoots.TryGetValue(item.Category,out var category);
        var name = custom?.DirectoryName ?? item.DirectoryName;
        string root = custom?.Root ?? category ?? state.InstallRoot;
        string rule = custom?.Root != null ? "软件专属目录" : category != null ? item.Category + "分类目录" : "默认目录";
        if (custom is { Root:null }) rule += " · 自定义名称";
        if (string.IsNullOrWhiteSpace(root)) return new(root,name,rule,null,"尚未设置安装目录");
        try { return new(root,name,rule,Target(root,name),null); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // Never redirect a missing disk or an invalid override into another folder.
            return new(root,name,rule,null,ex.Message);
        }
    }
}

public enum InstallStatus
{
    Pending, Detected, Confirmed, Cancelled, Imported,
    Downloading, Installing, Verifying, Verified, Mismatch, NeedsReview, Failed
}
public sealed record InstallBaseline(string Id, string? Version);

public sealed record InstallRecord(
    Guid Id, string ProductId, string Name, string Domain, DateTimeOffset Created,
    string? PlannedPath, string Rule, InstallBaseline[] Before,
    InstallStatus Status = InstallStatus.Pending, DateTimeOffset? Finished = null,
    string? ActualPath = null, string? Version = null, DateOnly? Registered = null, string? Publisher = null,
    string? InstallerVersion = null, string? PackageHash = null, string? Platform = null,
    int? ExitCode = null, string? Message = null, string? PackageId = null, string? PackageName = null,
    DateTimeOffset? Started = null, DateTimeOffset? InstallerStarted = null, DateTimeOffset? VerifyingAt = null,
    bool ReusedDownload = false, string? InstallerFamily = null)
{
    public string? RegistrationId { get; init; }
    public string? RegisteredName { get; init; }
    public InstallChanges? Changes { get; init; }
    [JsonIgnore]
    public bool InProgress => Status is InstallStatus.Downloading or InstallStatus.Installing or InstallStatus.Verifying;
    [JsonIgnore]
    public bool? PathMatches => PlannedPath == null || ActualPath == null ? null :
        string.Equals(Path.TrimEndingDirectorySeparator(PlannedPath),Path.TrimEndingDirectorySeparator(ActualPath),
            StringComparison.OrdinalIgnoreCase);

    public InstallRecord Finish(InstallStatus status, string? location = null, string? version = null)
    {
        if (Status!=InstallStatus.Pending || status is not (InstallStatus.Cancelled or InstallStatus.Detected or InstallStatus.Confirmed))
            throw new InvalidOperationException("只能处理待核对的计划。");
        return this with { Status=status, Finished=DateTimeOffset.Now,
            ActualPath=status==InstallStatus.Cancelled ? null : location,
            Version=status==InstallStatus.Cancelled ? null : version, Before=[] };
    }
}

public static class InstallJournal
{
    public static InstallRecord Import(Installation installed)
    {
        var product=Identify(installed);
        var now=DateTimeOffset.Now;
        return new(Guid.NewGuid(),product?.Folder??"",installed.Name,product?.Site.Host??"",now,
            null,"本机补录",[],InstallStatus.Imported,now,installed.Location,installed.Version,
            installed.Installed,installed.Publisher);
    }

    public static bool AlreadyImported(InstallRecord candidate,IEnumerable<InstallRecord> records) =>
        records.Any(r=>r.Status==InstallStatus.Imported && r.Name==candidate.Name && r.Version==candidate.Version &&
            r.Publisher==candidate.Publisher && r.Registered==candidate.Registered &&
            string.Equals(r.ActualPath,candidate.ActualPath,StringComparison.OrdinalIgnoreCase));

    // Only strong installation identities count. A keyword, an EXE, or a shortcut is not enough.
    public static Product? Identify(Entry app) => app.Install == null ? null : Identify(app.Install);

    static Product? Identify(Installation info)
    {
        var name = info.Name.Trim();
        var exact = Catalog.ForName(name);
        if (exact != null) return exact;
        var clean = Regex.Replace(name, @"( \((User|System|x64|x86|64-bit|32-bit|ARM64|(?:x64|x86|arm64) [a-z]{2}(?:-[a-z]{2})?)\))+$", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (Catalog.ForName(clean) is { } known) return known;
        // Permit version suffixes for specific packages without treating related tools as the product.
        var versioned = Regex.Match(clean,
            @"^(Python|Git|7-Zip|Microsoft \.NET SDK|Go Programming Language|PyCharm|IntelliJ IDEA|Blender|GIMP|Audacity|Sublime Text|PowerShell) (?:version )?\d+(?:\.\d+){0,4}(?: \((?:x64|x86|64-bit|32-bit|ARM64)\))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return versioned.Success ? Catalog.ForName(versioned.Groups[1].Value) : null;
    }

    public static InstallRecord Create(Product item, InstallPath? plan, IEnumerable<Installation> installed)
    {
        if (plan != null && plan.Path == null) throw new InvalidOperationException("请先修正目录规则。");
        var packageId=item.Folder.StartsWith("WinGet.",StringComparison.Ordinal)?item.Folder["WinGet.".Length..]:null;
        var before = installed.Where(i=>packageId==null?Identify(i)?.Folder==item.Folder:OnlineInstall.Matches(item.Name,i))
            .DistinctBy(i=>i.Id,StringComparer.OrdinalIgnoreCase).Select(i=>new InstallBaseline(i.Id,i.Version)).ToArray();
        return new(Guid.NewGuid(),item.Folder,item.Name,item.Site.Host,DateTimeOffset.Now,
            plan?.Path,plan?.Rule ?? "由安装程序决定",before,PackageId:packageId,PackageName:packageId==null?null:item.Name);
    }

    public static InstallRecord Review(InstallRecord record, IEnumerable<Installation> current)
    {
        if (record.Status != InstallStatus.Pending) return record;
        var changed = current.Where(info =>
        {
            if (record.PackageName is { } name ? !OnlineInstall.Matches(name,info) : Identify(info)?.Folder != record.ProductId)
                return false;
            var old = record.Before.FirstOrDefault(i=>i.Id.Equals(info.Id,StringComparison.OrdinalIgnoreCase));
            return old == null || !string.IsNullOrWhiteSpace(old.Version) && !string.IsNullOrWhiteSpace(info.Version)
                && old.Version != info.Version;
        }).DistinctBy(info=>info.Id,StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        if (changed.Count!=1) return record;
        var entry=changed[0];
        return record.Finish(InstallStatus.Detected, entry.Location, entry.Version) with
            { Registered=entry.Installed, Publisher=entry.Publisher };
    }
}
