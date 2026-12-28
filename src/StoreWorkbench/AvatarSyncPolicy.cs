using System.IO;
using System.Text.Json;

namespace StoreWorkbench;

public sealed class AvatarSyncPolicy
{
    private readonly StoreRegistry registry;
    private readonly string file;
    private Dictionary<Guid, bool> overrides = [];
    public string? LoadWarning { get; private set; }
    public AvatarSyncPolicy(StoreRegistry registry)
    {
        this.registry = registry;
        file = Path.Combine(registry.DataDirectory, "avatar-sync.json");
        if (!File.Exists(file)) return;
        try
        {
            overrides = JsonSerializer.Deserialize<Dictionary<Guid, bool>>(File.ReadAllText(file)) ?? throw new InvalidDataException("头像设置文件为空。");
            if (overrides.Keys.Any(id => id == Guid.Empty)) throw new InvalidDataException("头像设置包含无效店铺 ID。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { LoadWarning = $"头像同步设置无法读取，自动同步暂时停用以保护手动头像。请检查 avatar-sync.json 及备份。\n{error.Message}"; }
    }
    public bool Enabled(Shop shop) => LoadWarning is null && (overrides.TryGetValue(shop.Id, out var value) ? value
        : shop.AvatarPath is null || IsAutomaticPath(shop.Id, shop.AvatarPath));

    public bool IsAutomaticPath(Guid id, string path)
    {
        try { return Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.Combine(registry.DataDirectory, "Avatars", "Auto", id.ToString("N"))) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return false; }
    }

    public void SetEnabled(Guid id, bool value)
    {
        registry.RequireShop(id);
        if (LoadWarning is not null) throw new InvalidDataException(LoadWarning);
        var next = new Dictionary<Guid, bool>(overrides) { [id] = value };
        using (var stream = File.Create(file + ".pending"))
        { JsonSerializer.Serialize(stream, next, new JsonSerializerOptions { WriteIndented = true }); stream.Flush(true); }
        if (File.Exists(file)) File.Replace(file + ".pending", file, file + ".bak");
        else File.Move(file + ".pending", file);
        overrides = next;
    }
}

public static class AvatarSourcePolicy
{
    private static readonly Dictionary<string, string[]> Pages = new()
    {
        ["pdd"] = ["mms.pinduoduo.com"], ["taobao"] = ["myseller.taobao.com"], ["tmall"] = ["myseller.taobao.com"],
        ["jd"] = ["shop.jd.com"], ["douyin"] = ["fxg.jinritemai.com"], ["weixin"] = ["store.weixin.qq.com"],
        ["kuaishou"] = ["s.kwaixiaodian.com"], ["1688"] = ["work.1688.com"]
    };
    private static readonly Dictionary<string, string[]> Images = new()
    {
        ["pdd"] = ["pddpic.com", "yangkeduo.com", "pinduoduo.com"],
        ["taobao"] = ["alicdn.com", "taobaocdn.com", "taobao.com", "tbcdn.cn"],
        ["tmall"] = ["alicdn.com", "taobaocdn.com", "taobao.com", "tmall.com", "tbcdn.cn"],
        ["jd"] = ["360buyimg.com", "jd.com"], ["douyin"] = ["byteimg.com", "douyinpic.com", "pstatp.com", "jinritemai.com", "ecombdimg.com"],
        ["weixin"] = ["qpic.cn", "qlogo.cn", "weixin.qq.com", "wxqcloud.qq.com.cn"],
        ["kuaishou"] = ["kwaicdn.com", "kwimgs.com", "gifshow.com", "kwaixiaodian.com", "yximgs.com"],
        ["1688"] = ["alicdn.com", "1688.com", "alibaba.com"]
    };
    public static bool PageAllowed(string platform, Uri uri) => uri.Scheme == "https" && uri.UserInfo.Length == 0
        && uri.IsDefaultPort && Pages.TryGetValue(platform, out var hosts) && hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase)
        && !IsSignIn(uri);
    public static bool IsSignIn(Uri uri) => System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath + (uri.Fragment.StartsWith("#/") ? uri.Fragment[1..] : ""),
        @"(?:^|[/_-])(login|signin|sign-in|logout|passport|qrcode)(?:[/_.-]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    public static bool ImageAllowed(string platform, Uri uri) => uri.Scheme == "https" && uri.UserInfo.Length == 0
        && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns && Images.TryGetValue(platform, out var hosts)
        && hosts.Any(host => uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) || uri.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
}
