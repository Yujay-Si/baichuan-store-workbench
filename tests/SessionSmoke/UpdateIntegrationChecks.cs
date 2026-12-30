using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;
using StoreWorkbench.Updates;

internal static partial class Program
{
    private sealed class FakeHandoff(string directory) : IUpdateHandoff
    {
        public int Calls { get; private set; }
        public TaskCompletionSource? Waiting { get; set; }
        public InstallTarget GetTarget() => new(directory, "unused-test-command");
        public async Task<PreparedInstall> PrepareAsync(VerifiedInstaller installer, InstallTarget target, CancellationToken cancellation)
        {
            Calls++;
            if (Waiting is not null) await Waiting.Task.WaitAsync(cancellation);
            Directory.CreateDirectory(directory);
            return new PreparedInstall(directory, Process.GetCurrentProcess());
        }
    }

    private static async Task VerifyUpdateExitAsync(string directory, Uri origin, bool enableTray = false)
    {
        UpdateDiagnostics.DirectoryOverride = Path.Combine(directory, "logs");
        var registry = new StoreRegistry(directory);
        var shop = registry.Add("更新保存验证", Platform.All[0]);
        var metadata = new ShopMetadata(registry);
        metadata.Set(shop.Id, "升级前备注", "常用");
        var identity = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
        var details = File.ReadAllBytes(Path.Combine(directory, "shop-details.json"));
        var window = new MainWindow(registry, new ShopBrowserSessions(directory));
        window.Show();
        if (enableTray) EnableTestTray(window, Guid.NewGuid());
        var add = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var initialize = typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        WebView2? browser = null;
        var fixture = new UpdateRelease(SemanticVersion.Parse("0.3.0"), "v0.3.0", ReleaseUpdateClient.ReleasesPage, DateTimeOffset.UtcNow, "test", null, null, null);
        var installer = new VerifiedInstaller(fixture, "not-executed.exe", new string('0', 64));
        try
        {
            var page = add.Invoke(window, new object[] { shop, true })!;
            if (!await (Task<bool>)initialize.Invoke(window, new[] { page })!) throw new InvalidOperationException("Update fixture browser failed to initialize");
            browser = ((Grid)window.FindName("BrowserHost")).Children.OfType<WebView2>().Single();
            browser.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri) && e.Uri != "about:blank") e.Cancel = true; };
            var cookie = browser.CoreWebView2.CookieManager.CreateCookie("update-session", "UPDATER_SECRET_ORIGINAL", origin.Host, "/");
            browser.CoreWebView2.CookieManager.AddOrUpdateCookie(cookie);
            await new ShopBrowserSessions(directory).SaveAsync(browser);
            var snapshot = Path.Combine(browser.CoreWebView2.Environment.UserDataFolder, "session-cookies.bin");
            var originalSnapshot = File.ReadAllBytes(snapshot);
            cookie.Value = "UPDATER_SECRET_SAVED";
            browser.CoreWebView2.CookieManager.AddOrUpdateCookie(cookie);

            var failedHost = new FakeHandoff(Path.Combine(directory, "failed-job"));
            using (var locked = File.Open(snapshot + ".pending", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                try { await window.BeginUpdateAsync(installer, failedHost, default); throw new InvalidOperationException("Save failure did not stop update"); }
                catch (UpdateFailure error) when (error.Code == "session.save_failed") { }
            }
            if (!window.IsLoaded || !window.IsEnabled || !File.Exists(Path.Combine(directory, "failed-job", "cancel"))
                || File.Exists(Path.Combine(directory, "failed-job", "go")) || !File.ReadAllBytes(snapshot).SequenceEqual(originalSnapshot))
                throw new InvalidOperationException("Failed save closed app, damaged original session or authorized an installer");
            Console.WriteLine("PASS real WebView2 session save failure stops update, keeps old app enabled and preserves original snapshot");

            var blockedHost = new FakeHandoff(Path.Combine(directory, "blocked-job")) { Waiting = new TaskCompletionSource() };
            using (var cancellation = new CancellationTokenSource())
            {
                var first = window.BeginUpdateAsync(installer, blockedHost, cancellation.Token);
                try { await window.BeginUpdateAsync(installer, blockedHost, default); throw new InvalidOperationException("Concurrent update accepted"); }
                catch (UpdateFailure error) when (error.Code == "update.busy") { }
                cancellation.Cancel();
                try { await first; throw new InvalidOperationException("Preparation did not cancel"); } catch (OperationCanceledException) { }
            }
            if (blockedHost.Calls != 1 || !window.IsEnabled) throw new InvalidOperationException("Concurrent/cancelled preparation damaged state");
            Console.WriteLine("PASS duplicate handoff is rejected and cancellation leaves current app usable");

            var cancelledHost = new FakeHandoff(Path.Combine(directory, "close-cancelled-job"));
            System.ComponentModel.CancelEventHandler cancelClose = (_, e) => e.Cancel = true;
            window.Closing += cancelClose;
            try
            {
                try { await window.BeginUpdateAsync(installer, cancelledHost, default); throw new InvalidOperationException("Cancelled exit proceeded"); }
                catch (UpdateFailure error) when (error.Code == "exit.cancelled") { }
                if (!window.IsLoaded || File.Exists(Path.Combine(directory, "close-cancelled-job", "go")))
                    throw new InvalidOperationException("Cancelled window close committed installation");
            }
            finally { window.Closing -= cancelClose; }
            Console.WriteLine("PASS cancelled window close cannot authorize an installer");

            var successfulHost = new FakeHandoff(Path.Combine(directory, "successful-job"));
            await window.BeginUpdateAsync(installer, successfulHost, default);
            if (!window.HasClosed || !File.Exists(Path.Combine(directory, "successful-job", "go")))
                throw new InvalidOperationException("Successful update did not save/close/commit in order");
            if (!File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(identity) ||
                !File.ReadAllBytes(Path.Combine(directory, "shop-details.json")).SequenceEqual(details))
                throw new InvalidOperationException("Update altered stable IDs or shop metadata");
            window = new MainWindow(new StoreRegistry(directory), new ShopBrowserSessions(directory));
            window.Show();
            page = add.Invoke(window, new object[] { shop, true })!;
            if (!await (Task<bool>)initialize.Invoke(window, new[] { page })!) throw new InvalidOperationException("Reopened browser failed");
            browser = ((Grid)window.FindName("BrowserHost")).Children.OfType<WebView2>().Single();
            var restored = (await browser.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).SingleOrDefault(item => item.Name == "update-session");
            if (restored?.Value != "UPDATER_SECRET_SAVED") throw new InvalidOperationException("Session restore after update exit failed");
            var logs = File.ReadAllText(Path.Combine(directory, "logs", "updates.log"));
            if (logs.Contains("UPDATER_SECRET") || logs.Contains(shop.Id.ToString())) throw new InvalidOperationException("Update log contains private shop information");
            Console.WriteLine("PASS saved session restores after normal update exit; fixed IDs, notes and private update logs preserved");
        }
        finally
        {
            if (!window.HasClosed)
            {
                var closed = new TaskCompletionSource(); window.Closed += (_, _) => closed.TrySetResult();
                if (enableTray) TrayMethod(window, "RequestExit"); else window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
            UpdateDiagnostics.DirectoryOverride = null;
        }
    }
}
