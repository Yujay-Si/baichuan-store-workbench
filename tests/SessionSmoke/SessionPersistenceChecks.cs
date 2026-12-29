using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyCheckpointRestartAsync(string directory, Panel panel)
    {
        var shop = new StoreRegistry(directory).Shops.Single();
        using var view = new WebView2();
        panel.Children.Add(view);
        await new ShopBrowserSessions(directory).InitializeAsync(shop.Id, view);
        var cookie = (await view.CoreWebView2.CookieManager.GetCookiesAsync(null))
            .SingleOrDefault(c => c.Name == "checkpoint-session");
        if (cookie?.Value != "CHECKPOINT_TWO") throw new InvalidOperationException("Checkpoint did not survive exit without closing/saving.");
        panel.Children.Remove(view);
        Console.WriteLine("PASS fresh process recovers the automatic checkpoint after abrupt test-process exit");
    }

    private static async Task VerifySessionCheckpointAsync(string directory, Uri origin, bool abruptExit = false)
    {
        var registry = new StoreRegistry(directory);
        var shop = registry.Add("自动会话保存测试", Platform.All[0]);
        var sessions = new ShopBrowserSessions(directory);
        var window = new MainWindow(registry, sessions);
        window.Show();
        try
        {
            var page = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [shop, true])!;
            var view = ((Grid)window.FindName("BrowserHost")).Children.OfType<WebView2>().Single();
            await sessions.InitializeAsync(shop.Id, view);
            var timer = (System.Windows.Threading.DispatcherTimer)typeof(MainWindow)
                .GetField("sessionTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            timer.Interval = TimeSpan.FromMilliseconds(150);
            await Task.Delay(600);
            if (File.Exists(Path.Combine(view.CoreWebView2.Environment.UserDataFolder, "session-cookies.bin")))
                throw new InvalidOperationException("Automatic save ran before the page finished initialization.");
            timer.Interval = TimeSpan.FromSeconds(30);
            Console.WriteLine("PASS initializing pages cannot overwrite the recovery snapshot");
            if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [page])!) throw new InvalidOperationException("Checkpoint browser initialization failed.");
            var core = view.CoreWebView2;
            var cookie = core.CookieManager.CreateCookie("checkpoint-session", "CHECKPOINT_ONE", origin.Host, "/");
            core.CookieManager.AddOrUpdateCookie(cookie);
            core.Navigate(origin.AbsoluteUri);
            var snapshot = Path.Combine(core.Environment.UserDataFolder, "session-cookies.bin");
            var until = DateTime.UtcNow.AddSeconds(12);
            while (!File.Exists(snapshot) && DateTime.UtcNow < until) await Task.Delay(100);
            if (!File.Exists(snapshot)) throw new InvalidOperationException("Navigation did not save the active session before close.");
            Console.WriteLine("PASS navigation checkpoints an open store without requiring close");

            // A token may refresh through XHR without any navigation. Exercise the real dispatcher timer.
            timer.Interval = TimeSpan.FromMilliseconds(250);
            cookie.Value = "CHECKPOINT_TWO";
            core.CookieManager.AddOrUpdateCookie(cookie);
            var initial = File.GetLastWriteTimeUtc(snapshot);
            until = DateTime.UtcNow.AddSeconds(8);
            while (File.GetLastWriteTimeUtc(snapshot) == initial && DateTime.UtcNow < until) await Task.Delay(100);
            timer.Stop();
            core.CookieManager.DeleteAllCookies();
            await SessionCookieStore.RestoreAsync(core);
            if ((await core.CookieManager.GetCookiesAsync(null)).Single(c => c.Name == "checkpoint-session").Value != "CHECKPOINT_TWO")
                throw new InvalidOperationException("Timer did not checkpoint a refreshed token without navigation.");
            Console.WriteLine("PASS periodic checkpoint persists a refreshed token without navigation");
            if (abruptExit)
            {
                // This mode is only run against a disposable fixture; bypass WPF Closing and all final saves.
                Console.WriteLine("PASS test process exits without normal close or final session save");
                Environment.Exit(0);
            }
        }
        finally
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(12));
        }
    }

    private static async Task VerifySessionRestoreAsync(string directory, Panel panel)
    {
        var sessions = new ShopBrowserSessions(directory);
        using var view = new WebView2();
        panel.Children.Add(view);
        await sessions.InitializeAsync(Guid.NewGuid(), view);
        var core = view.CoreWebView2;
        var manager = core.CookieManager;
        void Set(string value)
        {
            var cookie = manager.CreateCookie("rotating-session", value, "example.test", "/");
            cookie.IsHttpOnly = true;
            cookie.IsSecure = true;
            cookie.SameSite = CoreWebView2CookieSameSiteKind.Strict;
            manager.AddOrUpdateCookie(cookie);
        }
        Set("OLD_TEST_VALUE");
        await sessions.SaveAsync(view);
        Set("NEW_TEST_VALUE");
        await SessionCookieStore.RestoreAsync(core);
        var current = (await manager.GetCookiesAsync(null)).Single(c => c.Name == "rotating-session");
        if (current.Value != "NEW_TEST_VALUE")
            throw new InvalidOperationException("Old snapshot overwrote the browser's newer session.");
        Console.WriteLine("PASS snapshot does not overwrite a newer live cookie");
        var persistent = manager.CreateCookie("rotating-session", "PERSISTENT_NEW_VALUE", "example.test", "/");
        persistent.Expires = DateTime.UtcNow.AddHours(1);
        manager.AddOrUpdateCookie(persistent);
        await SessionCookieStore.RestoreAsync(core);
        current = (await manager.GetCookiesAsync(null)).Single(c => c.Name == "rotating-session");
        if (current.Value != "PERSISTENT_NEW_VALUE" || current.IsSession || Math.Abs((current.Expires - persistent.Expires).TotalSeconds) > 1)
            throw new InvalidOperationException("Snapshot replaced a persistent cookie or changed its expiry.");
        Console.WriteLine("PASS native persistent cookies and their expiry take precedence");
        manager.DeleteAllCookies();
        await SessionCookieStore.RestoreAsync(core);
        current = (await manager.GetCookiesAsync(null)).Single(c => c.Name == "rotating-session");
        if (current.Value != "OLD_TEST_VALUE" || !current.IsHttpOnly || !current.IsSecure || !current.IsSession
            || current.SameSite != CoreWebView2CookieSameSiteKind.Strict)
            throw new InvalidOperationException("Missing session or its security attributes did not restore.");
        Console.WriteLine("PASS missing session restores with HttpOnly, Secure, SameSite and session lifetime");

        // Logout must replace the whole snapshot, including the case where there are no session cookies.
        manager.DeleteAllCookies();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => sessions.SaveAsync(view)));
        await SessionCookieStore.RestoreAsync(core);
        if ((await manager.GetCookiesAsync(null)).Any(c => c.Name == "rotating-session"))
            throw new InvalidOperationException("Logout resurrected a deleted session.");
        Console.WriteLine("PASS concurrent saves and empty logout snapshot");

        var snapshot = Path.Combine(core.Environment.UserDataFolder, "session-cookies.bin");
        File.WriteAllBytes(snapshot, [1, 2, 3, 4]);
        await SessionCookieStore.RestoreAsync(core);
        File.WriteAllBytes(snapshot, System.Security.Cryptography.ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes("[null]"), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        await SessionCookieStore.RestoreAsync(core);
        Set("HEALTHY_BROWSER_VALUE");
        if ((await manager.GetCookiesAsync(null)).Single(c => c.Name == "rotating-session").Value != "HEALTHY_BROWSER_VALUE")
            throw new InvalidOperationException("Damaged snapshot blocked the browser profile.");
        var log = File.ReadAllText(Path.Combine(core.Environment.UserDataFolder, "session-events.jsonl"));
        if (!log.Contains("restore-failed") || log.Contains("TEST_VALUE") || log.Contains("rotating-session") || log.Contains("example.test"))
            throw new InvalidOperationException("Recovery diagnostics missing or exposing sensitive cookie metadata.");
        Console.WriteLine("PASS corrupt snapshot degrades gracefully; diagnostics contain no cookie data");
        panel.Children.Remove(view);
    }
}
