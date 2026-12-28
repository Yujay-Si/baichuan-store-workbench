using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace StoreWorkbench;

public sealed record Platform(string Id, string Name, Uri Home)
{
    // Resolve the actual assembly name so product/EXE renames keep embedded platform logos working.
    public Uri LogoUri => new($"pack://application:,,,/{typeof(Platform).Assembly.GetName().Name};component/Assets/Platforms/{Id}.png");
    public static IReadOnlyList<Platform> All { get; } =
    [
        new("pdd", "拼多多", new("https://mms.pinduoduo.com/")),
        new("taobao", "淘宝", new("https://myseller.taobao.com/home.htm")),
        new("jd", "京东", new("https://shop.jd.com/")),
        new("douyin", "抖店", new("https://fxg.jinritemai.com/ffa/mshop/homepage/index")),
        new("weixin", "微信小店", new("https://store.weixin.qq.com/")),
        new("kuaishou", "快手小店", new("https://s.kwaixiaodian.com/")),
        new("tmall", "天猫", new("https://myseller.taobao.com/home.htm")),
        new("1688", "阿里巴巴（1688）", new("https://work.1688.com/home/seller.htm"))
    ];
}

public sealed record Shop(Guid Id, string Name, string PlatformId, string? AvatarPath = null)
{
    [JsonIgnore]
    public Platform Platform => Platform.All.Single(platform => platform.Id == PlatformId);
    [JsonIgnore]
    public string DisplayName => $"{Name} · {Platform.Name}";
    [JsonIgnore]
    public string Initial => System.Globalization.StringInfo.GetNextTextElement(Name);

    // Keep decoded images only for the lifetime of the immutable shop record.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shop, BitmapImage> Avatars = new();
    [JsonIgnore]
    public BitmapImage? AvatarImage
    {
        get
        {
            if (AvatarPath is null)
                return null;
            if (Avatars.TryGetValue(this, out var cached))
                return cached;
            try
            {
                using var stream = File.OpenRead(AvatarPath);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 128;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return Avatars.GetValue(this, _ => image);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
            {
                return null;
            }
        }
    }
}

public sealed partial class StoreRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string file;

    public StoreRegistry(string dataDirectory)
    {
        file = Path.Combine(dataDirectory, "shops.json");
        if (File.Exists(file))
        {
            Shops = JsonSerializer.Deserialize<List<Shop>>(File.ReadAllText(file))
                ?? throw new InvalidDataException("店铺清单为空。");
            if (Shops.Any(shop => shop is null || shop.Id == Guid.Empty || string.IsNullOrWhiteSpace(shop.Name)
                    || !Platform.All.Any(platform => platform.Id == shop.PlatformId))
                || Shops.Select(shop => shop.Id).Distinct().Count() != Shops.Count)
                throw new InvalidDataException("店铺清单存在无效条目或重复 ID。");
        }
        LoadDeletedShops();
    }

    public IReadOnlyList<Shop> Shops { get; private set; } = [];
    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(file))!;

    public Shop Add(string name, Platform platform)
    {
        var shop = new Shop(Guid.NewGuid(), ValidateName(name), platform.Id);
        Save([.. Shops, shop]);
        return shop;
    }

    public Shop Rename(Shop shop, string name)
    {
        var renamed = RequireShop(shop.Id) with { Name = ValidateName(name) };
        Save(Shops.Select(item => item.Id == shop.Id ? renamed : item).ToArray());
        return renamed;
    }

    public Shop SetAvatar(Shop shop, string source)
    {
        shop = RequireShop(shop.Id);
        if (new FileInfo(source).Length > 10 * 1024 * 1024)
            throw new ArgumentException("请选择 10 MB 以内的头像图片。");
        var folder = Path.Combine(Path.GetDirectoryName(file)!, "Avatars");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, shop.Id.ToString("N") + "-" + Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        var updated = shop with { AvatarPath = source };
        if (updated.AvatarImage is null)
            throw new ArgumentException("无法读取所选头像，请选择 PNG、JPG、BMP 或 ICO 图片。");
        // Keep the original file intact and retain previous avatars for rollback.
        File.Copy(source, target);
        updated = updated with { AvatarPath = target };
        Save(Shops.Select(item => item.Id == shop.Id ? updated : item).ToArray());
        return updated;
    }

    private static string ValidateName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > 60)
            throw new ArgumentException("请输入 1 到 60 个字符的店铺名称。");
        return trimmed;
    }

    public bool SetSyncedAvatar(Guid id, byte[] png)
    {
        var shop = RequireShop(id);
        if (png.Length > 256 * 1024) throw new ArgumentException("同步头像超过大小限制。");
        using var input = new MemoryStream(png);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var image = decoder.Frames[0];
        if (image.PixelWidth != 128 || image.PixelHeight != 128) throw new ArgumentException("同步头像尺寸无效。");
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var normalized = new MemoryStream(); encoder.Save(normalized);
        var content = normalized.ToArray();
        var folder = Path.Combine(DataDirectory, "Avatars", "Auto", id.ToString("N"));
        var target = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant() + ".png");
        if (string.Equals(shop.AvatarPath, target, StringComparison.OrdinalIgnoreCase) && File.Exists(target)) return false;
        Directory.CreateDirectory(folder);
        if (!File.Exists(target)) { File.WriteAllBytes(target + ".pending", content); File.Move(target + ".pending", target); }
        Save(Shops.Select(item => item.Id == id ? shop with { AvatarPath = target } : item).ToArray());
        return true;
    }

    private void Save(IReadOnlyList<Shop> shops)
    {
        var pending = file + ".pending";
        // Publish a complete JSON file before updating the in-memory list.
        using (var stream = File.Create(pending))
        {
            JsonSerializer.Serialize(stream, shops, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(file))
            File.Replace(pending, file, file + ".bak");
        else
            File.Move(pending, file);
        Shops = shops;
    }
}
