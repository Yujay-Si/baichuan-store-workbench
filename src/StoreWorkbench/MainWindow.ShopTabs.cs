using System.Windows;
using System.Windows.Controls;

namespace StoreWorkbench;

public partial class MainWindow
{
    private long pageActivationSequence;

    private static string PageTitle(Page page)
    {
        var title = string.Concat(page.DocumentTitle.Where(character => !char.IsControl(character))).Trim();
        return title.Length == 0 ? (page.IsHome ? "后台首页" : "功能页面") : title[..Math.Min(title.Length, 160)];
    }

    private void SelectPage(Page page)
    {
        if (page.Closed || !Pages.Items.Contains(page.Tab)) return;
        // A shop's inactive headers are collapsed, but its existing browser remains mounted and alive.
        page.Tab.Visibility = Visibility.Visible;
        Pages.SelectedItem = page.Tab;
    }

    private Page? PageAfterClose(Page page)
    {
        for (var opener = page.Opener; opener is not null; opener = opener.Opener)
            if (!opener.Closed && Pages.Items.Contains(opener.Tab)) return opener;
        return ShopPages(page.Shop.Id).Where(candidate => candidate != page)
                   .OrderByDescending(candidate => candidate.LastActivated).FirstOrDefault()
            ?? Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag)
                .Where(candidate => candidate != page && !candidate.Closed && !closingShops.Contains(candidate.Shop.Id))
                .OrderByDescending(candidate => candidate.LastActivated).FirstOrDefault();
    }

    private void UpdateShopWorkspace()
    {
        if (ActivePage is { } page)
        {
            var count = ShopPages(page.Shop.Id).Length;
            CurrentShop.Text = $"{page.Shop.DisplayName}   ·   {count} 个页面";
            CurrentShop.ToolTip = page.Shop.DisplayName;
            ReturnToSourceButton.IsEnabled = page.Opener is { Closed: false };
        }
        else
        {
            CurrentShop.Text = "从左侧选择店铺";
            CurrentShop.ToolTip = null;
            ReturnToSourceButton.IsEnabled = false;
        }
    }

    private void ReturnToSource(object sender, RoutedEventArgs e)
    {
        if (ActivePage?.Opener is { Closed: false } opener) SelectPage(opener);
    }
}
