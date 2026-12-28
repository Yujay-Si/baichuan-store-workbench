using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StoreWorkbench;

public partial class RecentlyDeletedDialog : Window
{
    private readonly StoreRegistry registry;
    private readonly Action<Guid> restore;
    public RecentlyDeletedDialog(StoreRegistry registry, Action<Guid> restore)
    {
        this.registry = registry;
        this.restore = restore;
        InitializeComponent();
        Heading.Text = "最近删除";
        Reload();
    }
    private void Reload()
    {
        DeletedList.ItemsSource = registry.DeletedShops;
        EmptyMessage.Visibility = DeletedList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.IsEnabled = DeletedList.SelectedItem is DeletedShop;
    }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RestoreButton is not null) RestoreButton.IsEnabled = DeletedList.SelectedItem is DeletedShop;
    }
    private void Restore(object sender, RoutedEventArgs e)
    {
        if (DeletedList.SelectedItem is not DeletedShop entry) return;
        try { restore(entry.Shop.Id); Reload(); Validation.Text = $"已恢复「{entry.Shop.Name}」。"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        { Validation.Text = $"恢复未完成：{error.Message}"; }
    }
    private void DragHeader(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
}
