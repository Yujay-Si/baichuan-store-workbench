using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyTabOrderAsync(string directory, Uri origin)
    {
        var registry = new StoreRegistry(directory);
        var a = registry.Add("示例 A 店", Platform.All[0]);
        var b = registry.Add("示例 B 店", Platform.All[1]);
        var c = registry.Add("示例 C 店", Platform.All[2]);
        var identity = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
        var window = new MainWindow(registry, new ShopBrowserSessions(directory)) { Width = 1450 };
        window.Show();
        var tabs = (TabControl)window.FindName("Pages");
        var host = (Grid)window.FindName("BrowserHost");
        try
        {
            var first = await Add(a, true);
            var popup = await Add(a, false);
            var second = await Add(a, false);
            var third = await Add(a, false);
            var closeButton = ((DockPanel)first.Tab.Header).Children.OfType<Button>().Single();
            tabs.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = closeButton });
            if (typeof(MainWindow).GetField("pageDragCandidate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is not null)
                throw new InvalidOperationException("Pressing the close button armed tab dragging.");
            var label = ((DockPanel)first.Tab.Header).Children.OfType<TextBlock>().Single();
            tabs.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = label });
            if (!ReferenceEquals(typeof(MainWindow).GetField("pageDragCandidate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window), first.Tab))
                throw new InvalidOperationException("Pressing the tab label did not arm tab dragging.");
            tabs.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = label });
            if (typeof(MainWindow).GetField("pageDragCandidate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is not null)
                throw new InvalidOperationException("Releasing a tab retained a drag candidate.");
            var feedback = Drop(new DataObject("Baichuanhui.OpenPage", third.Tab), first.Tab, false, DragDrop.DragOverEvent);
            Order(first.Tab, popup.Tab, second.Tab, third.Tab);
            if (feedback.Effects != DragDropEffects.Move || AdornerLayer.GetAdornerLayer(first.Tab)?.GetAdorners(first.Tab)?.Length != 1)
                throw new InvalidOperationException("Drag hover did not show insertion feedback.");
            feedback.RoutedEvent = DragDrop.DragLeaveEvent;
            feedback.Handled = false;
            tabs.RaiseEvent(feedback);
            if (AdornerLayer.GetAdornerLayer(first.Tab)?.GetAdorners(first.Tab)?.Length > 0)
                throw new InvalidOperationException("Drag cancellation left an insertion mark.");
            Console.WriteLine("PASS label drag arming/release, close-button exclusion, insertion feedback and cancellation without reorder");
            await first.View.CoreWebView2.ExecuteScriptAsync("document.cookie='tab-order=A; path=/'; localStorage.setItem('tab-order','A')");
            await second.View.CoreWebView2.ExecuteScriptAsync("document.cookie='tab-order=A; path=/'; localStorage.setItem('tab-order','A')");
            var browsers = host.Children.Cast<object>().ToArray();
            var navigations = 0;
            foreach (WebView2 view in browsers) view.CoreWebView2.NavigationStarting += (_, _) => navigations++;

            Move(third.Tab, first.Tab, after: false);
            Order(third.Tab, first.Tab, popup.Tab, second.Tab);
            Move(third.Tab, second.Tab, after: true);
            Order(first.Tab, popup.Tab, second.Tab, third.Tab);
            Move(popup.Tab, first.Tab, after: false);
            Order(popup.Tab, first.Tab, second.Tab, third.Tab);
            Move(popup.Tab, popup.Tab, after: true);
            Order(popup.Tab, first.Tab, second.Tab, third.Tab);
            Drop(new DataObject("Baichuanhui.OpenPage", popup.Tab), null, true);
            Order(first.Tab, second.Tab, third.Tab, popup.Tab);
            Move(popup.Tab, first.Tab, after: false);
            if (tabs.SelectedItem != third.Tab || !third.View.IsVisible || navigations != 0
                || !host.Children.Cast<object>().SequenceEqual(browsers))
                throw new InvalidOperationException("Reordering changed the active page or recreated/reloaded a browser.");
            if (await first.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('tab-order')") != "\"A\""
                || await popup.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('tab-order')") != "\"A\""
                || await second.View.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('tab-order')") != "\"A\"")
                throw new InvalidOperationException("Reordering lost or mixed store data.");
            if (await first.View.CoreWebView2.ExecuteScriptAsync("document.cookie.includes('tab-order=A')") != "true"
                || await popup.View.CoreWebView2.ExecuteScriptAsync("document.cookie.includes('tab-order=A')") != "true"
                || await second.View.CoreWebView2.ExecuteScriptAsync("document.cookie.includes('tab-order=A')") != "true")
                throw new InvalidOperationException("Reordering lost or mixed store cookies.");
            Console.WriteLine("PASS tab drag left/right, popup reorder, self-drop, active page and original browser/session preservation");

            var before = tabs.Items.Cast<TabItem>().ToArray();
            var alien = new TabItem();
            if (Drop(new DataObject("Baichuanhui.OpenPage", alien), first.Tab, false).Effects != DragDropEffects.None)
                throw new InvalidOperationException("Foreign tab drop was accepted.");
            if (Drop(new DataObject(DataFormats.Text, "unrelated"), first.Tab, false).Effects != DragDropEffects.None)
                throw new InvalidOperationException("Non-tab drop was accepted.");
            typeof(MainWindow).GetField("savingExit", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            try
            {
                if (Drop(new DataObject("Baichuanhui.OpenPage", third.Tab), first.Tab, false).Effects != DragDropEffects.None)
                    throw new InvalidOperationException("Tab reordered during exit saving.");
            }
            finally { typeof(MainWindow).GetField("savingExit", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, false); }
            Order(before);
            Console.WriteLine("PASS foreign/unrelated drops and exit-time reordering rejected");

            var close = ((DockPanel)popup.Tab.Header).Children.OfType<Button>().Single();
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => tabs.Items.Count == 3);
            Order(first.Tab, second.Tab, third.Tab);
            if (Drop(new DataObject("Baichuanhui.OpenPage", popup.Tab), first.Tab, false).Effects != DragDropEffects.None)
                throw new InvalidOperationException("A closed tab was accepted for reordering.");
            if (tabs.SelectedItem != third.Tab || !third.View.IsVisible)
                throw new InvalidOperationException("Closing a reordered inactive tab changed the active page.");
            if (!File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(identity))
                throw new InvalidOperationException("Tab ordering changed the sidebar shop registry.");
            Screenshot(window, Path.Combine(directory, "tab-order-preview.png"));
            Console.WriteLine("PASS close reordered tab, keep active page and preserve sidebar shop registry");
        }
        finally
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }

        async Task<(TabItem Tab, WebView2 View)> Add(Shop shop, bool home)
        {
            var page = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [shop, home])!;
            var tab = (TabItem)tabs.SelectedItem;
            if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [page])!) throw new InvalidOperationException("Tab ordering fixture failed to initialize.");
            var view = host.Children.OfType<WebView2>().Last();
            var loaded = new TaskCompletionSource();
            view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri)) e.Cancel = true; };
            view.CoreWebView2.NavigationCompleted += (_, e) => { if (e.IsSuccess) loaded.TrySetResult(); };
            view.CoreWebView2.Navigate(origin.AbsoluteUri);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12));
            return (tab, view);
        }
        void Order(params TabItem[] expected)
        {
            if (!tabs.Items.Cast<TabItem>().SequenceEqual(expected))
                throw new InvalidOperationException("Tab drag/drop did not produce the requested order.");
        }
        void Move(TabItem source, TabItem target, bool after)
        {
            var result = Drop(new DataObject("Baichuanhui.OpenPage", source), target, after);
            if (result.Effects != DragDropEffects.Move) throw new InvalidOperationException("Tab strip rejected a valid reorder drop.");
        }
        DragEventArgs Drop(DataObject data, TabItem? target, bool after, RoutedEvent? routedEvent = null)
        {
            window.UpdateLayout();
            var point = target is null ? new Point(tabs.ActualWidth - 2, 10)
                : target.TranslatePoint(new Point(target.ActualWidth * (after ? .8 : .2), target.ActualHeight / 2), tabs);
            var result = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                null, [data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, tabs, point], null)!;
            result.RoutedEvent = routedEvent ?? DragDrop.DropEvent;
            tabs.RaiseEvent(result);
            return result;
        }
    }
}
