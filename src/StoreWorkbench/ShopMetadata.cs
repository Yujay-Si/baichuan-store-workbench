using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;

namespace StoreWorkbench;

public sealed record ShopDetails(string Notes, string Mark);

public sealed class ShopAnnotation : INotifyPropertyChanged
{
    public string Notes { get; private set; } = "";
    public string Mark { get; private set; } = "";
    public string Hint => Notes.Length == 0 ? "暂无备注 · 可右键编辑备注"
        : Notes.Length > 240 ? Notes[..240] + "…\n右键“店铺备注”查看全文" : Notes;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update(ShopDetails details)
    {
        Notes = details.Notes; Mark = details.Mark;
        foreach (var property in new[] { nameof(Notes), nameof(Mark), nameof(Hint) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

public sealed class ShopMetadata
{
    private readonly StoreRegistry registry;
    private readonly string file;
    private Dictionary<Guid, ShopDetails> state = [];
    private readonly Dictionary<Guid, ShopAnnotation> views = [];
    public static IReadOnlyList<string> Marks { get; } = ["常用", "待处理", "暂不使用"];
    public string? LoadWarning { get; private set; }

    public ShopMetadata(StoreRegistry registry)
    {
        this.registry = registry;
        file = Path.Combine(registry.DataDirectory, "shop-details.json");
        if (!File.Exists(file)) return;
        try
        {
            state = JsonSerializer.Deserialize<Dictionary<Guid, ShopDetails>>(File.ReadAllText(file)) ?? throw new InvalidDataException("备注文件为空。");
            if (state.Any(pair => pair.Key == Guid.Empty || pair.Value is null || pair.Value.Notes is null || pair.Value.Notes.Length > 2000
                || pair.Value.Mark is null || (pair.Value.Mark.Length != 0 && !Marks.Contains(pair.Value.Mark))))
                throw new InvalidDataException("备注或标记文件包含无效内容。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            state = [];
            LoadWarning = $"备注和标记文件无法读取，编辑已暂停以避免覆盖。请保留 shop-details.json 及 .bak 后检查。\n{error.Message}";
        }
    }

    public ShopAnnotation Get(Guid id)
    {
        if (!views.TryGetValue(id, out var view))
        {
            view = new ShopAnnotation();
            view.Update(state.GetValueOrDefault(id) ?? new ShopDetails("", ""));
            views.Add(id, view);
        }
        return view;
    }

    public void Set(Guid id, string notes, string mark)
    {
        registry.RequireShop(id);
        if (LoadWarning is not null) throw new InvalidDataException(LoadWarning);
        if (notes.Length > 2000 || (mark.Length != 0 && !Marks.Contains(mark)))
            throw new ArgumentException("备注最多 2000 个字符，标记请选择列表中的选项。");
        var details = new ShopDetails(notes, mark);
        var next = new Dictionary<Guid, ShopDetails>(state) { [id] = details };
        using (var stream = File.Create(file + ".pending"))
        {
            JsonSerializer.Serialize(stream, next, new JsonSerializerOptions { WriteIndented = true });
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(file)) File.Replace(file + ".pending", file, file + ".bak");
        else File.Move(file + ".pending", file);
        state = next;
        Get(id).Update(details);
    }
}

public sealed class ShopAnnotationConverter : IValueConverter
{
    public ShopMetadata? Metadata { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Shop shop && Metadata is not null ? Metadata.Get(shop.Id) : new ShopAnnotation();
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
