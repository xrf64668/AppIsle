using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppIsle.Core;

public static class GitWebsite
{
    static readonly HttpClient Client=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        {MaxResponseContentBufferSize=2_000_000,Timeout=TimeSpan.FromSeconds(18)};
    const string Releases="https://github.com/git-for-windows/git/releases/";
    public static Installer? Latest {get;private set;}

    static async Task<string> Get(string url,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd(InstallerDownload.UserAgent);
        using var response=await Client.SendAsync(request,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    public static async Task<Installer> Refresh(CancellationToken token)
    {
        var html=await Get("https://gitforwindows.org/",token);
        var tag=ReleaseTag(html);
        var json=await Get("https://api.github.com/repos/git-for-windows/git/releases/tags/"+tag,token);
        var result=ReadRelease(tag,json);
        token.ThrowIfCancellationRequested();
        Latest=result;
        return result;
    }

    public static string ReleaseTag(string html)
    {
        var match=Regex.Match(html,Regex.Escape(Releases)+@"tag/(v\d{1,3}\.\d{1,3}\.\d{1,3}\.windows\.\d{1,3})(?=[\s""'<>])");
        return match.Success ? match.Groups[1].Value : throw new InvalidDataException("未找到 Git 官网的稳定版发布链接。");
    }

    public static Installer ReadRelease(string tag,string json)
    {
        var match=Regex.Match(tag,@"^v(\d{1,3}\.\d{1,3}\.\d{1,3})\.windows\.(\d{1,3})\z");
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(!match.Success || root.GetProperty("tag_name").GetString()!=tag ||
           root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
           root.GetProperty("html_url").GetString()!=Releases+"tag/"+tag)
            throw new InvalidDataException("Git 官网与发布信息不一致。");
        string version=match.Groups[1].Value+(match.Groups[2].Value=="1"?"":"."+match.Groups[2].Value);
        var baseline=InstallerCatalog.All.Single(i=>i.ProductId=="Git");
        var floor=Latest??baseline;
        if(Version.Parse(version)<Version.Parse(floor.Version))throw new InvalidDataException("Git 官网返回了较旧的版本。");
        Payload Read(string suffix)
        {
            string name="Git-"+version+"-"+suffix+".exe";
            string url=Releases+"download/"+tag+"/"+name;
            var asset=root.GetProperty("assets").EnumerateArray().Single(a=>a.GetProperty("name").GetString()==name);
            var hash=asset.GetProperty("digest").GetString()??"";
            if(asset.GetProperty("browser_download_url").GetString()!=url || !Regex.IsMatch(hash,@"^sha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Git 下载地址或文件摘要不符合发布规则。");
            return new(url,hash[7..].ToUpperInvariant());
        }
        var recipe=baseline with {Version=version,X64=Read("64-bit"),Arm64=Read("arm64")};
        if(floor.Version==version && floor!=recipe)throw new InvalidDataException("同版本安装包的摘要发生变化，已停止下载。");
        return recipe;
    }
}
