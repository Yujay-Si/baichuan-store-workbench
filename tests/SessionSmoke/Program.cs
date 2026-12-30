using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("shoptooltipbindings" or "httpserver" or "trayunavailable" or "tray" or "trayupdates" or "shoptooltips" or "shoptabs" or "taborder" or "singleclick" or "sessioncrashwrite" or "sessioncrashread" or "sessioncheckpoint" or "sessionrestore" or "write" or "read" or "routes" or "tabs" or "tabclose" or "filtered" or "chrome" or "splitter" or "updates" or "picker" or "tmallroute" or "logo" or "menus" or "sidebar" or "shopactions" or "avatars" or "avatar-live" or "avatar-live-taobao"))
            return 2;

        Directory.CreateDirectory(args[1]);
        var portFile = Path.Combine(args[1], "test-port.txt");
        var port = args[0] == "read" ? int.Parse(File.ReadAllText(portFile)) : 0;
        using var server = new TcpListener(IPAddress.Loopback, port);
        server.Start();
        var assignedPort = ((IPEndPoint)server.LocalEndpoint).Port;
        File.WriteAllText(portFile, assignedPort.ToString());
        var origin = new Uri($"http://127.0.0.1:{assignedPort}/");
        using var cancellation = new CancellationTokenSource();
        var serverTask = ServeAsync(server, cancellation.Token);

        var application = new Application();
        var panel = new StackPanel();
        var window = new Window
        {
            Content = panel, Width = 420, Height = 320, ShowInTaskbar = false, Opacity = 0,
            ShowActivated = false,
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                if (args[0] == "httpserver")
                    await VerifyHttpPreconnectAsync(origin);
                else if (args[0] == "trayunavailable")
                    await VerifyUnavailableTrayAsync(args[1]);
                else if (args[0] == "tray")
                    await VerifyTrayAsync(args[1], origin);
                else if (args[0] == "trayupdates")
                    await VerifyUpdateExitAsync(args[1], origin, enableTray: true);
                else if (args[0] == "shoptooltipbindings")
                    await VerifyShopTooltipsAsync(args[1], nativeHover: false);
                else if (args[0] == "shoptooltips")
                    await VerifyShopTooltipsAsync(args[1]);
                else if (args[0] == "shoptabs")
                    await VerifyShopTabsAsync(args[1], origin);
                else if (args[0] == "taborder")
                    await VerifyTabOrderAsync(args[1], origin);
                else if (args[0] == "singleclick")
                    await VerifySingleClickAsync(args[1], origin);
                else if (args[0] == "sessioncrashwrite")
                    await VerifySessionCheckpointAsync(args[1], origin, abruptExit: true);
                else if (args[0] == "sessioncrashread")
                    await VerifyCheckpointRestartAsync(args[1], panel);
                else if (args[0] == "sessioncheckpoint")
                    await VerifySessionCheckpointAsync(args[1], origin);
                else if (args[0] == "sessionrestore")
                    await VerifySessionRestoreAsync(args[1], panel);
                else if (args[0] == "tabclose")
                    await VerifyTabCloseAsync(args[1], origin);
                else if (args[0] == "updates")
                    await VerifyUpdateExitAsync(args[1], origin);
                else if (args[0] == "splitter")
                    await VerifySplitterAsync(args[1]);
                else if (args[0] == "chrome")
                    await VerifyChromeAsync(args[1]);
                else if (args[0] == "menus")
                    await VerifyMenusAsync(args[1]);
                else if (args[0] == "sidebar")
                    await VerifySidebarAsync(args[1]);
                else if (args[0] == "shopactions")
                    await VerifyShopActionsAsync(args[1], origin);
                else if (args[0] == "avatars")
                    await VerifyAvatarsAsync(args[1]);
                else if (args[0] == "avatar-live-taobao")
                    await InspectLiveAvatarAsync(args[1], "taobao");
                else if (args[0] == "avatar-live")
                    await InspectLiveAvatarAsync(args[1]);
                else if (args[0] == "routes")
                    await VerifyPlatformRoutesAsync(args[1], panel);
                else if (args[0] == "logo")
                    await RenderOfficialLogoAsync(args[1], panel);
                else if (args[0] == "tmallroute")
                    await VerifyPlatformRoutesAsync(args[1], panel, "tmall");
                else if (args[0] is "tabs" or "filtered")
                    await VerifyWorkbenchTabsAsync(args[1], args[0] == "filtered");
                else if (args[0] == "picker")
                    VerifyPicker(args[1]);
                else
                    await VerifyAsync(args[0], args[1], origin, panel);
                application.Shutdown();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                application.Shutdown(1);
            }
            finally
            {
                foreach (WebView2 view in panel.Children)
                    view.Dispose();
            }
        };
        var exitCode = application.Run(window);
        cancellation.Cancel();
        serverTask.GetAwaiter().GetResult();
        return exitCode;
    }

    private static async Task VerifyMenusAsync(string directory)
    {
        var registry = new StoreRegistry(directory);
        if (registry.Shops.Count == 0)
            registry.Add("菜单验收店铺", Platform.All[0]);
        var owner = new MainWindow(registry, new ShopBrowserSessions(directory));
        owner.Show();
        try
        {
            await Task.Delay(200);
            var list = (ListBox)owner.FindName("ShopList");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            await RightClickSidebar(row);
            var context = list.ContextMenu;
            var avatarAction = context.Items.OfType<MenuItem>().Single(item => (string)item.Header == "设置店铺头像");
            if (avatarAction.DataContext is not Shop shop || shop.Id != registry.Shops[0].Id)
                throw new InvalidOperationException("Shop context menu lost its target shop.");
            CaptureMenu(context, "shop-menu.png");
            context.IsOpen = false;

            var input = (TextBox)owner.FindName("StoreSearch");
            input.Text = "菜单测试";
            input.Focus();
            input.Select(0, 0);
            context = input.ContextMenu;
            context.PlacementTarget = input;
            context.IsOpen = true;
            await Task.Delay(150);
            CaptureMenu(context, "text-menu.png");
            var select = context.Items.OfType<MenuItem>().Single(item => (string)item.Header == "全选");
            if (!ReferenceEquals(select.CommandTarget, input) || !select.Command.CanExecute(null))
                throw new InvalidOperationException("Text menu command target is unavailable.");
            ((System.Windows.Input.RoutedCommand)select.Command).Execute(null, input);
            if (input.SelectedText != input.Text)
                throw new InvalidOperationException("Text context menu did not select all text.");
            context.IsOpen = false;
            input.Clear();

            var tip = new ToolTip { Content = "百川汇 · 在这里管理多个平台的店铺", PlacementTarget = input, Style = (Style)owner.FindResource(typeof(ToolTip)) };
            tip.IsOpen = true;
            await Task.Delay(100);
            var tipSurface = (FrameworkElement)tip.Template.FindName("ToolTipSurface", tip);
            if (tipSurface is null || tipSurface.ActualWidth < 100)
                throw new InvalidOperationException("Branded tooltip template is missing.");
            CaptureSurface(tipSurface, "tooltip.png");
            tip.IsOpen = false;

            using var view = new WebView2 { Width = 600, Height = 380 };
            var browserWindow = new Window { Title = "浏览器菜单测试", Width = 640, Height = 430, Content = view };
            browserWindow.Show();
            try
            {
                await new ShopBrowserSessions(directory).InitializeAsync(Guid.NewGuid(), view);
                string? menuError = null;
                BrowserContextMenu.Attach(view, owner, error => menuError = error);
                var ready = new TaskCompletionSource();
                view.NavigationCompleted += (_, _) => ready.TrySetResult();
                view.CoreWebView2.NavigateToString("<html><body><input id='field' value='browser menu test' style='margin:20px;width:300px;height:40px'/></body></html>");
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await view.CoreWebView2.ExecuteScriptAsync("document.getElementById('field').focus()");
                await Request();
                context = ((FrameworkElement)view).ContextMenu!;
                CaptureMenu(context, "browser-menu.png");
                var submenu = context.Items.OfType<MenuItem>().FirstOrDefault(item => item.HasItems);
                if (submenu is not null)
                {
                    submenu.IsSubmenuOpen = true;
                    await Task.Delay(150);
                    var popup = (System.Windows.Controls.Primitives.Popup)submenu.Template.FindName("PART_Popup", submenu);
                    var surface = (FrameworkElement)popup.Child;
                    if (!popup.IsOpen || surface.ActualWidth < 100)
                        throw new InvalidOperationException("Browser submenu did not render.");
                    CaptureSurface(surface, "browser-submenu.png");
                    submenu.IsSubmenuOpen = false;
                }
                var selectAll = context.Items.OfType<MenuItem>().Single(item => item.Tag is BrowserContextMenu.BrowserCommand command && command.Name == "selectAll");
                selectAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(200);
                var selected = await view.CoreWebView2.ExecuteScriptAsync("(()=>{let e=document.getElementById('field');return e.selectionStart===0&&e.selectionEnd===e.value.length})()");
                if (selected != "true" || menuError is not null)
                    throw new InvalidOperationException($"Browser menu command failed: {menuError ?? selected}");
                await Request();
                ((FrameworkElement)view).ContextMenu!.IsOpen = false;
                await Task.Delay(100);
                await Request();
                view.Visibility = Visibility.Hidden;
                await Task.Delay(100);
                if (((FrameworkElement)view).ContextMenu is not null)
                    throw new InvalidOperationException("Browser menu remained open after switching away.");
                view.Visibility = Visibility.Visible;
                await Request();
                // Removing the view while a menu is open must release its WebView2 deferral.
                BrowserContextMenu.Dismiss(view);
                browserWindow.Content = null;
                view.Dispose();
                await Task.Delay(100);
                if (((FrameworkElement)view).ContextMenu is not null || menuError is not null)
                    throw new InvalidOperationException("Browser menu did not release on unload.");

                async Task Request()
                {
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":60,\"y\":45,\"button\":\"right\",\"clickCount\":1}");
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":60,\"y\":45,\"button\":\"right\",\"clickCount\":1}");
                    for (var i = 0; i < 30 && ((FrameworkElement)view).ContextMenu is not { IsOpen: true }; i++)
                        await Task.Delay(50);
                    if (((FrameworkElement)view).ContextMenu is not { IsOpen: true })
                        throw new InvalidOperationException($"Browser context menu did not open: {menuError}");
                }
            }
            finally { browserWindow.Close(); }
            Console.WriteLine("PASS shop context target, text select-all command, actual WebView2 right-click command/submenu, dismiss/reopen and unload deferral cleanup");
        }
        finally { owner.Close(); }

        void CaptureMenu(ContextMenu context, string name)
        {
            context.UpdateLayout();
            var surface = (FrameworkElement)context.Template.FindName("MenuSurface", context);
            if (surface is null || surface.ActualWidth < 100)
                throw new InvalidOperationException("Branded context menu template is missing.");
            CaptureSurface(surface, name);
        }

        void CaptureSurface(FrameworkElement surface, string name)
        {
            var image = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(directory, name));
            encoder.Save(stream);
        }
    }

    private static async Task VerifyChromeAsync(string directory)
    {
        var registry = new StoreRegistry(directory);
        if (registry.Shops.Count == 0)
            registry.Add("演示店铺", Platform.All[0]);
        var preview = new MainWindow(registry, new ShopBrowserSessions(directory));
        preview.Show();
        try
        {
            await Task.Delay(300);
            var handle = new System.Windows.Interop.WindowInteropHelper(preview).Handle;
            var titlePoint = preview.PointToScreen(new Point(450, 20));
            var edgePoint = preview.PointToScreen(new Point(2, 300));
            if (HitTest(titlePoint) != 2 || HitTest(edgePoint) != 10)
                throw new InvalidOperationException("Native title dragging or edge resizing is unavailable.");
            var menu = (Menu)preview.FindName("MainMenu");
            if (!menu.Items.OfType<MenuItem>().Select(item => (string)item.Header)
                    .SequenceEqual(new[] { "文件", "编辑", "视图", "帮助" }))
                throw new InvalidOperationException("Chinese menu structure is incorrect.");
            var file = (MenuItem)menu.Items[0];
            file.IsSubmenuOpen = true;
            await Task.Delay(150);
            var popup = (System.Windows.Controls.Primitives.Popup)file.Template.FindName("PART_Popup", file);
            var surface = (FrameworkElement)popup.Child;
            var menuBitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            menuBitmap.Render(surface);
            var menuEncoder = new PngBitmapEncoder();
            menuEncoder.Frames.Add(BitmapFrame.Create(menuBitmap));
            using (var menuStream = File.Create(Path.Combine(directory, "menu-preview.png")))
                menuEncoder.Save(menuStream);
            if (((MenuItem)file.Items[1]).IsEnabled)
                throw new InvalidOperationException("Opening an unselected shop should be disabled.");
            file.IsSubmenuOpen = false;
            ((Button)preview.FindName("SidebarButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (((FrameworkElement)preview.FindName("StoreSidebar")).Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Sidebar did not collapse.");
            var edit = (MenuItem)menu.Items[1];
            ((MenuItem)edit.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (((FrameworkElement)preview.FindName("StoreSidebar")).Visibility != Visibility.Visible ||
                !((TextBox)preview.FindName("StoreSearch")).IsKeyboardFocused)
                throw new InvalidOperationException("Search did not reveal and focus the sidebar.");
            var maximize = (Button)preview.FindName("MaximizeButton");
            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(200);
            if (preview.WindowState != WindowState.Maximized)
                throw new InvalidOperationException("Maximize failed.");
            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(200);
            if (preview.WindowState != WindowState.Normal)
                throw new InvalidOperationException("Restore failed.");
            preview.Width = 850;
            preview.Height = 540;
            await Task.Delay(150);
            Capture("chrome-minimum.png");
            preview.Width = 1420;
            preview.Height = 860;
            await Task.Delay(150);
            Capture("chrome-preview.png");
            var view = (MenuItem)menu.Items[2];
            view.IsSubmenuOpen = true;
            await Task.Delay(150);
            if (view.Items.OfType<MenuItem>().Any(item => item.Tag is string && item.IsEnabled))
                throw new InvalidOperationException("Empty-page actions should be disabled.");
            view.IsSubmenuOpen = false;
            ((Button)preview.FindName("MinimizeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(150);
            if (preview.WindowState != WindowState.Minimized)
                throw new InvalidOperationException("Minimize failed.");
            preview.WindowState = WindowState.Normal;
            VerifyNotices(preview, directory);
            Console.WriteLine("PASS Chinese menu, empty selection/page actions, sidebar, search, maximize, restore, minimize, minimum size, native title dragging and edge resizing");

            long HitTest(Point point) => SendMessage(handle, 0x84, IntPtr.Zero,
                (IntPtr)(((int)point.Y << 16) | ((int)point.X & 0xffff))).ToInt64();

            void Capture(string name)
            {
                preview.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)preview.ActualWidth, (int)preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(preview);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(directory, name));
                encoder.Save(stream);
            }
        }
        finally { preview.Close(); }
    }

    private static void VerifyNotices(MainWindow owner, string directory)
    {
        var help = ((Menu)owner.FindName("MainMenu")).Items.OfType<MenuItem>().Last();
        Check(() => help.Items.OfType<MenuItem>().Single(item => (string)item.Header == "使用说明").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),
            "百川汇 · 使用说明", "usage-dialog.png", false);
        Check(() => help.Items.OfType<MenuItem>().Single(item => (string)item.Header == "关于百川汇").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),
            "关于百川汇", "about-dialog.png", false);
        var longMessage = string.Join("\n\n", Enumerable.Repeat("长消息测试：保留原来的店铺资料和登录目录；确认按钮应始终可见。", 55));
        Check(() => NoticeDialog.Show(owner, longMessage, "百川汇", warning: true),
            "百川汇", "warning-dialog.png", true);
        Console.WriteLine("PASS actual Help/About menu dialogs, branded icon/title, close button, scrollable long warning and visible confirmation");

        void Check(Action open, string title, string screenshot, bool scrollExpected)
        {
            Exception? failure = null;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, _) =>
            {
                var dialog = owner.OwnedWindows.OfType<NoticeDialog>().SingleOrDefault();
                if (dialog is null)
                    return;
                timer.Stop();
                try
                {
                    dialog.UpdateLayout();
                    if (dialog.Title != title || dialog.Icon is null || !dialog.IsVisible || dialog.ShowInTaskbar)
                        throw new InvalidOperationException("Notice branding or ownership is incorrect.");
                    var scroll = (ScrollViewer)dialog.FindName("MessageScroll");
                    var button = (Button)dialog.FindName("ConfirmButton");
                    var point = button.TranslatePoint(new Point(0, 0), dialog);
                    if (point.Y + button.ActualHeight > dialog.ActualHeight || dialog.ActualHeight > SystemParameters.WorkArea.Height)
                        throw new InvalidOperationException("Dialog confirmation is outside the visible area.");
                    if (scrollExpected && scroll.ExtentHeight <= scroll.ViewportHeight)
                        throw new InvalidOperationException("Long notice is not scrollable.");
                    var bitmap = new RenderTargetBitmap((int)dialog.ActualWidth, (int)dialog.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(dialog);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var stream = File.Create(Path.Combine(directory, screenshot)))
                        encoder.Save(stream);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure = error; dialog.Close(); }
            };
            timer.Start();
            try { open(); }
            finally { timer.Stop(); }
            if (failure is not null)
                throw failure;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static async Task RenderOfficialLogoAsync(string directory, Panel panel)
    {
        using var view = new WebView2 { Width = 128, Height = 128 };
        panel.Children.Add(view);
        await new ShopBrowserSessions(directory).InitializeAsync(Guid.NewGuid(), view);
        var ready = new TaskCompletionSource<bool>();
        view.NavigationCompleted += (_, args) => ready.TrySetResult(args.IsSuccess);
        view.CoreWebView2.NavigateToString("<html><style>html,body{margin:0;background:white}img{width:128px;height:128px}</style><img src='https://mmec.wxqcloud.qq.com.cn/shop/public/2024-10-29/64476828-8db5-4359-a648-c0755c28197e.svg'></html>");
        if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(30)))
            throw new InvalidOperationException("Official logo did not load.");
        var loaded = await view.CoreWebView2.ExecuteScriptAsync("document.images[0].naturalWidth > 0");
        if (loaded != "true")
            throw new InvalidOperationException("Official logo image is unavailable.");
        using var stream = File.Create(Path.Combine(directory, "weixin.png"));
        await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        panel.Children.Remove(view);
        Console.WriteLine("PASS official SVG rendered to local PNG");
    }

    private static void VerifyPicker(string directory)
    {
        var editor = new ShopEditor(null);
        Exception? failure = null;
        editor.Loaded += (_, _) => editor.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var save = (Button)editor.FindName("SaveButton");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (((TextBlock)editor.FindName("Validation")).Text.Length == 0)
                    throw new InvalidOperationException("Empty store name was accepted.");
                var picker = (ListBox)editor.FindName("PlatformInput");
                foreach (var platform in Platform.All)
                {
                    var logo = new BitmapImage(platform.LogoUri);
                    if (logo.PixelWidth == 0 || logo.PixelHeight == 0)
                        throw new InvalidOperationException($"Platform logo is missing: {platform.Id}");
                    picker.SelectedItem = platform;
                    if (((TextBlock)editor.FindName("PlatformTitle")).Text != platform.Name ||
                        ((TextBlock)editor.FindName("PlatformAddress")).Text != platform.Home.Host)
                        throw new InvalidOperationException("Platform selection did not update the details.");
                }
                ((TextBox)editor.FindName("NameInput")).Text = "验收店铺";
                editor.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)editor.ActualWidth, (int)editor.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(editor);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(directory, "add-store.png")))
                    encoder.Save(stream);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error)
            {
                failure = error;
                editor.Close();
            }
        }));
        var result = editor.ShowDialog();
        if (failure is not null)
            throw failure;
        if (result != true || editor.ShopName != "验收店铺" || editor.SelectedPlatform.Id != "1688")
            throw new InvalidOperationException("Add-store form returned unexpected data.");

        var existing = new Shop(Guid.NewGuid(), "原店铺名称", "taobao");
        var rename = new ShopEditor(existing);
        rename.Loaded += (_, _) => rename.Dispatcher.BeginInvoke(new Action(() =>
        {
            ((TextBox)rename.FindName("NameInput")).Text = "新的名称";
            ((Button)rename.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        if (((ListBox)rename.FindName("PlatformInput")).IsEnabled || rename.ShowDialog() != true ||
            rename.SelectedPlatform.Id != existing.PlatformId || rename.ShopName != "新的名称")
            throw new InvalidOperationException("Rename changed the store platform.");
        Console.WriteLine("PASS platform cards, field validation, selected platform, rename and screenshot");
        var cancelled = new ShopEditor(null);
        Exception? closeFailure = null;
        cancelled.Loaded += (_, _) => cancelled.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(cancelled).Handle;
                var title = cancelled.PointToScreen(new Point(200, 25));
                if (SendMessage(handle, 0x84, IntPtr.Zero, (IntPtr)(((int)title.Y << 16) | ((int)title.X & 0xffff))).ToInt64() != 2)
                    throw new InvalidOperationException("Editor custom title bar is not draggable.");
                if (cancelled.WindowStyle != WindowStyle.None || cancelled.Icon is null)
                    throw new InvalidOperationException("Editor window frame did not use the brand theme.");
                cancelled.Width = cancelled.MinWidth;
                cancelled.Height = cancelled.MinHeight;
                cancelled.UpdateLayout();
                var scroll = (ScrollViewer)cancelled.FindName("EditorScroll");
                scroll.ScrollToBottom();
                cancelled.UpdateLayout();
                if (scroll.ScrollableHeight <= 0 || scroll.VerticalOffset == 0)
                    throw new InvalidOperationException("Editor cannot scroll at its minimum size.");
                var saveButton = (Button)cancelled.FindName("SaveButton");
                var pos = saveButton.TranslatePoint(new Point(0, 0), scroll);
                if (pos.Y < 0 || pos.Y + saveButton.ActualHeight > scroll.ActualHeight)
                    throw new InvalidOperationException("Editor save button is unreachable at minimum size.");
                var bitmap = new RenderTargetBitmap((int)cancelled.ActualWidth, (int)cancelled.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(cancelled);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(directory, "editor-minimum.png")))
                    encoder.Save(stream);
                ((Button)cancelled.FindName("CancelEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error) { closeFailure = error; cancelled.Close(); }
        }));
        if (cancelled.ShowDialog() == true || closeFailure is not null)
            throw closeFailure ?? new InvalidOperationException("Cancelling the editor accepted changes.");
        Console.WriteLine("PASS branded editor title drag, minimum-size scrolling, visible save button and cancellation");
        var registry = new StoreRegistry(directory);
        foreach (var platform in Platform.All)
            registry.Add(platform.Name + "店铺", platform);
        var avatarShop = registry.Shops[0];
        var sampleAvatar = Path.Combine(directory, "sample-avatar.png");
        var avatarBitmap = new BitmapImage(Platform.All[0].LogoUri);
        var avatarEncoder = new PngBitmapEncoder();
        avatarEncoder.Frames.Add(BitmapFrame.Create(avatarBitmap));
        using (var stream = File.Create(sampleAvatar))
            avatarEncoder.Save(stream);
        var updated = registry.SetAvatar(avatarShop, sampleAvatar);
        var restored = new StoreRegistry(directory).Shops.Single(shop => shop.Id == updated.Id);
        if (!ReferenceEquals(restored.AvatarImage, restored.AvatarImage) ||
            (restored with { Name = "🍵茶店" }).Initial != "🍵")
            throw new InvalidOperationException("Avatar caching or Unicode initial failed.");
        if (restored.AvatarImage is null || restored.PlatformId != avatarShop.PlatformId ||
            registry.Shops[1].AvatarImage is not null)
            throw new InvalidOperationException("Shop avatar persistence or fallback failed.");
        var preview = new MainWindow(registry, new ShopBrowserSessions(directory));
        preview.Show();
        preview.UpdateLayout();
        var previewBitmap = new RenderTargetBitmap((int)preview.ActualWidth, (int)preview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        previewBitmap.Render(preview);
        var previewEncoder = new PngBitmapEncoder();
        previewEncoder.Frames.Add(BitmapFrame.Create(previewBitmap));
        using (var stream = File.Create(Path.Combine(directory, "shop-badges.png")))
            previewEncoder.Save(stream);
        preview.Close();
        Console.WriteLine("PASS eight offline logo resources, saved avatar, default avatar and platform badges");
    }

    private static async Task VerifyAsync(string phase, string directory, Uri origin, Panel panel)
    {
        var registry = new StoreRegistry(directory);
        var platform = Platform.All[0];
        if (phase == "write")
        {
            var first = registry.Add("烟测 A", platform);
            registry.Rename(first, "烟测 A 已重命名");
            registry.Add("烟测 B", platform);
        }

        var firstShop = registry.Shops.Single(shop => shop.Name == "烟测 A 已重命名");
        var secondShop = registry.Shops.Single(shop => shop.Name == "烟测 B");
        var sessions = new ShopBrowserSessions(directory);
        using var firstPage = await OpenAsync(firstShop);
        using var secondPage = await OpenAsync(secondShop);
        var firstCore = firstPage.CoreWebView2;
        var secondCore = secondPage.CoreWebView2;

        if (phase == "write")
        {
            await firstCore.ExecuteScriptAsync("document.cookie = 'shop=A; Path=/'; localStorage.setItem('account', 'A')");
            await CheckAsync(secondCore, "");
            await secondCore.ExecuteScriptAsync("document.cookie = 'shop=B; Path=/'; localStorage.setItem('account', 'B')");
            await CheckAsync(firstCore, "A");
            await CheckAsync(secondCore, "B");
            await sessions.SaveAsync(firstPage);
            await sessions.SaveAsync(secondPage);

            panel.Children.Remove(firstPage);
            firstPage.Dispose();
            sessions.Release(firstShop.Id);
            using var reopened = await OpenAsync(firstShop);
            await CheckAsync(reopened.CoreWebView2, "A");
            await CheckAsync(secondCore, "B");
            panel.Children.Remove(reopened);
            Console.WriteLine("PASS same-platform A/B isolation, rename, close and reopen one page");
        }
        else
        {
            await CheckAsync(firstCore, "A");
            await CheckAsync(secondCore, "B");
            Console.WriteLine("PASS fresh process restored distinct persistent cookies and local storage");
        }
        panel.Children.Clear();

        async Task<WebView2> OpenAsync(Shop shop)
        {
            var view = new WebView2 { Height = 100 };
            panel.Children.Add(view);
            await sessions.InitializeAsync(shop.Id, view).WaitAsync(TimeSpan.FromSeconds(30));
            var completed = new TaskCompletionSource<bool>();
            view.NavigationCompleted += (_, e) => completed.TrySetResult(e.IsSuccess);
            view.CoreWebView2.Navigate(origin.AbsoluteUri);
            if (!await completed.Task.WaitAsync(TimeSpan.FromSeconds(30)))
                throw new InvalidOperationException("Local test page failed to load.");
            return view;
        }
    }

    private static async Task CheckAsync(CoreWebView2 core, string expected)
    {
        var value = await core.ExecuteScriptAsync("(document.cookie.match(/(?:^|; )shop=([^;]+)/)?.[1] || '') + '|' + (localStorage.getItem('account') || '')");
        if (value != $"\"{expected}|{expected}\"")
            throw new InvalidOperationException($"Expected profile {expected}, saw {value}.");
    }

    private static async Task VerifyPlatformRoutesAsync(string directory, Panel panel, string? platformId = null)
    {
        var sessions = new ShopBrowserSessions(directory);
        var checks = await Task.WhenAll(Platform.All.Where(platform => platformId is null || platform.Id == platformId).Select(CheckRouteAsync));
        if (checks.Any(success => !success))
            throw new InvalidOperationException("At least one official platform entry did not load in WebView2.");

        async Task<bool> CheckRouteAsync(Platform platform)
        {
            using var view = new WebView2 { Height = 600, Width = 950 };
            panel.Children.Add(view);
            try
            {
                await sessions.InitializeAsync(Guid.NewGuid(), view).WaitAsync(TimeSpan.FromSeconds(30));
                var frames = new List<CoreWebView2Frame>();
                void TrackFrame(CoreWebView2Frame frame)
                {
                    frames.Add(frame);
                    frame.FrameCreated += (_, args) => TrackFrame(args.Frame);
                }
                view.CoreWebView2.FrameCreated += (_, args) => TrackFrame(args.Frame);
                var completed = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>();
                view.NavigationCompleted += (_, e) =>
                {
                    // A sign-in redirect can cancel a provisional document or leave it with status 0.
                    if (e.IsSuccess && e.HttpStatusCode is >= 200 and < 300)
                        completed.TrySetResult(e);
                };
                view.Source = platform.Home;
                var result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(75));
                var host = Uri.TryCreate(view.CoreWebView2.Source, UriKind.Absolute, out var uri) ? uri.Host : "";
                var success = result.IsSuccess && result.HttpStatusCode is >= 200 and < 400;
                if (platform.Id is "douyin" or "1688")
                {
                    // The public recruitment page also returns 200. Check the signed-out merchant flow.
                    success = false;
                    for (var attempt = 0; attempt < 60; attempt++)
                    {
                        await Task.Delay(500);
                        var probe = await view.CoreWebView2.ExecuteScriptAsync(
                            "(/扫码登录|验证码登录|密码登录|手机登录|获取验证码|扫码登|手机号登录|短信登录/.test(document.body?.innerText || ''))");
                        var current = new Uri(view.CoreWebView2.Source);
                        var loginPage = platform.Id == "douyin"
                            ? current.Host == "fxg.jinritemai.com" && current.AbsolutePath.StartsWith("/login/", StringComparison.OrdinalIgnoreCase)
                            : current.Host is "login.taobao.com" or "login.1688.com" or "pass.1688.com";
                        if (probe == "true" && loginPage)
                        {
                            success = true;
                            break;
                        }
                    }
                    var destination = new Uri(view.CoreWebView2.Source);
                    host = destination.Host;
                    Console.WriteLine($"{platform.Id} merchant sign-in: {host}, controls={success}");
                }
                if (platform.Id is "weixin" or "kuaishou" or "tmall")
                {
                    success = false;
                    for (var attempt = 0; attempt < 60; attempt++)
                    {
                        await Task.Delay(500);
                        var probe = await view.CoreWebView2.ExecuteScriptAsync(
                            "(/扫码|微信登录|手机号登录|密码登录|短信登录|验证码登录/.test(document.body?.innerText || ''))");
                        if (platform.Id == "tmall" && probe != "true")
                        {
                            foreach (var frame in frames.ToArray())
                            {
                                if (frame.IsDestroyed() == 0)
                                {
                                    probe = await frame.ExecuteScriptAsync(
                                        "(/密码登录|短信登录|扫码登录/.test(document.body?.innerText || ''))");
                                    if (probe == "true")
                                        break;
                                }
                            }
                        }
                        var destination = new Uri(view.CoreWebView2.Source);
                        host = destination.Host;
                        var expectedHost = platform.Id switch
                        {
                            "weixin" => host is "store.weixin.qq.com" or "channels.weixin.qq.com",
                            "kuaishou" => host == "login.kwaixiaodian.com",
                            "tmall" => host is "login.tmall.com" or "login.taobao.com" or "loginmyseller.taobao.com",
                            _ => false
                        };
                        if (expectedHost && probe == "true")
                        {
                            success = true;
                            break;
                        }
                    }
                    using var capture = File.Create(Path.Combine(directory, platform.Id + "-login.png"));
                    await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, capture);
                    Console.WriteLine($"{platform.Id} merchant sign-in: {host}, controls={success}");
                }
                Console.WriteLine($"{(success ? "PASS" : "FAIL")} {platform.Id} {result.HttpStatusCode} {host} {result.WebErrorStatus}");
                return success;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"FAIL {platform.Id}: {error.Message}");
                return false;
            }
            finally
            {
                panel.Children.Remove(view);
            }
        }
    }

    private static async Task VerifyWorkbenchTabsAsync(string directory, bool profileOnly)
    {
        var registry = new StoreRegistry(directory);
        var platform = Platform.All[0];
        var first = registry.Add("烟测一店", platform);
        var second = registry.Add("烟测二店", platform);
        var workbench = new MainWindow(registry, new ShopBrowserSessions(directory))
        {
            Width = 1000, Height = 660, ShowInTaskbar = false, ShowActivated = false, Opacity = 0
        };
        workbench.Show();
        try
        {
            var list = (ListBox)workbench.FindName("ShopList");
            var button = (Button)workbench.FindName("OpenShopButton");
            var tabs = (TabControl)workbench.FindName("Pages");
            var host = (Grid)workbench.FindName("BrowserHost");
            await OpenAsync(first, 0);
            await OpenAsync(second, 1);
            tabs.SelectedIndex = 0;
            await VerifyActiveAsync(0);
            tabs.SelectedIndex = 1;
            await VerifyActiveAsync(1);
            var search = (TextBox)workbench.FindName("StoreSearch");
            search.Text = "二店";
            if (list.Items.Count != 1 || ((Shop)list.Items[0]).Id != second.Id)
                throw new InvalidOperationException("Shop search returned the wrong store.");
            search.Clear();
            var opened = (RadioButton)workbench.FindName("OpenedStores");
            opened.IsChecked = true;
            if (list.Items.Count != 2)
                throw new InvalidOperationException("The open-store filter did not contain both active stores.");
            if (!profileOnly)
                Console.WriteLine("PASS workbench opened two isolated PDD tabs and rendered both after switching");
            Console.WriteLine("PASS sidebar search and open-store filter");
            if (!profileOnly)
                return;
            search.Text = "二店";
            list.SelectedItem = second;
            _ = workbench.Dispatcher.BeginInvoke(new Action(() =>
            {
                var editor = workbench.OwnedWindows.OfType<ShopEditor>().Single();
                ((TextBox)editor.FindName("NameInput")).Text = "烟测三店";
                ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            ((Button)workbench.FindName("AddShopButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (tabs.Items.Count != 3 || tabs.SelectedIndex != 2 || search.Text != "二店" || list.SelectedItem != null)
                throw new InvalidOperationException("Filtered add did not open the new store or changed search.");
            await VerifyActiveAsync(2);
            var profile = ((WebView2)host.Children[2]).CoreWebView2.Environment.UserDataFolder;
            if (Path.GetFileName(Path.TrimEndingDirectorySeparator(profile)) != registry.Shops.Last().Id.ToString("N"))
                throw new InvalidOperationException("New tab opened the wrong store profile.");
            Console.WriteLine("PASS filtered add opened the new store profile and preserved search");

            Task OpenAsync(Shop shop, int index)
            {
                list.SelectedItem = shop;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return VerifyActiveAsync(index);
            }

            async Task VerifyActiveAsync(int index)
            {
                var deadline = DateTime.UtcNow.AddSeconds(45);
                while (DateTime.UtcNow < deadline)
                {
                    if (profileOnly && host.Children.Count > index &&
                        host.Children[index] is WebView2 { IsVisible: true, CoreWebView2: not null })
                        return;
                    if (host.Children.Count > index && host.Children[index] is WebView2 { IsVisible: true, CoreWebView2: { } core }
                        && Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) && uri.Host == "mms.pinduoduo.com"
                        && await core.ExecuteScriptAsync("document.readyState") == "\"complete\"")
                    {
                        using var rendered = new MemoryStream();
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, rendered);
                        rendered.Position = 0;
                        var bitmap = BitmapDecoder.Create(rendered, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                        if (HasLightPixels(bitmap))
                            return;
                    }
                    await Task.Delay(250);
                }
                var status = ((TextBlock)workbench.FindName("PageStatus")).Text;
                throw new InvalidOperationException($"Store tab {index + 1} did not render. {status}");
            }
        }
        finally
        {
            workbench.Close();
        }
    }

    private static bool HasLightPixels(BitmapSource bitmap)
    {
        var formatted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = bitmap.PixelWidth * 4;
        var bytes = new byte[stride * bitmap.PixelHeight];
        formatted.CopyPixels(bytes, stride, 0);
        for (var offset = 0; offset < bytes.Length; offset += 4)
        {
            if (bytes[offset] > 120 && bytes[offset + 1] > 120 && bytes[offset + 2] > 120)
                return true;
        }
        return false;
    }

    private static async Task ServeAsync(TcpListener server, CancellationToken token)
    {
        var requests = new List<Task>();
        try
        {
            while (true)
            {
                var connection = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
                // Chromium opens speculative idle TCP connections. Reading one inline would
                // block every later request, producing random browser/navigation timeouts.
                requests.Add(RespondAsync(connection));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally { await Task.WhenAll(requests).ConfigureAwait(false); }

        async Task RespondAsync(TcpClient connection)
        {
            using (connection)
            using (var request = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                request.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    using var stream = connection.GetStream();
                    var buffer = new byte[8192];
                    if (await stream.ReadAsync(buffer, request.Token).ConfigureAwait(false) == 0) return;
                    const string body = "<!doctype html><title>Session smoke</title>";
                    var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                    await stream.WriteAsync(response, request.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested)
                { if (!token.IsCancellationRequested) Console.WriteLine("INFO expired idle local HTTP preconnection"); }
                catch (IOException error)
                { Console.WriteLine($"INFO local HTTP peer closed: {error.GetType().Name}"); }
            }
        }
    }

    private static async Task VerifyHttpPreconnectAsync(Uri origin)
    {
        using var firstIdle = new TcpClient();
        using var secondIdle = new TcpClient();
        await firstIdle.ConnectAsync(origin.Host, origin.Port);
        await secondIdle.ConnectAsync(origin.Host, origin.Port);
        using var client = new HttpClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => client.GetStringAsync(origin)))
            .WaitAsync(TimeSpan.FromSeconds(3));
        if (responses.Any(body => !body.Contains("<title>Session smoke</title>")))
            throw new InvalidOperationException("Local HTTP fixture returned an unexpected document.");
        Console.WriteLine("PASS idle Chromium preconnections do not block concurrent local HTTP requests");
    }
}
