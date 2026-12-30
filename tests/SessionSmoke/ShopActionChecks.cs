using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyShopActionsAsync(string directory, Uri origin)
    {
        VerifyShopActionStorage(Path.Combine(directory, "storage"));
        var ui = Path.Combine(directory, "ui");
        Directory.CreateDirectory(ui);
        var registry = new StoreRegistry(ui);
        var a = registry.Add("A 操作店铺", Platform.All[0]);
        var b = registry.Add("B 其他店铺", Platform.All[1]);
        var layout = new SidebarLayout(registry);
        var group = layout.CreateGroup("测试分组");
        layout.MoveShop(a.Id, group.Id); layout.MoveShop(b.Id, group.Id);
        var avatarFile = Path.Combine(ui, "source-avatar.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new BitmapImage(Platform.All[0].LogoUri)));
        using (var stream = File.Create(avatarFile)) encoder.Save(stream);
        a = registry.SetAvatar(a, avatarFile);
        var window = new MainWindow(registry, new ShopBrowserSessions(ui));
        window.Show();
        var list = (ListBox)window.FindName("ShopList");
        var tabs = (TabControl)window.FindName("Pages");
        var host = (Grid)window.FindName("BrowserHost");
        var add = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var initialize = typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            await Task.Delay(100);
            var context = await Open(a.Id);
            foreach (var label in new[] { "打开后台", "刷新当前页面", "返回后台首页", "重命名店铺", "设置店铺头像", "恢复默认头像", "复制店铺名称", "店铺备注", "店铺标记", "移至分组", "移到组内顶部", "移到组内底部", "关闭此店铺全部页面", "删除店铺…", "最近删除" })
                _ = Menu(context, label);
            if (Menu(context, "刷新当前页面").IsEnabled || Menu(context, "返回后台首页").IsEnabled || Menu(context, "关闭此店铺全部页面").IsEnabled)
                throw new InvalidOperationException("Closed-store page actions should be disabled.");
            Menu(context, "恢复默认头像").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            if (registry.RequireShop(a.Id).AvatarPath is not null || !File.Exists(a.AvatarPath))
                throw new InvalidOperationException("Reset avatar removed the original image or did not reset the display.");

            context = await Open(a.Id);
            Menu(context, "移到组内底部").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            if (!list.Items.OfType<Shop>().Select(shop => shop.Id).SequenceEqual(new[] { b.Id, a.Id }))
                throw new InvalidOperationException("Move-to-bottom sorted the wrong shop.");
            context = await Open(a.Id);
            Menu(context, "移到组内顶部").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;

            context = await Open(a.Id);
            Modal<ShopEditor>(() => Menu(context, "重命名店铺").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            {
                ((TextBox)dialog.FindName("NameInput")).Text = "A 新名称";
                ((Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            context.IsOpen = false;
            a = registry.RequireShop(a.Id);
            if (a.Name != "A 新名称") throw new InvalidOperationException("Context rename failed.");

            context = await Open(a.Id);
            Modal<ShopNotesDialog>(() => Menu(context, "店铺备注").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            {
                ((TextBox)dialog.FindName("NotesInput")).Text = "负责人：测试\n主营：厨具";
                Screenshot(dialog, Path.Combine(directory, "notes-dialog.png"));
                ((Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            context.IsOpen = false;
            context = await Open(a.Id);
            var marks = Menu(context, "店铺标记");
            marks.IsSubmenuOpen = true;
            Menu(marks, "待处理").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            await Task.Delay(60);
            var details = new ShopMetadata(registry).Get(a.Id);
            if (details.Mark != "待处理" || !details.Notes.Contains("负责人"))
                throw new InvalidOperationException("Notes/mark did not persist.");
            if (!Visuals<TextBlock>(Row(a.Id)).Any(text => text.Text == "待处理" && text.IsVisible))
                throw new InvalidOperationException("Saved mark did not update the shop card.");
            a = registry.SetAvatar(a, avatarFile);

            var first = await AddLocalPage(a, isHome: true);
            var popup = await AddLocalPage(a, isHome: false);
            var other = await AddLocalPage(b, isHome: true);
            first.CoreWebView2.CookieManager.AddOrUpdateCookie(first.CoreWebView2.CookieManager.CreateCookie("action-session", "alpha", origin.Host, "/"));
            other.CoreWebView2.CookieManager.AddOrUpdateCookie(other.CoreWebView2.CookieManager.CreateCookie("action-session", "beta", origin.Host, "/"));
            context = await Open(a.Id);
            var oldCount = tabs.Items.Count;
            Menu(context, "切换到店铺").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            await Task.Delay(80);
            if (tabs.Items.Count != oldCount || !popup.IsVisible || first.IsVisible || other.IsVisible)
                throw new InvalidOperationException("Switching shop opened duplicate tabs or selected the wrong shop.");

            var reloads = 0;
            popup.CoreWebView2.NavigationStarting += (_, e) => { if (e.Uri.StartsWith(origin.AbsoluteUri)) reloads++; };
            context = await Open(a.Id);
            Menu(context, "刷新当前页面").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            await Until(() => reloads > 0);
            var homes = 0;
            popup.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (e.Uri == a.Platform.Home.AbsoluteUri) { homes++; e.Cancel = true; }
            };
            context = await Open(a.Id);
            Menu(context, "返回后台首页").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            await Until(() => homes > 0);

            context = await Open(a.Id);
            Modal<NoticeDialog>(() => Menu(context, "删除店铺…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog => dialog.Close());
            context.IsOpen = false;
            if (registry.Shops.Count != 2 || tabs.Items.Count != 3)
                throw new InvalidOperationException("Cancelling deletion changed shops or pages.");
            context = await Open(a.Id);
            Modal<NoticeDialog>(() => Menu(context, "删除店铺…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            {
                Screenshot(dialog, Path.Combine(directory, "delete-confirmation.png"));
                ((Button)dialog.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            context.IsOpen = false;
            await Until(() => registry.Shops.Count == 1 && tabs.Items.Count == 1);
            if (registry.DeletedShops.Single().Shop.Id != a.Id || !other.IsVisible || registry.RequireShop(b.Id).Name != b.Name)
                throw new InvalidOperationException("Deletion affected another shop.");
            if (!Directory.Exists(Path.Combine(ui, "Profiles", a.Id.ToString("N"))))
                throw new InvalidOperationException("Deletion removed the browser profile.");

            var fileMenu = (MenuItem)((Menu)window.FindName("MainMenu")).Items[0];
            Modal<RecentlyDeletedDialog>(() => Menu(fileMenu, "最近删除").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
            {
                var deleted = (ListBox)dialog.FindName("DeletedList");
                if (deleted.Items.Count != 1) throw new InvalidOperationException("Recently Deleted missed its entry.");
                deleted.SelectedIndex = 0;
                Screenshot(dialog, Path.Combine(directory, "recently-deleted.png"));
                ((Button)dialog.FindName("RestoreButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Close();
            });
            if (registry.RequireShop(a.Id).Name != a.Name || registry.RequireShop(a.Id).AvatarPath != a.AvatarPath || !File.Exists(a.AvatarPath) || registry.DeletedShops.Count != 0
                || !list.Items.OfType<Shop>().Select(shop => shop.Id).SequenceEqual(new[] { a.Id, b.Id })
                || new SidebarLayout(registry).GroupId(a.Id) != group.Id || new ShopMetadata(registry).Get(a.Id).Mark != "待处理")
                throw new InvalidOperationException("Restore lost identity, group, order or metadata.");
            var restoredView = await AddLocalPage(registry.RequireShop(a.Id), isHome: true);
            var cookie = (await restoredView.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).Single(c => c.Name == "action-session").Value;
            if (cookie != "alpha" || (await other.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).Single(c => c.Name == "action-session").Value != "beta")
                throw new InvalidOperationException("Restore did not preserve isolated session cookies.");
            await AddLocalPage(a, isHome: false);
            context = await Open(a.Id);
            Screenshot(context, Path.Combine(directory, "shop-actions-menu.png"));
            Menu(context, "关闭此店铺全部页面").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.IsOpen = false;
            await Until(() => tabs.Items.Count == 1);
            if (!other.IsVisible || registry.Shops.Count != 2)
                throw new InvalidOperationException("Close-all changed another store or removed its registry entry.");
            Console.WriteLine("PASS menu state, avatar reset, top/bottom ordering, rename, notes/mark display, targeted switch/reload/home, delete cancel/confirm, Recently Deleted restore, original profile/cookie isolation and targeted close-all");

            ListBoxItem Row(Guid id) { list.UpdateLayout(); return Visuals<ListBoxItem>(list).First(row => row.DataContext is Shop shop && shop.Id == id); }
            async Task<ContextMenu> Open(Guid id) { await RightClickSidebar(Row(id)); return list.ContextMenu; }
            async Task<WebView2> AddLocalPage(Shop shop, bool isHome)
            {
                var page = add.Invoke(window, new object[] { shop, isHome })!;
                if (!await (Task<bool>)initialize.Invoke(window, new[] { page })!) throw new InvalidOperationException("Local test page failed to initialize.");
                var view = host.Children.OfType<WebView2>().Last();
                var loaded = new TaskCompletionSource();
                view.CoreWebView2.NavigationCompleted += (_, e) => { if (e.IsSuccess) loaded.TrySetResult(); };
                view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri) && e.Uri != "about:blank") e.Cancel = true; };
                view.CoreWebView2.Navigate(origin.AbsoluteUri);
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12));
                return view;
            }
            void Modal<T>(Action open, Action<T> inspect) where T : Window
            {
                Exception? failure = null;
                var observed = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
                timer.Tick += (_, _) =>
                {
                    var dialog = window.OwnedWindows.OfType<T>().SingleOrDefault();
                    if (dialog is null) return;
                    observed = true; timer.Stop();
                    try { inspect(dialog); }
                    catch (Exception error) { failure = error; dialog.Close(); }
                };
                timer.Start();
                try { open(); }
                finally { timer.Stop(); }
                if (failure is not null) throw failure;
                if (!observed) throw new InvalidOperationException($"Expected dialog {typeof(T).Name} was not shown.");
            }
        }
        finally
        {
            if (window.IsLoaded)
            {
                var closed = new TaskCompletionSource();
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private static async Task Until(Func<bool> condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? description = null)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(60);
        if (!condition()) throw new InvalidOperationException("Timed out waiting for: " + description);
    }

    private static void VerifyShopActionStorage(string directory)
    {
        Directory.CreateDirectory(directory);
        var registry = new StoreRegistry(directory);
        var a = registry.Add("A", Platform.All[0]); var b = registry.Add("B", Platform.All[1]);
        var layout = new SidebarLayout(registry);
        var group = layout.CreateGroup("品牌"); layout.MoveShop(a.Id, group.Id); layout.MoveShop(b.Id, group.Id); layout.RememberPositions();
        var metadata = new ShopMetadata(registry); metadata.Set(a.Id, "保留备注", "常用");
        var profile = Path.Combine(directory, "Profiles", a.Id.ToString("N")); Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "keep.txt"), "profile sentinel");
        var before = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
        Directory.CreateDirectory(Path.Combine(directory, "shops.json.pending"));
        try
        {
            MustFail(() => registry.DeleteShop(a.Id));
            if (registry.Shops.Count != 2 || registry.DeletedShops.Count != 0 || !File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(before))
                throw new InvalidOperationException("Failed delete changed the active registry.");
        }
        finally { Directory.Delete(Path.Combine(directory, "shops.json.pending")); }
        registry.DeleteShop(a.Id);
        registry = new StoreRegistry(directory);
        if (registry.DeletedShops.Single().Shop.Id != a.Id) throw new InvalidOperationException("Deletion did not survive a restart.");
        layout = new SidebarLayout(registry); layout.MoveShop(b.Id, group.Id);
        Directory.CreateDirectory(Path.Combine(directory, "shops.json.pending"));
        try
        {
            MustFail(() => registry.RestoreShop(a.Id));
            if (registry.DeletedShops.Count != 1 || registry.Shops.Count != 1) throw new InvalidOperationException("Failed restore changed state.");
        }
        finally { Directory.Delete(Path.Combine(directory, "shops.json.pending")); }
        registry.RestoreShop(a.Id);
        metadata = new ShopMetadata(registry);
        var restoredLayout = new SidebarLayout(registry);
        if (registry.DeletedShops.Count != 0 || registry.RequireShop(a.Id).Id != a.Id || restoredLayout.GroupId(a.Id) != group.Id
            || restoredLayout.OrderedShops().First().Id != a.Id || new ShopMetadata(registry).Get(a.Id).Notes != "保留备注"
            || File.ReadAllText(Path.Combine(profile, "keep.txt")) != "profile sentinel")
            throw new InvalidOperationException("Restore lost original identity, group, position, annotation or profile files.");
        try { registry.RestoreShop(a.Id); throw new InvalidOperationException("Duplicate restore was accepted."); } catch (ArgumentException) { }
        Directory.CreateDirectory(Path.Combine(directory, "deleted-shops.json.pending"));
        try { MustFail(() => registry.DeleteShop(b.Id)); if (registry.Shops.Count != 2) throw new InvalidOperationException("Archive write failure removed a shop."); }
        finally { Directory.Delete(Path.Combine(directory, "deleted-shops.json.pending")); }
        try { metadata.Set(a.Id, new string('x', 2001), "常用"); throw new InvalidOperationException("Oversized notes accepted."); } catch (ArgumentException) { }
        Directory.CreateDirectory(Path.Combine(directory, "shop-details.json.pending"));
        try
        {
            MustFail(() => metadata.Set(a.Id, "new", "待处理"));
            if (metadata.Get(a.Id).Notes != "保留备注") throw new InvalidOperationException("Failed notes write mutated in-memory state.");
        }
        finally { Directory.Delete(Path.Combine(directory, "shop-details.json.pending")); }
        File.WriteAllText(Path.Combine(directory, "deleted-shops.json"), "broken");
        var damaged = new StoreRegistry(directory);
        if (damaged.Shops.Count != 2 || damaged.DeletedLoadWarning is null) throw new InvalidOperationException("Damaged recycle bin blocked or silently overwrote active shops.");
        MustFail(() => damaged.DeleteShop(a.Id));
        Console.WriteLine("PASS archive-first crash/write-failure safety, restore restart/identity/order/group/profile preservation, duplicate restore rejection, metadata persistence/rollback and damaged-bin protection");
        static void MustFail(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
            throw new InvalidOperationException("Expected write failure was not reported.");
        }
    }
}
