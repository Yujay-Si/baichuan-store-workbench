using System.IO;
using System.Text.Json;

namespace StoreWorkbench;

public sealed record DeletedShop(Shop Shop, DateTimeOffset DeletedAt);

public sealed partial class StoreRegistry
{
    private IReadOnlyList<DeletedShop> archived = [];
    public string? DeletedLoadWarning { get; private set; }
    private string DeletedFile => Path.Combine(DataDirectory, "deleted-shops.json");
    // The active registry is authoritative. An archive entry for an active ID is a harmless history record.
    public IReadOnlyList<DeletedShop> DeletedShops => archived.Where(entry => !Shops.Any(shop => shop.Id == entry.Shop.Id))
        .OrderByDescending(entry => entry.DeletedAt).ToArray();

    private void LoadDeletedShops()
    {
        if (!File.Exists(DeletedFile))
            return;
        try
        {
            archived = JsonSerializer.Deserialize<List<DeletedShop>>(File.ReadAllText(DeletedFile))
                ?? throw new InvalidDataException("最近删除文件为空。");
            if (archived.Any(entry => entry is null || entry.Shop is null || entry.Shop.Id == Guid.Empty
                    || string.IsNullOrWhiteSpace(entry.Shop.Name) || entry.DeletedAt == default
                    || !Platform.All.Any(platform => platform.Id == entry.Shop.PlatformId))
                || archived.Select(entry => entry.Shop.Id).Distinct().Count() != archived.Count)
                throw new InvalidDataException("最近删除文件包含无效条目。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            archived = [];
            DeletedLoadWarning = $"最近删除文件无法读取，删除和恢复操作已暂停，原店铺仍可使用。请保留该文件及 .bak 备份后检查。\n{error.Message}";
        }
    }

    public Shop RequireShop(Guid id) => Shops.SingleOrDefault(shop => shop.Id == id)
        ?? throw new ArgumentException("该店铺已不存在，请刷新列表后重试。");

    public Shop ResetAvatar(Guid shopId)
    {
        var updated = RequireShop(shopId) with { AvatarPath = null };
        Save(Shops.Select(shop => shop.Id == shopId ? updated : shop).ToArray());
        return updated;
    }

    public void DeleteShop(Guid shopId)
    {
        var shop = RequireShop(shopId);
        if (DeletedLoadWarning is not null)
            throw new InvalidDataException(DeletedLoadWarning);
        var next = archived.Where(entry => entry.Shop.Id != shopId).Append(new DeletedShop(shop, DateTimeOffset.Now)).ToArray();
        // Archive FIRST. If the process/write fails, the still-active ID remains hidden from Recently Deleted.
        WriteArchive(next);
        archived = next;
        Save(Shops.Where(item => item.Id != shopId).ToArray());
    }

    public Shop RestoreShop(Guid shopId)
    {
        if (DeletedLoadWarning is not null)
            throw new InvalidDataException(DeletedLoadWarning);
        if (Shops.Any(shop => shop.Id == shopId))
            throw new ArgumentException("该店铺已在列表中，不需要重复恢复。");
        var entry = archived.SingleOrDefault(item => item.Shop.Id == shopId)
            ?? throw new ArgumentException("最近删除中已没有该店铺。");
        // Only this atomic write commits restoration. Retaining the history avoids a cross-file cleanup failure.
        Save([.. Shops, entry.Shop]);
        return entry.Shop;
    }

    private void WriteArchive(IReadOnlyList<DeletedShop> entries)
    {
        var pending = DeletedFile + ".pending";
        using (var stream = File.Create(pending))
        {
            JsonSerializer.Serialize(stream, entries, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(DeletedFile))
            File.Replace(pending, DeletedFile, DeletedFile + ".bak");
        else
            File.Move(pending, DeletedFile);
    }
}
