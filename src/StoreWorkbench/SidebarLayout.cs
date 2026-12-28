using System.IO;
using System.Text.Json;

namespace StoreWorkbench;

public sealed record ShopGroup(Guid Id, string Name)
{
    public static ShopGroup Ungrouped { get; } = new(Guid.Empty, "未分组");
}

/// <summary>Sidebar metadata is separate from shop identities and all browser/session storage.</summary>
public sealed class SidebarLayout
{
    private sealed record Document(int Version, List<ShopGroup> Groups, List<Guid> Order, Dictionary<Guid, Guid> Membership);
    private readonly StoreRegistry registry;
    private readonly string file;
    private Document state = new(1, [], [], []);
    private bool archiveInvalidFile;
    private bool readBlocked;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public SidebarLayout(StoreRegistry registry)
    {
        this.registry = registry;
        file = Path.Combine(registry.DataDirectory, "sidebar-layout.json");
        if (!File.Exists(file))
            return;
        try { state = Read(file); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            archiveInvalidFile = true;
            try
            {
                if (File.Exists(file + ".bak"))
                    state = Read(file + ".bak");
                LoadWarning = "店铺布局文件异常，已使用上次布局或原始顺序。异常原件会在下次保存前另存备份。原店铺与登录资料不受影响。";
            }
            catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { LoadWarning = "店铺布局文件及备份无法恢复，暂按原始顺序显示。异常原件会在下次保存前另存备份。原店铺与登录资料不受影响。"; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            readBlocked = true;
            LoadWarning = $"无法读取店铺布局，暂按原始顺序显示。为避免覆盖原布局，排序和分组暂不能保存。请检查文件权限后重开软件。\n{error.Message}";
        }
    }

    public string? LoadWarning { get; }
    public IReadOnlyList<ShopGroup> Groups => state.Groups.AsReadOnly();
    public IEnumerable<ShopGroup> AllGroups => state.Groups.Append(ShopGroup.Ungrouped);
    public Guid GroupId(Guid shopId) => state.Membership.GetValueOrDefault(shopId);
    public ShopGroup Group(Guid shopId) => AllGroups.Single(group => group.Id == GroupId(shopId));

    public IReadOnlyList<Shop> OrderedShops()
    {
        var byId = registry.Shops.ToDictionary(shop => shop.Id);
        var saved = state.Order.ToHashSet();
        return state.Order.Where(byId.ContainsKey).Select(id => byId[id])
            .Concat(registry.Shops.Where(shop => !saved.Contains(shop.Id))).ToArray();
    }

    public string? ValidateGroupName(string name, Guid? except = null)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > 30)
            return "请输入 1 到 30 个字符的分组名称。";
        if (AllGroups.Any(group => group.Id != except && string.Equals(group.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return "已有同名分组，请换一个名称。";
        return null;
    }

    public ShopGroup CreateGroup(string name)
    {
        if (ValidateGroupName(name) is { } error)
            throw new ArgumentException(error);
        var group = new ShopGroup(Guid.NewGuid(), name.Trim());
        Save(state with { Groups = [.. state.Groups, group] });
        return group;
    }

    public void RenameGroup(Guid groupId, string name)
    {
        RequireGroup(groupId, allowDefault: false);
        if (ValidateGroupName(name, groupId) is { } error)
            throw new ArgumentException(error);
        Save(state with { Groups = state.Groups.Select(group => group.Id == groupId ? group with { Name = name.Trim() } : group).ToList() });
    }

    public void RemoveGroup(Guid groupId)
    {
        RequireGroup(groupId, allowDefault: false);
        Save(state with
        {
            Groups = state.Groups.Where(group => group.Id != groupId).ToList(),
            Membership = state.Membership.Where(pair => pair.Value != groupId).ToDictionary()
        });
    }

    public bool MoveShop(Guid shopId, Guid groupId, Guid? relativeTo = null, bool after = false)
    {
        RequireGroup(groupId, allowDefault: true);
        if (!registry.Shops.Any(shop => shop.Id == shopId))
            throw new ArgumentException("店铺已不存在，请刷新列表后重试。");
        if (relativeTo == shopId)
            return false;
        if (relativeTo is { } target && (!registry.Shops.Any(shop => shop.Id == target) || GroupId(target) != groupId))
            throw new ArgumentException("目标店铺已变化，请重新拖动。");
        // Retain archived IDs as position placeholders so restore can reuse the original location.
        var order = state.Order.Concat(registry.Shops.Select(shop => shop.Id)).Distinct().ToList();
        order.Remove(shopId);
        var index = relativeTo is { } peer ? order.IndexOf(peer) + (after ? 1 : 0)
            : order.FindLastIndex(id => GroupId(id) == groupId) + 1;
        order.Insert(index < 0 ? order.Count : index, shopId);
        var membership = new Dictionary<Guid, Guid>(state.Membership);
        if (groupId == Guid.Empty)
            membership.Remove(shopId);
        else
            membership[shopId] = groupId;
        if (state.Order.SequenceEqual(order) && GroupId(shopId) == groupId)
            return false;
        Save(state with { Order = order, Membership = membership });
        return true;
    }

    public void RememberPositions()
    {
        var order = state.Order.Concat(registry.Shops.Select(shop => shop.Id)).Distinct().ToList();
        if (!state.Order.SequenceEqual(order)) Save(state with { Order = order });
    }

    private void RequireGroup(Guid id, bool allowDefault)
    {
        if (!(allowDefault && id == Guid.Empty) && !state.Groups.Any(group => group.Id == id))
            throw new ArgumentException("分组已不存在或不可修改，请刷新列表后重试。");
    }

    private static Document Read(string path)
    {
        var value = JsonSerializer.Deserialize<Document>(File.ReadAllText(path)) ?? throw new InvalidDataException("布局文件为空。");
        if (value.Version != 1 || value.Groups is null || value.Order is null || value.Membership is null
            || value.Groups.Any(group => group is null || group.Id == Guid.Empty || string.IsNullOrWhiteSpace(group.Name) || group.Name.Trim().Length > 30 || group.Name.Trim() == ShopGroup.Ungrouped.Name)
            || value.Groups.Select(group => group.Id).Distinct().Count() != value.Groups.Count
            || value.Groups.Select(group => group.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.Groups.Count
            || value.Order.Any(id => id == Guid.Empty) || value.Order.Distinct().Count() != value.Order.Count
            || value.Membership.Any(pair => pair.Key == Guid.Empty || (pair.Value != Guid.Empty && !value.Groups.Any(group => group.Id == pair.Value))))
            throw new InvalidDataException("布局文件包含无效分组或重复条目。");
        return value;
    }

    private void Save(Document next)
    {
        if (readBlocked)
            throw new IOException("原布局无法读取，为避免覆盖，请检查 sidebar-layout.json 的权限后重开软件。");
        Directory.CreateDirectory(registry.DataDirectory);
        if (archiveInvalidFile && File.Exists(file))
        {
            File.Copy(file, file + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        }
        var pending = file + ".pending";
        using (var stream = File.Create(pending))
        {
            JsonSerializer.Serialize(stream, next, Options);
            stream.Flush(flushToDisk: true);
        }
        // Publish and back up atomically. Do not update UI state unless the write succeeds.
        if (File.Exists(file))
            File.Replace(pending, file, archiveInvalidFile ? null : file + ".bak");
        else
            File.Move(pending, file);
        state = next;
        archiveInvalidFile = false;
    }
}
