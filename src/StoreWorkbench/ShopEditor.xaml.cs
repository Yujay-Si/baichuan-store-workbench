using System.Windows;
using System.Windows.Controls;

namespace StoreWorkbench;

public partial class ShopEditor : Window
{
    public ShopEditor(Shop? shop)
    {
        InitializeComponent();
        Width = Math.Min(Width, Math.Max(650, SystemParameters.WorkArea.Width - 40));
        Height = Math.Min(Height, Math.Max(420, SystemParameters.WorkArea.Height - 40));
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        Title = shop is null ? "百川汇 · 添加店铺" : "百川汇 · 重命名店铺";
        PlatformInput.ItemsSource = Platform.All;
        PlatformInput.SelectedItem = shop?.Platform ?? Platform.All[0];
        PlatformInput.IsEnabled = shop is null;
        NameInput.Text = shop?.Name ?? "";
        if (shop is not null)
        {
            ModeTitle.Text = "重命名店铺";
            SaveButton.Content = "保存名称";
            LoginHint.Visibility = Visibility.Collapsed;
            NameHint.Text = "使用新名称区分店铺。";
        }
        Loaded += (_, _) => { NameInput.Focus(); NameInput.SelectAll(); };
    }

    public string ShopName => NameInput.Text.Trim();
    public Platform SelectedPlatform => (Platform)PlatformInput.SelectedItem;

    private void CancelEditor(object sender, RoutedEventArgs e) => Close();

    private void PlatformChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlatformInput.SelectedItem is Platform platform && PlatformTitle is not null)
        {
            PlatformTitle.Text = platform.Name;
            PlatformAddress.Text = platform.Home.Host;
        }
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (Validation is not null)
            Validation.Text = "";
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (ShopName.Length == 0)
        {
            Validation.Text = "请输入店铺名称。";
            return;
        }
        if (PlatformInput.SelectedItem is not Platform)
        {
            Validation.Text = "请选择平台。";
            return;
        }
        DialogResult = true;
    }
}
