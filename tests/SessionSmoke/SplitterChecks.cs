using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifySplitterAsync(string directory)
    {
        VerifyWindowLayoutStorage(Path.Combine(directory, "layout-storage"));
        var registry = new StoreRegistry(directory);
        registry.Add("分隔线验收店铺", Platform.All[0]);
        var window = new MainWindow(registry, new ShopBrowserSessions(directory));
        window.Show();
        try
        {
            await Task.Delay(250);
            var splitter = (GridSplitter)window.FindName("SidebarSplitter");
            var left = (ColumnDefinition)window.FindName("SidebarColumn");
            var right = (ColumnDefinition)window.FindName("WorkspaceColumn");
            var gap = (ColumnDefinition)window.FindName("SidebarDividerColumn");
            var toggle = (Button)window.FindName("SidebarButton");
            var initial = left.ActualWidth;
            // Exercise the WPF drag event pipeline without depending on the input desktop.
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(80, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(80, 0, false)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            window.UpdateLayout();
            Check(left.ActualWidth > initial + 60, "WPF drag did not resize the sidebar.");
            splitter.Focus();
            Move(Key.Right, 25);
            Check(left.ActualWidth > initial + 200 && left.ActualWidth > 343, "Cannot widen past the former limit.");
            var expanded = left.ActualWidth;
            var workspace = right.ActualWidth;
            Move(Key.Left, 10);
            Check(left.ActualWidth < expanded - 90 && right.ActualWidth > workspace + 90, "Both panes must resize together.");
            expanded = left.ActualWidth;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(left.ActualWidth == 0 && gap.ActualWidth == 0 && !splitter.IsVisible, "Collapsed sidebar leaves a divider or empty space.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(Math.Abs(left.ActualWidth - expanded) < 1 && splitter.IsVisible, "Expand lost the adjusted proportion.");
            Move(Key.Right, 200);
            Check(right.ActualWidth >= 439.9, "Workspace minimum width failed.");
            window.Width = 850;
            await Task.Delay(150);
            Check(left.ActualWidth >= 233.9 && right.ActualWidth >= 439.9 &&
                  left.ActualWidth + right.ActualWidth + gap.ActualWidth <= window.ActualWidth - 15,
                "Minimum window size overflows or hides a pane.");
            Move(Key.Left, 200);
            Check(Math.Abs(left.ActualWidth - 234) < 1, "Sidebar minimum width failed.");
            window.Width = 1420;
            await Task.Delay(150);
            Move(Key.Right, 15);
            var savedWidth = left.ActualWidth;
            var shopsBefore = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
            var savedLayout = File.ReadAllText(Path.Combine(directory, "window-layout.json"));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(File.ReadAllText(Path.Combine(directory, "window-layout.json")) == savedLayout,
                "Collapsing overwrote the saved expanded size.");
            var reopened = new MainWindow(new StoreRegistry(directory), new ShopBrowserSessions(directory));
            reopened.Show();
            try
            {
                await Task.Delay(150);
                Check(Math.Abs(((ColumnDefinition)reopened.FindName("SidebarColumn")).ActualWidth - savedWidth) < 1,
                    "A new window did not restore the persisted width.");
                Check(File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(shopsBefore),
                    "Saving pane layout modified shop identities.");
            }
            finally { reopened.Close(); }
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(directory, "splitter-preview.png"));
            encoder.Save(stream);
            Console.WriteLine("PASS WPF drag and keyboard resizing, minimum widths, collapse/expand, persisted width restored by a new window, collapsed state does not overwrite expanded layout, shop data unchanged.");

            void Move(Key key, int count)
            {
                for (var i = 0; i < count; i++)
                {
                    splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                    window.UpdateLayout();
                }
                splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
                { RoutedEvent = Keyboard.KeyUpEvent });
            }
        }
        finally { window.Close(); }

        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
    }

    private static void VerifyWindowLayoutStorage(string directory)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "window-layout.json");
        var settings = new WindowLayoutSettings(directory);
        if (settings.SidebarShare != 0.22) throw new InvalidOperationException("Default ratio changed.");
        settings.Save(0.35);
        if (new WindowLayoutSettings(directory).SidebarShare != 0.35)
            throw new InvalidOperationException("Ratio did not survive a new settings instance.");
        settings.Save(0.45);
        if (!File.Exists(file + ".bak")) throw new InvalidOperationException("Layout backup is missing.");
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, 0, 1, -0.1 })
        {
            try { settings.Save(invalid); throw new InvalidOperationException("Invalid ratio accepted."); }
            catch (ArgumentOutOfRangeException) { }
        }
        File.WriteAllText(file, "{ broken");
        settings = new WindowLayoutSettings(directory);
        if (settings.SidebarShare != 0.35 || settings.LoadWarning is null)
            throw new InvalidOperationException("Invalid layout did not recover the backup.");
        settings.Save(0.4);
        if (!Directory.GetFiles(directory, "window-layout.json.invalid-*").Any(path => File.ReadAllText(path) == "{ broken"))
            throw new InvalidOperationException("Invalid original was not archived.");
        using (var locked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            settings = new WindowLayoutSettings(directory);
            if (settings.LoadWarning is null) throw new InvalidOperationException("Unreadable layout was not reported.");
            try { settings.Save(0.5); throw new InvalidOperationException("Unreadable original was overwritten."); }
            catch (IOException) { }
        }
        Console.WriteLine("PASS layout storage round trip, invalid input rejection, atomic backup, corrupt-file recovery/archive and unreadable-file protection.");
    }

}
