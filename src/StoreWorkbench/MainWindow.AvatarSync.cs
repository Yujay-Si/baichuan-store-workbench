using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace StoreWorkbench;

public partial class MainWindow
{
    private readonly AvatarSyncPolicy avatarPolicy;
    private readonly AvatarSynchronizer avatarSync;
    private readonly CancellationTokenSource avatarLifetime = new();
    private readonly DispatcherTimer avatarTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private void InitializeAvatarSync()
    {
        avatarTimer.Tick += async (_, _) =>
        {
            foreach (var page in Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag).GroupBy(page => page.Shop.Id)
                .Select(group => group.OrderByDescending(page => page.IsHome).First()).ToArray())
                await SyncAvatarAsync(page, false);
        };
        avatarTimer.Start();
    }
    private void ScheduleAvatarSync(Page page)
    {
        var epoch = page.AvatarEpoch;
        _ = Delayed();
        async Task Delayed()
        {
            try
            {
                foreach (var delay in new[] { 1200, 4000, 8000 })
                {
                    await Task.Delay(delay, avatarLifetime.Token);
                    if (page.Closed || page.AvatarEpoch != epoch || avatarLifetime.IsCancellationRequested) return;
                    await SyncAvatarAsync(page, false);
                }
            }
            catch (OperationCanceledException) when (avatarLifetime.IsCancellationRequested) { }
        }
    }
    private async Task<AvatarSyncResult> SyncAvatarAsync(Page page, bool force)
    {
        if (avatarLifetime.IsCancellationRequested || page.Closed || page.Failed || page.Core is null || closingShops.Contains(page.Shop.Id)
            || savingExit || exitSaved || !registry.Shops.Any(shop => shop.Id == page.Shop.Id)) return new(false, "请先打开并登录店铺后台");
        if (!force && ShopPages(page.Shop.Id).OrderByDescending(item => item.IsHome).FirstOrDefault() != page) return new(false, "等待后台首页同步");
        var core = page.Core;
        var epoch = page.AvatarEpoch;
        var result = await avatarSync.SyncAsync(page.Shop.Id, core, () =>
            !avatarLifetime.IsCancellationRequested && !page.Closed && page.AvatarEpoch == epoch && ReferenceEquals(page.Core, core)
            && !closingShops.Contains(page.Shop.Id) && registry.Shops.Any(shop => shop.Id == page.Shop.Id) && !savingExit && !exitSaved,
            force, avatarLifetime.Token);
        if (result.Updated)
        {
            foreach (var item in ShopPages(page.Shop.Id)) item.Shop = registry.RequireShop(page.Shop.Id);
            RefreshShopList();
        }
        return result;
    }
    private void AddAvatarSyncMenu(ContextMenu menu, Shop shop)
    {
        var enabled = avatarPolicy.Enabled(shop);
        var toggle = ShopAction("自动同步店铺头像", shop, () =>
        {
            avatarPolicy.SetEnabled(shop.Id, !enabled);
            if (!enabled && PreferredPage(shop.Id) is { } page) ScheduleAvatarSync(page);
        });
        toggle.IsCheckable = true; toggle.IsChecked = enabled;
        toggle.ToolTip = enabled ? avatarSync.Status(shop.Id) : "手动头像优先，勾选后使用平台现有店铺头像";
        menu.Items.Add(toggle);
        var sync = ShopActionAsync("立即同步店铺头像", shop, async () =>
        {
            if (PreferredPage(shop.Id) is not { } page) return;
            avatarPolicy.SetEnabled(shop.Id, true);
            var result = await SyncAvatarAsync(page, true);
            if (!result.Updated && result.Status != "店铺头像已同步") NoticeDialog.Show(this, result.Status, "百川汇 · 同步头像");
        }, ShopPages(shop.Id).Any(page => page.Core is not null));
        sync.ToolTip = avatarSync.Status(shop.Id);
        menu.Items.Add(sync);
    }
}
