using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace StoreWorkbench;

public partial class MainWindow
{
    private readonly ShopMetadata shopMetadata;
    private readonly HashSet<Guid> closingShops = [];

    private Page[] ShopPages(Guid id) => Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag)
        .Where(page => page.Shop.Id == id && !page.Closed).ToArray();
    private Page? PreferredPage(Guid id) => ActivePage?.Shop.Id == id ? ActivePage
        : ShopPages(id).OrderByDescending(page => page.LastActivated).FirstOrDefault();

    private void BuildShopMenu(ContextMenu menu, Shop shop)
    {
        var pages = ShopPages(shop.Id);
        var page = PreferredPage(shop.Id);
        var metadata = shopMetadata.Get(shop.Id);
        menu.Items.Add(ShopActionAsync(pages.Length == 0 ? "打开后台" : "切换到店铺", shop, () => OpenShopAsync(shop)));
        menu.Items.Add(ShopActionAsync("刷新当前页面", shop, async () =>
        { if (PreferredPage(shop.Id) is { } target) { Pages.SelectedItem = target.Tab; await ReloadPageAsync(target); } }, page is { Failed: true } || page?.Core is not null));
        menu.Items.Add(ShopAction("返回后台首页", shop, () =>
        { if (PreferredPage(shop.Id) is { Failed: false, Core: { } core } target) { Pages.SelectedItem = target.Tab; core.Navigate(shop.Platform.Home.AbsoluteUri); } }, page is { Failed: false, Core: not null }));
        Separator(menu);
        menu.Items.Add(ShopAction("重命名店铺", shop, () => EditShop(shop)));
        var avatar = ShopAction("设置店铺头像", shop, () => SetShopAvatar(new MenuItem { DataContext = registry.RequireShop(shop.Id) }, new RoutedEventArgs()));
        avatar.DataContext = shop;
        menu.Items.Add(avatar);
        AddAvatarSyncMenu(menu, shop);
        menu.Items.Add(ShopAction("恢复默认头像", shop, () =>
        {
            avatarPolicy.SetEnabled(shop.Id, false);
            var updated = registry.ResetAvatar(shop.Id);
            RefreshShopList(); ShopList.SelectedItem = updated;
        }, shop.AvatarPath is not null));
        menu.Items.Add(ShopAction("复制店铺名称", shop, () => Clipboard.SetText(registry.RequireShop(shop.Id).Name)));
        menu.Items.Add(ShopAction("店铺备注", shop, () =>
        {
            if (shopMetadata.LoadWarning is { } warning) throw new InvalidDataException(warning);
            new ShopNotesDialog(shop, metadata.Notes, notes => shopMetadata.Set(shop.Id, notes, metadata.Mark)) { Owner = this }.ShowDialog();
        }));
        var marks = MenuAction("店铺标记", null);
        foreach (var label in ShopMetadata.Marks.Prepend("无标记"))
        {
            var mark = label == "无标记" ? "" : label;
            var item = ShopAction(label, shop, () => shopMetadata.Set(shop.Id, metadata.Notes, mark));
            item.IsCheckable = true; item.IsChecked = metadata.Mark == mark;
            marks.Items.Add(item);
        }
        menu.Items.Add(marks);
        Separator(menu);
        var move = MenuAction("移至分组", null);
        foreach (var destination in sidebarLayout.AllGroups)
        {
            var item = ShopAction(destination.Name, shop, () =>
            {
                if (sidebarGroups.TryGetValue(destination.Id, out var view)) view.IsExpanded = true;
                ChangeSidebar(() => sidebarLayout.MoveShop(shop.Id, destination.Id), shop.Id);
            });
            item.IsCheckable = true; item.IsChecked = sidebarLayout.GroupId(shop.Id) == destination.Id;
            move.Items.Add(item);
        }
        menu.Items.Add(move);
        var peers = sidebarLayout.OrderedShops().Where(item => sidebarLayout.GroupId(item.Id) == sidebarLayout.GroupId(shop.Id)).ToArray();
        menu.Items.Add(ShopAction("移到组内顶部", shop, () => ChangeSidebar(() => sidebarLayout.MoveShop(shop.Id, sidebarLayout.GroupId(shop.Id), peers[0].Id), shop.Id), peers.Length > 1 && peers[0].Id != shop.Id));
        menu.Items.Add(ShopAction("移到组内底部", shop, () => ChangeSidebar(() => sidebarLayout.MoveShop(shop.Id, sidebarLayout.GroupId(shop.Id), peers[^1].Id, after: true), shop.Id), peers.Length > 1 && peers[^1].Id != shop.Id));
        menu.Items.Add(MenuAction("新建分组", CreateSidebarGroup));
        Separator(menu);
        menu.Items.Add(ShopActionAsync("关闭此店铺全部页面", shop, () => CloseShopPagesAsync(shop.Id), pages.Length != 0));
        menu.Items.Add(ShopActionAsync("删除店铺…", shop, () => DeleteShopAsync(shop)));
        AddRecentlyDeleted(menu);
    }

    private void Separator(ContextMenu menu) => menu.Items.Add(new Separator { Style = (Style)FindResource("BrandMenuSeparator") });
    private void AddRecentlyDeleted(ContextMenu menu)
    {
        var item = MenuAction("最近删除", () => ShowRecentlyDeleted(this, new RoutedEventArgs()));
        item.InputGestureText = registry.DeletedShops.Count.ToString();
        menu.Items.Add(item);
    }
    private MenuItem ShopAction(string title, Shop shop, Action action, bool enabled = true) =>
        ShopActionAsync(title, shop, () => { action(); return Task.CompletedTask; }, enabled);
    private MenuItem ShopActionAsync(string title, Shop shop, Func<Task> action, bool enabled = true)
    {
        var item = MenuAction(title, null);
        item.IsEnabled = enabled && !closingShops.Contains(shop.Id) && !savingExit && !exitSaved;
        item.Click += async (_, e) =>
        {
            e.Handled = true;
            if (!item.IsEnabled || closingShops.Contains(shop.Id)) return;
            try { registry.RequireShop(shop.Id); await action(); }
            catch (Exception error)
            { NoticeDialog.Show(this, $"{title.TrimEnd('…')}未完成。\n\n{error.Message}", "百川汇 · 店铺操作", warning: true); }
        };
        return item;
    }

    private async Task SaveShopSessionAsync(Guid id)
    {
        var representative = ShopPages(id).FirstOrDefault(page => page.Initialized && !page.Failed && page.Core is not null);
        if (representative is not null) await sessions.SaveAsync(representative.Browser);
    }

    private async Task CloseShopPagesAsync(Guid id)
    {
        if (!closingShops.Add(id)) return;
        try
        {
            await SaveShopSessionAsync(id);
            foreach (var page in ShopPages(id)) RemovePage(page);
        }
        finally { closingShops.Remove(id); }
    }

    private async Task DeleteShopAsync(Shop shop)
    {
        if (!NoticeDialog.Confirm(this, $"将「{shop.Name}」移入最近删除？\n\n该店铺的全部页面会保存会话后关闭。原店铺 ID、头像、备注、分组及浏览器资料保留，可通过“文件 → 最近删除”恢复。",
                "百川汇 · 删除店铺", "移入最近删除")) return;
        if (!closingShops.Add(shop.Id)) return;
        try
        {
            await SaveShopSessionAsync(shop.Id);
            sidebarLayout.RememberPositions();
            registry.DeleteShop(shop.Id);
            foreach (var page in ShopPages(shop.Id)) RemovePage(page);
            RefreshShopList();
        }
        finally { closingShops.Remove(shop.Id); }
    }

    private void ShowRecentlyDeleted(object sender, RoutedEventArgs e)
    {
        if (registry.DeletedLoadWarning is { } warning)
        { NoticeDialog.Show(this, warning, "百川汇 · 最近删除", warning: true); return; }
        new RecentlyDeletedDialog(registry, id =>
        {
            var restored = registry.RestoreShop(id);
            if (sidebarGroups.TryGetValue(sidebarLayout.GroupId(id), out var group)) group.IsExpanded = true;
            AllStores.IsChecked = true; StoreSearch.Clear(); RefreshShopList();
            ShopList.SelectedItem = restored; ShopList.ScrollIntoView(restored);
        }) { Owner = this }.ShowDialog();
    }
}
