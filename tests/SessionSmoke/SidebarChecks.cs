using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task RightClickSidebar(FrameworkElement target)
    {
        DependencyObject? node = target;
        while (node is not null && node is not ListBox)
            node = VisualTreeHelper.GetParent(node);
        if (node is not ListBox list)
            throw new InvalidOperationException("Sidebar context target is outside the list.");
        var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            new object[] { target, true, 0d, 0d }, null)!;
        args.RoutedEvent = ContextMenuService.ContextMenuOpeningEvent;
        list.RaiseEvent(args);
        list.ContextMenu.PlacementTarget = target;
        list.ContextMenu.IsOpen = true;
        await Task.Delay(100);
    }

    private static async Task VerifySidebarAsync(string directory)
    {
        VerifySidebarGesture();
        VerifySidebarStorage(Path.Combine(directory, "storage"));
        var ui = Path.Combine(directory, "ui");
        Directory.CreateDirectory(ui);
        var registry = new StoreRegistry(ui);
        var shops = new[] { registry.Add("A 旗舰店", Platform.All[0]), registry.Add("B 家居店", Platform.All[1]),
            registry.Add("C 家居厨具店", Platform.All[2]), registry.Add("D 日用店", Platform.All[3]) };
        var originalJson = File.ReadAllBytes(Path.Combine(ui, "shops.json"));
        MainWindow? window = new(registry, new ShopBrowserSessions(ui));
        window.Show();
        try
        {
            await Task.Delay(250);
            var list = (ListBox)window.FindName("ShopList");
            await Drag(Row(shops[0]), Row(shops[2]), after: true);
            AssertOrder(shops[1], shops[2], shops[0], shops[3]);
            if (((TabControl)window.FindName("Pages")).Items.Count != 0)
                throw new InvalidOperationException("Dragging opened a shop browser.");

            await RightClickSidebar(list);
            if (!list.ContextMenu.IsOpen)
                throw new InvalidOperationException("Blank-area context menu did not open.");
            Prompt(() => Menu(list.ContextMenu, "新建分组").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "品牌直营", validateEmpty: true);
            list.ContextMenu.IsOpen = false;
            await Task.Delay(150);
            var groupId = new SidebarLayout(registry).Groups.Single().Id;
            var header = Header("品牌直营");
            if (!header.IsVisible)
                throw new InvalidOperationException("Empty group header is missing.");
            await Drag(Row(shops[1]), header, after: false);
            if (new SidebarLayout(registry).GroupId(shops[1].Id) != groupId)
                throw new InvalidOperationException("Dragging into an empty group did not persist membership.");

            await RightClickSidebar(Row(shops[2]));
            var move = Menu(list.ContextMenu, "移至分组");
            move.IsSubmenuOpen = true;
            await Task.Delay(100);
            Menu(move, "品牌直营").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            list.ContextMenu.IsOpen = false;
            await Task.Delay(150);
            if (new SidebarLayout(registry).GroupId(shops[2].Id) != groupId)
                throw new InvalidOperationException("Context menu move-to-group failed.");
            await Drag(Row(shops[2]), Row(shops[1]), after: false);
            if (!list.Items.OfType<Shop>().Take(2).Select(shop => shop.Id).SequenceEqual(new[] { shops[2].Id, shops[1].Id }))
                throw new InvalidOperationException("Group-local drag sorting failed.");

            var search = (TextBox)window.FindName("StoreSearch");
            search.Text = "B 家居";
            if (list.Items.Count != 1 || ((Shop)list.Items[0]).Id != shops[1].Id)
                throw new InvalidOperationException("Search lost a grouped shop.");
            search.Text = "家居";
            await Drag(Row(shops[1]), Row(shops[2]), after: false);
            if (!list.Items.OfType<Shop>().Select(shop => shop.Id).SequenceEqual(new[] { shops[1].Id, shops[2].Id })
                || new SidebarLayout(registry).OrderedShops().Count != 4)
                throw new InvalidOperationException("Filtered drag lost hidden shops or sorted the wrong target.");
            await Drag(Row(shops[2]), Row(shops[1]), after: false);
            search.Clear();
            header = Header("品牌直营");
            header.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            await Task.Delay(60);
            if (Row(shops[1]).IsVisible)
                throw new InvalidOperationException("Group did not collapse.");
            header.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            await Task.Delay(60);

            await RightClickSidebar(Header("品牌直营"));
            Prompt(() => Menu(list.ContextMenu, "重命名分组").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "品牌一组");
            list.ContextMenu.IsOpen = false;
            await Task.Delay(100);
            if (new SidebarLayout(registry).Groups.Single().Name != "品牌一组")
                throw new InvalidOperationException("Group rename did not persist.");

            await RightClickSidebar(Header("品牌一组"));
            ConfirmRemove(accept: false);
            list.ContextMenu.IsOpen = false;
            if (new SidebarLayout(registry).Groups.Count != 1)
                throw new InvalidOperationException("Cancelling group removal changed the layout.");

            Screenshot(window, Path.Combine(directory, "sidebar-groups.png"));
            window.Close();
            await Task.Delay(150);
            window = new MainWindow(new StoreRegistry(ui), new ShopBrowserSessions(ui));
            window.Show();
            await Task.Delay(150);
            list = (ListBox)window.FindName("ShopList");
            if (new SidebarLayout(registry).GroupId(shops[1].Id) != groupId || Header("品牌一组") is null
                || !list.Items.OfType<Shop>().Take(2).Select(shop => shop.Id).SequenceEqual(new[] { shops[2].Id, shops[1].Id }))
                throw new InvalidOperationException("Window restart lost sidebar order or grouping.");

            await RightClickSidebar(Header("品牌一组"));
            ConfirmRemove(accept: true);
            list.ContextMenu.IsOpen = false;
            if (new SidebarLayout(registry).Groups.Count != 0 || list.Items.Count != shops.Length
                || shops.Any(shop => new SidebarLayout(registry).GroupId(shop.Id) != Guid.Empty))
                throw new InvalidOperationException("Removing a group lost shops or left membership behind.");
            if (!File.ReadAllBytes(Path.Combine(ui, "shops.json")).SequenceEqual(originalJson))
                throw new InvalidOperationException("Sidebar operations modified the original shop registry.");
            Console.WriteLine("PASS WPF drag/drop route, empty-group drop, move submenu, within-group sort, search, collapse, rename, removal cancellation/confirmation, restart and unchanged shops.json");

            ListBoxItem Row(Shop shop)
            {
                list.UpdateLayout();
                return Visuals<ListBoxItem>(list).First(row => row.DataContext is Shop item && item.Id == shop.Id);
            }
            ToggleButton Header(string name)
            {
                list.UpdateLayout();
                return Visuals<GroupItem>(list).Select(group => { group.ApplyTemplate(); return group.Template.FindName("GroupToggle", group); })
                    .OfType<ToggleButton>().First(toggle => Visuals<TextBlock>(toggle).Any(text => text.Text == name));
            }
            void AssertOrder(params Shop[] expected)
            {
                if (!list.Items.OfType<Shop>().Select(shop => shop.Id).SequenceEqual(expected.Select(shop => shop.Id)))
                    throw new InvalidOperationException("Mouse drag did not change the displayed order.");
            }
            void ConfirmRemove(bool accept)
            {
                Exception? failure = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (_, _) =>
                {
                    var dialog = window.OwnedWindows.OfType<NoticeDialog>().SingleOrDefault();
                    if (dialog is null) return;
                    timer.Stop();
                    try
                    {
                        if (accept)
                            ((Button)dialog.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else
                            dialog.Close();
                    }
                    catch (Exception error) { failure = error; dialog.Close(); }
                };
                timer.Start();
                try { Menu(list.ContextMenu, "移除分组").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
                finally { timer.Stop(); }
                if (failure is not null) throw failure;
            }
            void Prompt(Action open, string name, bool validateEmpty = false)
            {
                Exception? failure = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (_, _) =>
                {
                    var dialog = window.OwnedWindows.OfType<NamePromptDialog>().SingleOrDefault();
                    if (dialog is null) return;
                    timer.Stop();
                    try
                    {
                        var save = (Button)dialog.FindName("SaveButton");
                        if (validateEmpty)
                        {
                            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if (((TextBlock)dialog.FindName("Validation")).Text.Length == 0)
                                throw new InvalidOperationException("Empty group name was accepted.");
                        }
                        ((TextBox)dialog.FindName("NameInput")).Text = name;
                        Screenshot(dialog, Path.Combine(directory, validateEmpty ? "new-group-dialog.png" : "rename-group-dialog.png"));
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception error) { failure = error; dialog.Close(); }
                };
                timer.Start();
                try { open(); }
                finally { timer.Stop(); }
                if (failure is not null) throw failure;
            }
        }
        finally
        {
            window?.Close();
        }

        async Task Drag(FrameworkElement from, FrameworkElement to, bool after)
        {
            var sourceShop = (Shop)from.DataContext;
            var list = (ListBox)window.FindName("ShopList");
            var point = to.TranslatePoint(new Point(Math.Min(60, to.ActualWidth / 2), to.ActualHeight * (after ? .8 : .2)), list);
            var data = new DataObject(MainWindow.ShopDragFormat, new MainWindow.ShopDragToken(window, sourceShop.Id));
            foreach (var eventType in new[] { DragDrop.DragOverEvent, DragDrop.DropEvent })
            {
                var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                    new object[] { data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, list, point }, null)!;
                args.RoutedEvent = eventType;
                list.RaiseEvent(args);
                if (args.Effects != DragDropEffects.Move)
                    throw new InvalidOperationException("Sidebar rejected its own valid drag data.");
            }
            await Task.Delay(100);
        }
    }

    private static MenuItem Menu(ItemsControl parent, string header) => parent.Items.OfType<MenuItem>().Single(item => (string)item.Header == header);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T value) yield return value;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static void Screenshot(FrameworkElement window, string path)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void VerifySidebarStorage(string directory)
    {
        Directory.CreateDirectory(directory);
        var registry = new StoreRegistry(directory);
        var a = registry.Add("A", Platform.All[0]); var b = registry.Add("B", Platform.All[0]); var c = registry.Add("C", Platform.All[1]);
        var original = File.ReadAllBytes(Path.Combine(directory, "shops.json"));
        var layout = new SidebarLayout(registry);
        if (File.Exists(Path.Combine(directory, "sidebar-layout.json")) || layout.Groups.Count != 0)
            throw new InvalidOperationException("Loading a legacy registry wrote a new layout.");
        layout.MoveShop(c.Id, Guid.Empty, a.Id);
        if (!new SidebarLayout(registry).OrderedShops().Select(shop => shop.Id).SequenceEqual(new[] { c.Id, a.Id, b.Id }))
            throw new InvalidOperationException("Ungrouped sort did not persist.");
        var group = layout.CreateGroup("品牌");
        Reject(() => layout.CreateGroup(" 品牌 "));
        Reject(() => layout.CreateGroup("未分组"));
        Reject(() => layout.CreateGroup(new string('a', 31)));
        Reject(() => layout.MoveShop(Guid.NewGuid(), group.Id));
        Reject(() => layout.MoveShop(a.Id, Guid.NewGuid()));
        Reject(() => layout.RemoveGroup(Guid.Empty));
        layout.MoveShop(a.Id, group.Id); layout.MoveShop(c.Id, group.Id, a.Id, after: true);
        layout.RenameGroup(group.Id, "品牌直营");
        layout = new SidebarLayout(registry);
        if (layout.GroupId(a.Id) != group.Id || layout.Groups.Single().Name != "品牌直营")
            throw new InvalidOperationException("Group identity did not survive restart/rename.");
        var before = File.ReadAllBytes(Path.Combine(directory, "sidebar-layout.json"));
        Directory.CreateDirectory(Path.Combine(directory, "sidebar-layout.json.pending"));
        try
        {
            try { layout.RemoveGroup(group.Id); throw new InvalidOperationException("Failed layout write was accepted."); }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            if (layout.Groups.Count != 1 || !File.ReadAllBytes(Path.Combine(directory, "sidebar-layout.json")).SequenceEqual(before))
                throw new InvalidOperationException("Write failure changed memory or disk state.");
        }
        finally { Directory.Delete(Path.Combine(directory, "sidebar-layout.json.pending")); }
        layout.RemoveGroup(group.Id);
        if (layout.GroupId(a.Id) != Guid.Empty || layout.OrderedShops().Count != 3)
            throw new InvalidOperationException("Removing a group lost shops.");
        File.WriteAllText(Path.Combine(directory, "sidebar-layout.json"), "broken");
        var recovered = new SidebarLayout(registry);
        if (recovered.LoadWarning is null)
            throw new InvalidOperationException("Damaged layout was silently ignored.");
        recovered.CreateGroup("恢复后新组");
        if (!Directory.GetFiles(directory, "sidebar-layout.json.invalid-*").Any() || new SidebarLayout(registry).LoadWarning is not null)
            throw new InvalidOperationException("Layout recovery did not archive the damaged original.");
        if (!File.ReadAllBytes(Path.Combine(directory, "shops.json")).SequenceEqual(original))
            throw new InvalidOperationException("Layout changed shop identities.");
        Console.WriteLine("PASS legacy defaults, persisted ordering/groups, duplicate/invalid name/ID validation, failed-write rollback, group removal, damaged-file recovery/archive and unchanged registry");
        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Invalid sidebar operation was accepted.");
        }
    }

    private static void VerifySidebarGesture()
    {
        var gesture = new SidebarDragGesture(4, 4);
        gesture.Begin(new Point(10, 10), 1000);
        if (gesture.ShouldStart(new Point(11, 11), true, 1500))
            throw new InvalidOperationException("Stationary long press started dragging.");
        if (!gesture.ShouldStart(new Point(15, 10), true, 1500))
            throw new InvalidOperationException("Long press followed by movement did not start dragging.");
        gesture.Reset();
        gesture.Begin(new Point(10, 10), 2000);
        if (gesture.ShouldStart(new Point(20, 10), true, 2100) || gesture.Active
            || gesture.ShouldStart(new Point(30, 10), true, 2500))
            throw new InvalidOperationException("Quick mouse movement was mistaken for a held drag.");
        gesture.Begin(new Point(10, 10), 3000);
        if (gesture.ShouldStart(new Point(30, 10), false, 3500) || gesture.Active)
            throw new InvalidOperationException("Released mouse button started a drag.");
        Console.WriteLine("PASS 350ms long-press gate, movement threshold, quick selection and release cancellation");
    }
}
