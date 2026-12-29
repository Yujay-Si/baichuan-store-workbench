using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifySingleClickAsync(string directory, Uri origin)
    {
        var registry = new StoreRegistry(directory);
        var shops = Enumerable.Range(1, 3).Select(i => registry.Add($"单击测试店铺 {i}", Platform.All[0])).ToArray();
        var window = new MainWindow(registry, new ShopBrowserSessions(directory));
        window.Show();
        var list = (ListBox)window.FindName("ShopList");
        var tabs = (TabControl)window.FindName("Pages");
        var host = (Grid)window.FindName("BrowserHost");
        try
        {
            foreach (var shop in shops.Take(2))
            {
                var page = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [shop, true])!;
                if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [page])!) throw new InvalidOperationException("Single-click fixture failed to initialize.");
                var view = host.Children.OfType<WebView2>().Last();
                view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri)) e.Cancel = true; };
                view.CoreWebView2.Navigate(origin.AbsoluteUri);
            }
            window.UpdateLayout();
            Click(shops[0]);
            if (tabs.SelectedIndex != 0 || tabs.Items.Count != 2)
                throw new InvalidOperationException("A single click did not switch to the corresponding existing shop tab.");
            Click(shops[1]);
            Click(shops[1]);
            if (tabs.SelectedIndex != 1 || tabs.Items.Count != 2)
                throw new InvalidOperationException("Repeated clicks created duplicate shop tabs.");
            Console.WriteLine("PASS single-click store switching and repeated clicks reuse existing tabs");

            tabs.SelectedIndex = 0;
            list.SelectedItem = shops[1];
            if (tabs.SelectedIndex != 0) throw new InvalidOperationException("Programmatic selection unexpectedly switched the backend.");
            Raise(shops[1], UIElement.PreviewMouseLeftButtonUpEvent);
            Raise(shops[1], UIElement.PreviewMouseRightButtonDownEvent, MouseButton.Right);
            if (tabs.SelectedIndex != 0) throw new InvalidOperationException("Right click or release without a press switched stores.");
            Raise(shops[1], UIElement.PreviewMouseLeftButtonDownEvent);
            Raise(shops[0], UIElement.PreviewMouseLeftButtonUpEvent);
            if (tabs.SelectedIndex != 0) throw new InvalidOperationException("Releasing on another store opened the wrong backend.");
            Raise(shops[1], UIElement.PreviewMouseLeftButtonDownEvent);
            typeof(MainWindow).GetField("dragArmed", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            Raise(shops[1], UIElement.PreviewMouseLeftButtonUpEvent);
            if (tabs.SelectedIndex != 0) throw new InvalidOperationException("Long-press drag intent switched stores.");
            Console.WriteLine("PASS right click, programmatic selection, mismatched release and drag intent do not switch stores");

            Click(shops[2]);
            if (tabs.Items.Count != 3 || tabs.SelectedIndex != 2)
                throw new InvalidOperationException("A single click did not create a page for an unopened store.");
            var created = host.Children.OfType<WebView2>().Last();
            // Keep this test entirely local even though normal opening would navigate to the official backend.
            if (created.CoreWebView2 is { } ready)
                ready.NavigationStarting += (_, e) => e.Cancel = true;
            else
                created.CoreWebView2InitializationCompleted += (_, e) =>
                {
                    if (e.IsSuccess) created.CoreWebView2.NavigationStarting += (_, nav) => nav.Cancel = true;
                };
            await Until(() => created.CoreWebView2 is not null);
            Click(shops[2]);
            if (tabs.Items.Count != 3) throw new InvalidOperationException("Click during opening created a duplicate page.");
            Console.WriteLine("PASS unopened store opens with one click and remains a single tab");
        }
        finally
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }

        void Click(Shop shop)
        {
            Raise(shop, UIElement.PreviewMouseLeftButtonDownEvent);
            Raise(shop, UIElement.PreviewMouseLeftButtonUpEvent);
        }
        void Raise(Shop shop, RoutedEvent routedEvent, MouseButton button = MouseButton.Left)
        {
            window.UpdateLayout();
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(shop);
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
                { RoutedEvent = routedEvent, Source = row });
        }
    }
}
