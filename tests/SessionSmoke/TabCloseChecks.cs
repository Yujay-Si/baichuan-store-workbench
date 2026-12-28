using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyTabCloseAsync(string directory, Uri origin)
    {
        var registry = new StoreRegistry(directory);
        var a = registry.Add("示例餐厨一店", Platform.All[0]);
        var b = registry.Add("示例百货二店", Platform.All[1]);
        var window = new MainWindow(registry, new ShopBrowserSessions(directory));
        window.Show();
        var tabs = (TabControl)window.FindName("Pages");
        var host = (Grid)window.FindName("BrowserHost");
        var add = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var initialize = typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            var first = await Add(a, true);
            var popup = await Add(a, false);
            var other = await Add(b, true);
            first.View.CoreWebView2.CookieManager.AddOrUpdateCookie(first.View.CoreWebView2.CookieManager.CreateCookie("tab-session", "alpha", origin.Host, "/"));
            other.View.CoreWebView2.CookieManager.AddOrUpdateCookie(other.View.CoreWebView2.CookieManager.CreateCookie("tab-session", "beta", origin.Host, "/"));
            window.UpdateLayout();
            Screenshot(window, Path.Combine(directory, "tab-close-preview.png"));
            var close = CloseButton(popup.Tab);
            close.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = close });
            if (tabs.SelectedItem != other.Tab) throw new InvalidOperationException("Pressing an inactive close button switched the page.");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => tabs.Items.Count == 2);
            if (tabs.SelectedItem != other.Tab || !other.View.IsVisible || !tabs.Items.Contains(first.Tab))
                throw new InvalidOperationException("Closing a popup changed another page.");

            CloseButton(other.Tab).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => tabs.Items.Count == 1);
            if (tabs.SelectedItem != first.Tab || !first.View.IsVisible)
                throw new InvalidOperationException("Closing the active tab did not reveal the remaining page.");
            CloseButton(first.Tab).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => tabs.Items.Count == 0);
            if (tabs.Visibility != Visibility.Collapsed || host.Children.Count != 0 ||
                ((FrameworkElement)window.FindName("EmptyState")).Visibility != Visibility.Visible || registry.Shops.Count != 2)
                throw new InvalidOperationException("Closing the last tab damaged the shop list or empty state.");

            first = await Add(a, true);
            var cookie = (await first.View.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).SingleOrDefault(item => item.Name == "tab-session");
            if (cookie?.Value != "alpha" || registry.RequireShop(a.Id).Id != a.Id)
                throw new InvalidOperationException("Reopening lost the original store identity/session.");
            other = await Add(b, true);
            cookie = (await other.View.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).SingleOrDefault(item => item.Name == "tab-session");
            if (cookie?.Value != "beta") throw new InvalidOperationException("Closing tabs mixed store sessions.");
            typeof(MainWindow).GetMethod("CloseSelectedPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, new object[] { window, new RoutedEventArgs() });
            await Until(() => tabs.Items.Count == 1);
            Console.WriteLine("PASS tab close buttons, inactive selection, duplicate click, active neighbor, last-tab empty state, reopen isolated sessions, toolbar close");

            async Task<(TabItem Tab, WebView2 View)> Add(Shop shop, bool home)
            {
                var page = add.Invoke(window, new object[] { shop, home })!;
                var tab = (TabItem)tabs.SelectedItem;
                if (!await (Task<bool>)initialize.Invoke(window, new[] { page })!) throw new InvalidOperationException("Tab test browser initialization failed.");
                var view = host.Children.OfType<WebView2>().Last();
                var loaded = new TaskCompletionSource();
                view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri) && e.Uri != "about:blank") e.Cancel = true; };
                view.CoreWebView2.NavigationCompleted += (_, e) => { if (e.IsSuccess) loaded.TrySetResult(); };
                view.CoreWebView2.Navigate(origin.AbsoluteUri);
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12));
                return (tab, view);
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

        static Button CloseButton(TabItem tab) => ((DockPanel)tab.Header).Children.OfType<Button>().Single();
    }
}
