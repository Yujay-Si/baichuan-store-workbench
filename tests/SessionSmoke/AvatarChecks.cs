using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyAvatarsAsync(string directory)
    {
        VerifyAvatarPolicies(directory);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var origin = new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/");
        using var stop = new CancellationTokenSource();
        var imageA = AvatarImage(Colors.MediumPurple); var imageB = AvatarImage(Colors.Teal);
        var requests = 0;
        var serverTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var socket = await server.AcceptTcpClientAsync(stop.Token);
                    using var stream = socket.GetStream();
                    var buffer = new byte[8192];
                    var size = await stream.ReadAsync(buffer, stop.Token);
                    if (size == 0) continue;
                    var request = Encoding.ASCII.GetString(buffer, 0, size);
                    var path = request.Split(' ').ElementAtOrDefault(1) ?? "/";
                    byte[] body; string type;
                    if (path.Contains(".png")) { body = path.Contains("b.png") ? imageB : imageA; type = "image/png"; requests++; }
                    else
                    {
                        var kind = path.Trim('/');
                        var html = kind switch
                        {
                            "none" => "<img class='platform-logo' src='/a.png'><div class='goods-card'><img class='shop-avatar' src='/b.png'></div>",
                            "ambiguous" => "<img class='shop-avatar' src='/a.png'><img class='shop-avatar' src='/b.png'>",
                            "css" => "<style>.shop-avatar{background-image:url('/b.png');width:64px;height:64px}</style><div class='shop-avatar'></div>",
                            "dynamic" => "<div id='root'></div><script>setTimeout(()=>{document.getElementById('root').innerHTML=\"<img class='shop-avatar' src='/a.png'>\"},1500)</script>",
                            "layout-pdd" => "<div class='mms-header__user-info'><div class='user-info-top'><div class='avatar'><img src='/a.png'></div></div></div>",
                            "layout-taobao" or "layout-tmall" => "<div class='user-area-pop-up-panel'><img class='icon--fixture' src='/a.png'></div>",
                            "layout-jd" => "<img class='shop-menu-account__right-avatar' src='/b.png'><div class='shop-base'><img class='shop-base__img' src='/a.png'></div>",
                            "layout-douyin" => "<div class='index_headerShopName__fixture'><div class='index_avatar__fixture'><img class='index_logo__fixture' src='/a.png'></div></div>",
                            "layout-weixin" => "<div class='header-v2'><div class='btn-wrp'><img class='rounded-full' src='/a.png'></div></div>",
                            "layout-kuaishou" => "<div class='kwaishop_seller_main_pc_header'><div class='seller-main-avatar-image'><img src='/a.png'></div></div>",
                            "jd-personal" => "<img class='shop-menu-account__right-avatar' src='/b.png'>",
                            _ => "<div class='shop-info'><img class='avatar' src='" + (kind == "b" ? "/b.png" : "/a.png") + "'></div>"
                        };
                        body = Encoding.UTF8.GetBytes("<!doctype html><html><style>img{width:64px;height:64px}body{margin:25px}</style>" + html + "</html>"); type = "text/html; charset=utf-8";
                    }
                    var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, stop.Token); await stream.WriteAsync(body, stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        var root = Path.Combine(directory, "isolated"); Directory.CreateDirectory(root);
        var registry = new StoreRegistry(root);
        var a = registry.Add("新增店铺A", Platform.All[0]); var b = registry.Add("同平台店铺B", Platform.All[0]);
        var settings = new AvatarSyncPolicy(registry);
        using var sync = new AvatarSynchronizer(registry, settings, origin);
        var viewA = new WebView2(); var viewB = new WebView2();
        var panel = new StackPanel(); panel.Children.Add(viewA); panel.Children.Add(viewB);
        var window = new Window { Content = panel, Width = 600, Height = 600, Title = "头像同步独立测试" }; window.Show();
        try
        {
            await new ShopBrowserSessions(root).InitializeAsync(a.Id, viewA);
            await new ShopBrowserSessions(root).InitializeAsync(b.Id, viewB);
            await sync.AttachAsync(a.Id, viewA.CoreWebView2); await sync.AttachAsync(b.Id, viewB.CoreWebView2);
            await Navigate(viewA, "a");
            var result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (!result.Updated || registry.RequireShop(a.Id).AvatarImage is null) throw new InvalidOperationException("New shop did not acquire its existing page avatar: " + result.Status);
            var pathA = registry.RequireShop(a.Id).AvatarPath!;
            var registryBytes = File.ReadAllBytes(Path.Combine(root, "shops.json"));
            result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (result.Updated || !File.ReadAllBytes(Path.Combine(root, "shops.json")).SequenceEqual(registryBytes)) throw new InvalidOperationException("Unchanged avatar rewrote the registry.");
            await Navigate(viewB, "b");
            result = await sync.SyncAsync(b.Id, viewB.CoreWebView2, () => true, true, CancellationToken.None);
            if (!result.Updated || pathA == registry.RequireShop(b.Id).AvatarPath || registry.RequireShop(a.Id).AvatarPath != pathA) throw new InvalidOperationException("Same-platform avatars were mixed.");
            settings.SetEnabled(a.Id, false);
            await Navigate(viewA, "b");
            await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (registry.RequireShop(a.Id).AvatarPath != pathA) throw new InvalidOperationException("Manual pause was overwritten.");
            settings.SetEnabled(a.Id, true);
            await Navigate(viewA, "none");
            result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (result.Updated || registry.RequireShop(a.Id).AvatarPath != pathA) throw new InvalidOperationException("Platform/product image replaced a shop avatar.");
            await Navigate(viewA, "ambiguous");
            result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (!result.Status.Contains("多个") || result.Updated) throw new InvalidOperationException("Ambiguous avatar candidates were not rejected.");
            await Navigate(viewA, "login");
            result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (result.Updated) throw new InvalidOperationException("Login page image was accepted.");
            await Navigate(viewA, "css");
            var beforeRequests = requests;
            result = await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
            if (!result.Updated || requests != beforeRequests) throw new InvalidOperationException("CSS/background avatar did not reuse its existing response: " + result.Status);
            using (var fallback = new AvatarSynchronizer(registry, settings, origin))
            {
                beforeRequests = requests;
                var fetched = await fallback.SyncAsync(a.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
                if (fetched.ErrorKind is not null || requests <= beforeRequests) throw new InvalidOperationException("Public-image fallback download failed.");
            }
            var currentPath = registry.RequireShop(a.Id).AvatarPath;
            await Navigate(viewA, "a");
            await sync.SyncAsync(a.Id, viewA.CoreWebView2, () => false, true, CancellationToken.None);
            if (registry.RequireShop(a.Id).AvatarPath != currentPath) throw new InvalidOperationException("Stale/deleted page callback changed avatar state.");
            if (!new AvatarSyncPolicy(new StoreRegistry(root)).Enabled(registry.RequireShop(a.Id))) throw new InvalidOperationException("Automatic avatar preference did not survive restart.");
            foreach (var platform in Platform.All)
            {
                var sample = registry.Add("布局测试" + platform.Id, platform);
                await Navigate(viewA, "layout-" + platform.Id);
                var matched = await sync.SyncAsync(sample.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None);
                if (!matched.Updated) throw new InvalidOperationException("Verified layout fixture failed: " + platform.Id + " " + matched.Status);
            }
            var jd = registry.Add("京东操作员排除", Platform.All.Single(platform => platform.Id == "jd"));
            await Navigate(viewA, "jd-personal");
            if ((await sync.SyncAsync(jd.Id, viewA.CoreWebView2, () => true, true, CancellationToken.None)).Updated)
                throw new InvalidOperationException("JD operator portrait was mistaken for the store logo.");
            Console.WriteLine("PASS new-shop default sync, same-platform isolation, content cache dedup, manual pause/resume, login/platform/product rejection, ambiguous candidates, CSS image download/Chromium decode, stale context cancellation and restart");
        }
        finally { viewA.Dispose(); viewB.Dispose(); window.Close(); }

        var liveRoot = Path.Combine(directory, "automatic"); Directory.CreateDirectory(liveRoot);
        var liveRegistry = new StoreRegistry(liveRoot);
        var added = liveRegistry.Add("新增加并登录的店铺", Platform.All[0]);
        var app = new MainWindow(liveRegistry, new ShopBrowserSessions(liveRoot), origin); app.Show();
        try
        {
            var addPage = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var initialize = typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var page = addPage.Invoke(app, new object[] { added, true })!;
            if (!await (Task<bool>)initialize.Invoke(app, new[] { page })!) throw new InvalidOperationException("Auto-sync page initialization failed.");
            var browser = ((Grid)app.FindName("BrowserHost")).Children.OfType<WebView2>().Single();
            await Navigate(browser, "dynamic");
            for (var i = 0; i < 120 && liveRegistry.RequireShop(added.Id).AvatarPath is null; i++) await Task.Delay(100);
            if (liveRegistry.RequireShop(added.Id).AvatarImage is null) throw new InvalidOperationException("Delayed login/SPA avatar was not synchronized automatically.");
            Screenshot(app, Path.Combine(directory, "new-shop-auto-avatar.png"));
            Console.WriteLine("PASS actual MainWindow navigation/delayed SPA scheduling updates a newly added shop without manual upload/sync");
        }
        finally
        {
            var closed = new TaskCompletionSource(); app.Closed += (_, _) => closed.TrySetResult(); app.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stop.Cancel(); await serverTask;
        }
        async Task Navigate(WebView2 view, string path)
        {
            var loaded = new TaskCompletionSource();
            void Done(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) { if (e.IsSuccess) loaded.TrySetResult(); }
            view.CoreWebView2.NavigationCompleted += Done;
            try { view.CoreWebView2.Navigate(new Uri(origin, path).AbsoluteUri); await loaded.Task.WaitAsync(TimeSpan.FromSeconds(8)); await Task.Delay(100); }
            finally { view.CoreWebView2.NavigationCompleted -= Done; }
        }
    }

    private static byte[] AvatarImage(Color color)
    {
        var bytes = new byte[128 * 128 * 4];
        for (var i = 0; i < bytes.Length; i += 4) { bytes[i] = color.B; bytes[i + 1] = color.G; bytes[i + 2] = color.R; bytes[i + 3] = 255; }
        var bitmap = BitmapSource.Create(128, 128, 96, 96, PixelFormats.Bgra32, null, bytes, 128 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private static void VerifyAvatarPolicies(string directory)
    {
        foreach (var platform in Platform.All)
        {
            if (!AvatarSourcePolicy.PageAllowed(platform.Id, platform.Home)) throw new InvalidOperationException("Configured platform home was rejected.");
            if (AvatarSourcePolicy.PageAllowed(platform.Id, new Uri(platform.Home, "/login")) || AvatarSourcePolicy.PageAllowed(platform.Id, new Uri(platform.Home, "/#/login")) || AvatarSourcePolicy.PageAllowed(platform.Id, new Uri("https://example.com/"))
                || AvatarSourcePolicy.ImageAllowed(platform.Id, new Uri("http://127.0.0.1/avatar.png")) || AvatarSourcePolicy.ImageAllowed(platform.Id, new Uri("https://pddpic.com.evil.test/a.png")))
                throw new InvalidOperationException("Avatar origin/login/private endpoint policy failed.");
        }
        var root = Path.Combine(directory, "policy"); Directory.CreateDirectory(root);
        var registry = new StoreRegistry(root); var shop = registry.Add("新店默认", Platform.All[0]);
        var policy = new AvatarSyncPolicy(registry);
        if (!policy.Enabled(shop)) throw new InvalidOperationException("New shops do not default to automatic avatars.");
        var manual = Path.Combine(root, "manual.png"); File.WriteAllBytes(manual, AvatarImage(Colors.Coral));
        shop = registry.SetAvatar(shop, manual);
        if (policy.Enabled(shop)) throw new InvalidOperationException("Legacy manual avatar was not preserved.");
        policy.SetEnabled(shop.Id, true);
        if (!new AvatarSyncPolicy(registry).Enabled(shop)) throw new InvalidOperationException("Explicit preference was not persisted.");
        policy.SetEnabled(shop.Id, false);
        registry.ResetAvatar(shop.Id);
        if (new AvatarSyncPolicy(registry).Enabled(registry.RequireShop(shop.Id))) throw new InvalidOperationException("Default initials did not remain paused after reset.");
        Console.WriteLine("PASS eight platform home policies, sign-in/untrusted/private-image rejection, new-shop auto default, legacy manual preservation and explicit persisted modes");
    }
}
