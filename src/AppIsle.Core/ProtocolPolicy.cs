using System.Text.RegularExpressions;

namespace AppIsle.Core;

// Only a product-named URL scheme can qualify. Ordinary extensions, shared schemes and
// aliases never inherit permission from the product's uninstall record.
public static class ProtocolPolicy
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    static readonly string[] Shared=["http","https","mailto","tel","file","news","shell","search","search-ms",
        "ftp","sftp","ftps","ssh","about","data","javascript","magnet","webcal","webcals","steam","urn",
        "callto","facetime","smsto","geo","maps","windows","settings","market","chrome","edge","microsoft-edge"];

    public static bool ProductScheme(string name,Installation app,string exe)=>
        Regex.IsMatch(name,@"\A[a-zA-Z][a-zA-Z0-9-]{4,63}\z",RegexOptions.CultureInvariant) &&
        !Shared.Contains(name,Same) && !name.StartsWith("ms-",StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("windows-",StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("microsoft-",StringComparison.OrdinalIgnoreCase) &&
        InstallChanges.ProductSegment(name) && Same.Equals(name,DesktopIdentity.ProductName(app)) &&
        Same.Equals(name+".exe",Path.GetFileName(exe));

    public static bool SimpleCommand(string? command,string exe)
    {
        var prefix="\""+exe+"\" ";
        return command is {Length:<=512} && command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(command[prefix.Length..],@"\A(?:--[a-zA-Z0-9-]* ){0,3}""%1""\z",RegexOptions.CultureInvariant);
    }

    public static bool CanOffer(AppAssociation association,string? current,RemovalReview review,
        InstallRecord record,ChangeList changes,IReadOnlyList<Entry> entries)
    {
        if(association.ProgramId!=null || current is not {Length:64} || current!=association.ProtocolStamp ||
            review is not {Reviewed:true,StaleChanges:false,Target:{ } exe} || review.Tracked([record])==null ||
            record.ActualPath==null || record.Changes?.RegistrationStamp is not >0 ||
            !ProductScheme(association.Name,review.App,exe) ||
            !Same.Equals(Path.GetDirectoryName(exe),Path.TrimEndingDirectorySeparator(record.ActualPath)) ||
            !InstallChanges.Exclusive(record,association.Name,entries))return false;
        return changes.Files.Any(f=>f.Area==TraceArea.Program && Same.Equals(f.Relative,Path.GetFileName(exe)));
    }
}
