using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyShopTabsAsync(string directory, Uri origin)
    {
        var registry = new StoreRegistry(directory);
        var a = registry.Add("页面归组 A 店", Platform.All[0]);
        var b = registry.Add("页面归组 B 店", Platform.All[0]);
        var registryBefore = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
        var window = new MainWindow(registry, new ShopBrowserSessions(directory), origin) { Width = 1300, Height = 850 };
        window.Show();
        var tabs = (TabControl)window.FindName("Pages");
        var host = (Grid)window.FindName("BrowserHost");
        var navigationCount = 0;
        try
        {
            Console.WriteLine("START initializing local shop");
            var home = await Add(a);
            await home.View.CoreWebView2.ExecuteScriptAsync("document.title='订单管理'; document.body.innerHTML='<input id=note value=未提交的内容><div style=\"height:4000px\">订单列表</div>'; window.scrollTo(0,240); document.cookie='workspace=A;path=/';localStorage.setItem('workspace','A');window.originalPage=123");
            await Until(() => Label(home.Tab) == "订单管理");
            home.View.CoreWebView2.NavigationStarting += (_, _) => navigationCount++;
            Console.WriteLine("START real popup");
            var child = await Popup(home.View, "售后详情");
            var grandchild = await Popup(child.View, "凭证详情");
            if (tabs.Items.IndexOf(child.Tab) != tabs.Items.IndexOf(home.Tab) + 1
                || tabs.Items.IndexOf(grandchild.Tab) != tabs.Items.IndexOf(child.Tab) + 1)
                throw new InvalidOperationException("Popup was not inserted next to its opener.");
            await grandchild.View.CoreWebView2.ExecuteScriptAsync("document.title='凭证详情 - 已更新'");
            await Until(() => Label(grandchild.Tab) == "凭证详情 - 已更新");
            await Close(grandchild.Tab);
            Selected(child.Tab);
            await child.View.CoreWebView2.ExecuteScriptAsync("window.close()");
            await Until(() => !tabs.Items.Contains(child.Tab));
            await Until(() => tabs.SelectedItem == home.Tab);
            Selected(home.Tab);
            Console.WriteLine("PASS real window.open, adjacent insertion, dynamic titles, nested close and script window.close return to source");

            child = await Popup(home.View, "售后详情");
            var other = await Add(b);
            await other.View.CoreWebView2.ExecuteScriptAsync("document.title='B店后台';document.cookie='workspace=B;path=/';localStorage.setItem('workspace','B')");
            VisibleOnly(other.Tab);
            await Switch(a);
            Selected(child.Tab);
            VisibleOnly(home.Tab, child.Tab);
            if (!((TextBlock)window.FindName("CurrentShop")).Text.Contains(a.DisplayName))
                throw new InvalidOperationException("Current shop heading is wrong.");
            await Switch(b);
            Selected(other.Tab);
            await Switch(a);
            Selected(child.Tab);
            ((Button)window.FindName("ReturnToSourceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Selected(home.Tab);
            if (!tabs.Items.Contains(child.Tab)) throw new InvalidOperationException("Returning to source closed the child.");
            await Until(() => home.View.IsVisible);
            if (await home.View.CoreWebView2.ExecuteScriptAsync("document.getElementById('note').value+'|'+window.originalPage+'|'+window.scrollY") != "\"未提交的内容|123|240\"" || navigationCount != 0)
                throw new InvalidOperationException("Switching/returning reloaded the source or lost its form/scroll state.");
            if (await child.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('workspace')") != "\"A\""
                || await other.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('workspace')") != "\"B\"")
                throw new InvalidOperationException("Same-platform shop sessions were mixed.");
            await Switch(b);
            await Close(child.Tab);
            Selected(other.Tab);
            VisibleOnly(other.Tab);
            Console.WriteLine("PASS per-shop MRU, visible shop only, source button, inactive close, original DOM/form/scroll and isolated sessions");

            await Switch(a);
            child = await Popup(home.View, "订单详情");
            grandchild = await Popup(child.View, "多级详情");
            await Close(child.Tab);
            Selected(grandchild.Tab);
            await Close(grandchild.Tab);
            Selected(home.Tab);
            Console.WriteLine("PASS closing an inactive ancestor preserves active page and descendant falls back to surviving ancestor");

            child = await Popup(home.View, "来源已关闭的详情");
            await Close(home.Tab);
            Selected(child.Tab);
            var sibling = await Popup(child.View, "最近使用页");
            await Close(child.Tab);
            Selected(sibling.Tab);
            await Close(sibling.Tab);
            Selected(other.Tab);
            VisibleOnly(other.Tab);
            await Close(other.Tab);
            if (tabs.Visibility != Visibility.Collapsed || host.Children.Count != 0
                || ((TextBlock)window.FindName("CurrentShop")).Text != "从左侧选择店铺")
                throw new InvalidOperationException("Last-page close did not restore empty workspace.");
            Console.WriteLine("PASS missing-source same-shop fallback, other-shop fallback and last-page empty state");

            home = await Add(a);
            other = await Add(b);
            await Switch(a);
            child = await Popup(home.View, "批量关闭测试");
            await Invoke("CloseShopPagesAsync", a.Id);
            Selected(other.Tab);
            VisibleOnly(other.Tab);
            if (tabs.Items.Count != 1 || !File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(registryBefore))
                throw new InvalidOperationException("Closing a shop damaged another shop or registry.");
            home = await Add(a);
            if (await home.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('workspace')") != "\"A\"")
                throw new InvalidOperationException("Reopening the original shop lost its local session.");
            var blank = await Blank(home.Tab.Tag);
            await Recover(blank.Page, origin);
            await Until(() => blank.View.CoreWebView2.Source.StartsWith(origin.AbsoluteUri));
            var recovered = false;
            for (var attempt = 0; attempt < 1000; attempt++)
            {
                if (await blank.View.CoreWebView2.ExecuteScriptAsync($"location.href==={JsonSerializer.Serialize(origin.AbsoluteUri)} && document.readyState==='complete'") == "true")
                { recovered = true; break; }
                await Task.Delay(60);
            }
            if (!recovered) throw new InvalidOperationException("A stalled blank popup did not load its requested document.");
            await blank.View.CoreWebView2.ExecuteScriptAsync("window.recoveryState=456");
            var repeatedNavigation = 0;
            blank.View.CoreWebView2.NavigationStarting += (_, _) => repeatedNavigation++;
            await Recover(blank.Page, new Uri(origin, "/must-not-reload"));
            if (repeatedNavigation != 0 || await blank.View.CoreWebView2.ExecuteScriptAsync("window.recoveryState") != "456")
                throw new InvalidOperationException("Blank-page recovery reloaded an existing document.");
            await Close(blank.Tab);
            blank = await Blank(home.Tab.Tag);
            var pendingRecovery = Recover(blank.Page, origin);
            await Close(blank.Tab);
            await pendingRecovery;
            if (tabs.Items.Contains(blank.Tab)) throw new InvalidOperationException("Recovery resurrected a closed popup.");
            Console.WriteLine("PASS stalled blank popup recovery, no reload of a live document, and no resurrection after close");
            Screenshot(window, Path.Combine(directory, "shop-tabs-preview.png"));
            Console.WriteLine("PASS close-all retains other shop, reopen retains original profile and shop registry unchanged");
        }
        catch (Exception error) { Console.Error.WriteLine("WORKSPACE FAILURE: " + error); throw; }
        finally
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }

        async Task<(TabItem Tab, WebView2 View)> Add(Shop shop)
        {
            var page = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [shop, true])!;
            var tab = (TabItem)tabs.SelectedItem;
            if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [page])!)
                throw new InvalidOperationException("Could not initialize test browser.");
            var view = Browser(tab);
            view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri) && e.Uri != "about:blank") e.Cancel = true; };
            await Navigate(view);
            return (tab, view);
        }
        async Task Navigate(WebView2 view)
        {
            var loaded = new TaskCompletionSource();
            view.CoreWebView2.NavigationCompleted += OnLoaded;
            try { view.CoreWebView2.Navigate(origin.AbsoluteUri); await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
            finally { view.CoreWebView2.NavigationCompleted -= OnLoaded; }
            void OnLoaded(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
            { if (e.IsSuccess) loaded.TrySetResult(); }
        }
        async Task<(TabItem Tab, WebView2 View)> Popup(WebView2 source, string title)
        {
            Console.WriteLine($"START popup {title}; source={source.CoreWebView2.Source}");
            var count = tabs.Items.Count;
            await source.CoreWebView2.ExecuteScriptAsync($"window.open({JsonSerializer.Serialize(origin.AbsoluteUri)},'_blank')");
            await Until(() => tabs.Items.Count == count + 1);
            var tab = (TabItem)tabs.SelectedItem;
            var view = Browser(tab);
            try { await Until(() => view.CoreWebView2 is not null && view.CoreWebView2.Source.StartsWith(origin.AbsoluteUri)); }
            catch { Console.Error.WriteLine($"POPUP {title}; actual={view.CoreWebView2?.Source}; status={((TextBlock)window.FindName("PageStatus")).Text}"); throw; }
            // Source can already contain the pending URL while scripts still run in the initial
            // about:blank document. Verify the actual DOM location as well as its ready state.
            var documentReady = false;
            for (var attempt = 0; attempt < 1000; attempt++)
            {
                if (await view.CoreWebView2.ExecuteScriptAsync($"location.href==={JsonSerializer.Serialize(origin.AbsoluteUri)} && document.readyState==='complete'") == "true")
                { documentReady = true; break; }
                await Task.Delay(60);
            }
            if (!documentReady) throw new InvalidOperationException($"Popup document did not finish loading: {title}");
            await view.CoreWebView2.ExecuteScriptAsync($"document.title={JsonSerializer.Serialize(title)}");
            await Until(() => Label(tab) == title);
            return (tab, view);
        }
        async Task Close(TabItem tab)
        {
            ((DockPanel)tab.Header).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !tabs.Items.Contains(tab));
        }
        Task Switch(Shop shop) => Invoke("OpenShopAsync", shop);
        async Task<(object Page, TabItem Tab, WebView2 View)> Blank(object opener)
        {
            var page = typeof(MainWindow).GetMethod("CreatePage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [a, false, opener])!;
            if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [page])!)
                throw new InvalidOperationException("Could not initialize blank popup fixture.");
            var tab = (TabItem)tabs.SelectedItem;
            return (page, tab, Browser(tab));
        }
        Task Recover(object page, Uri uri) => (Task)typeof(MainWindow).GetMethod("RecoverBlankPopupAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [page, uri])!;
        Task Invoke(string method, object argument) => (Task)typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [argument])!;
        void Selected(TabItem tab)
        {
            if (tabs.SelectedItem != tab) throw new InvalidOperationException($"Wrong active page: expected {Label(tab)}, actual {(tabs.SelectedItem is TabItem actual ? Label(actual) : "null")}; count={tabs.Items.Count}.");
        }
        void VisibleOnly(params TabItem[] expected)
        {
            window.UpdateLayout();
            if (!tabs.Items.Cast<TabItem>().Where(tab => tab.Visibility == Visibility.Visible).SequenceEqual(expected))
                throw new InvalidOperationException("Other shops' tabs are visible or current shop tabs are missing.");
        }
        static string Label(TabItem tab) => ((DockPanel)tab.Header).Children.OfType<TextBlock>().Single().Text;
        static WebView2 Browser(TabItem tab) => (WebView2)tab.Tag.GetType().GetProperty("Browser")!.GetValue(tab.Tag)!;
    }
}
