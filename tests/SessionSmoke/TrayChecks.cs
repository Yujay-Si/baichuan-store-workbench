using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    private static async Task VerifyUnavailableTrayAsync(string directory)
    {
        var window = new MainWindow(new StoreRegistry(directory), new ShopBrowserSessions(directory));
        window.Show();
        try
        {
            try
            {
                EnableTestTray(window, Guid.NewGuid());
                throw new InvalidOperationException("Host capability changed: native tray works; run the full tray suite instead.");
            }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException
                && error.InnerException.Message.Contains("无法向 Windows 注册")) { }
            if (!window.IsVisible || window.HasClosed
                || typeof(MainWindow).GetField("trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is not null
                || typeof(MainWindow).GetField("trayActivation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is not null)
                throw new InvalidOperationException("Tray failure leaked a registration or hid the main window.");
            window.Close();
            await Until(() => window.HasClosed);
            Console.WriteLine("PASS unavailable native notification area leaves window visible, releases tray resources and ordinary close exits instead of hiding");
        }
        finally { if (!window.HasClosed) { TrayMethod(window, "RequestExit"); await Until(() => window.HasClosed); } }
    }

    private static async Task VerifyTrayAsync(string directory, Uri origin)
    {
        var registry = new StoreRegistry(directory);
        var shop = registry.Add("托盘隔离测试", Platform.All[0]);
        var window = new MainWindow(registry, new ShopBrowserSessions(directory));
        window.Show();
        var identity = Guid.NewGuid();
        EnableTestTray(window, identity);
        var hwnd = new WindowInteropHelper(window).Handle;
        var icon = typeof(MainWindow).GetField("trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((_, _) => Console.WriteLine($"INFO tray popup opened; ownerActive={window.IsActive}; ownerVisible={window.IsVisible}")));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler((_, _) => Console.WriteLine($"INFO tray popup closed; ownerActive={window.IsActive}; ownerVisible={window.IsVisible}")));
        var activationType = typeof(MainWindow).Assembly.GetType("StoreWorkbench.TrayActivation")!;
        var channel = (string)activationType.GetProperty("DefaultName", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)! + "." + identity.ToString("N");
        bool ActivateExisting() => (bool)activationType.GetMethod("TryActivate", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [channel])!;
        var identifier = new TrayIdentifier { Size = (uint)Marshal.SizeOf<TrayIdentifier>(), Window = hwnd, Id = 1, Guid = identity };
        var registeredData = icon.GetType().GetField("data", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(icon)!;
        var flags = (uint)registeredData.GetType().GetField("Flags", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(registeredData)!;
        if ((flags & 0x20) == 0) identifier.Guid = Guid.Empty;
        Console.WriteLine($"INFO Shell icon identity={(identifier.Guid == Guid.Empty ? "window/id" : "GUID")}; architecture={RuntimeInformation.ProcessArchitecture}");
        try
        {
            await Until(() => ShellNotifyIconGetRect(ref identifier, out _) == 0);
            var page = typeof(MainWindow).GetMethod("AddPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [shop, true])!;
            if (!await (Task<bool>)typeof(MainWindow).GetMethod("InitializePageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [page])!)
                throw new InvalidOperationException("Tray fixture browser initialization failed.");
            var view = ((Grid)window.FindName("BrowserHost")).Children.OfType<WebView2>().Single();
            var loaded = new TaskCompletionSource();
            view.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(origin.AbsoluteUri) && e.Uri != "about:blank") e.Cancel = true; };
            view.CoreWebView2.NavigationCompleted += (_, e) => { if (e.IsSuccess) loaded.TrySetResult(); };
            view.CoreWebView2.Navigate(origin.AbsoluteUri);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await view.CoreWebView2.ExecuteScriptAsync("document.body.innerHTML='<input id=note value=保留输入内容>'; window.trayState=123; document.cookie='tray-session=original;path=/';localStorage.setItem('tray-state','original')");
            var navigations = 0;
            view.CoreWebView2.NavigationStarting += (_, _) => navigations++;
            var tabs = (TabControl)window.FindName("Pages");
            var selected = tabs.SelectedItem;
            window.WindowState = WindowState.Maximized;
            ((Button)window.FindName("CloseWindowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !window.IsVisible);
            if (window.HasClosed || tabs.Items.Count != 1 || view.CoreWebView2 is null || ShellNotifyIconGetRect(ref identifier, out _) != 0)
                throw new InvalidOperationException("Window close disposed pages or lost the tray icon.");
            await (Task)typeof(MainWindow).GetMethod("CheckpointSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [page])!;
            var snapshot = Path.Combine(view.CoreWebView2.Environment.UserDataFolder, "session-cookies.bin");
            if (!File.Exists(snapshot)) throw new InvalidOperationException("Hidden page did not checkpoint its session.");
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x202));
            await Until(() => window.IsVisible);
            if (window.WindowState != WindowState.Maximized || tabs.SelectedItem != selected || navigations != 0
                || await view.CoreWebView2.ExecuteScriptAsync("document.getElementById('note').value+'|'+window.trayState") != "\"保留输入内容|123\"")
                throw new InvalidOperationException("Tray restore changed the active document or window state.");
            Console.WriteLine("PASS native Shell icon registered, close button hides, hidden checkpoint continues, left-click restores original browser/form/maximized state");

            window.Close();
            await Until(() => !window.IsVisible);
            if (!ActivateExisting()) throw new InvalidOperationException("Existing tray instance did not accept activation signal.");
            await Until(() => window.IsVisible);
            window.Close();
            await Until(() => !window.IsVisible);
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x401));
            await Until(() => window.IsVisible);
            window.WindowState = WindowState.Minimized;
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x400));
            await Until(() => window.WindowState == WindowState.Maximized);
            if (tabs.Items.Count != 1 || navigations != 0) throw new InvalidOperationException("Activation duplicated or navigated the page.");
            Console.WriteLine("PASS ordinary window close hides, existing-instance signal, keyboard tray activation and minimized restoration reuse the same window");

            var nativeType = icon.GetType();
            var iconData = nativeType.GetField("data", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(icon)!;
            nativeType.GetMethod("ShellNotifyIcon", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [2u, iconData]);
            if (ShellNotifyIconGetRect(ref identifier, out _) == 0) throw new InvalidOperationException("Explorer recovery fixture did not remove old Shell entry.");
            var recreatedMessage = (uint)nativeType.GetField("taskbarCreated", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(icon)!;
            TraySendMessage(hwnd, recreatedMessage, IntPtr.Zero, IntPtr.Zero);
            await Until(() => ShellNotifyIconGetRect(ref identifier, out _) == 0);
            if (navigations != 0 || tabs.SelectedItem != selected) throw new InvalidOperationException("Explorer recovery altered the active page.");
            Console.WriteLine("PASS simulated Explorer icon-table loss recreates the same Shell icon without restarting pages");

            var snapshotBefore = File.ReadAllBytes(snapshot);
            await view.CoreWebView2.ExecuteScriptAsync("document.cookie='tray-session=changed;path=/'");
            using (File.Open(snapshot + ".pending", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                window.Close();
                await Until(() => !window.IsVisible);
                var observed = false;
                var dismiss = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                dismiss.Tick += (_, _) =>
                {
                    if (window.OwnedWindows.OfType<NoticeDialog>().FirstOrDefault() is not { } notice) return;
                    observed = true; dismiss.Stop(); notice.Close();
                };
                dismiss.Start();
                try
                {
                    ExecuteTrayCommand(icon, 0xB002);
                    await Until(() => observed && window.IsEnabled);
                }
                finally { dismiss.Stop(); }
                if (!window.IsVisible || window.HasClosed || !File.ReadAllBytes(snapshot).SequenceEqual(snapshotBefore)
                    || ShellNotifyIconGetRect(ref identifier, out _) != 0)
                    throw new InvalidOperationException("Failed tray exit lost the window, tray or original session snapshot.");
            }
            Console.WriteLine("PASS hidden tray exit save failure restores usable window and preserves tray icon and original cookie snapshot");

            CancelEventHandler cancel = (_, e) => e.Cancel = true;
            window.Closing += cancel;
            TrayMethod(window, "RequestExit");
            await Task.Delay(500);
            window.Closing -= cancel;
            if (window.HasClosed || (bool)window.GetType().GetField("exitRequested", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!)
                throw new InvalidOperationException("Cancelled explicit exit did not restore normal close-to-tray behavior.");
            window.Close();
            await Until(() => !window.IsVisible);
            ExecuteTrayCommand(icon, 0xB001);
            await Until(() => window.IsVisible);
            window.Close();
            await Until(() => !window.IsVisible);
            TraySendMessage(hwnd, 0x111, (IntPtr)0xB001, IntPtr.Zero);
            await Until(() => window.IsVisible);
            Console.WriteLine("PASS cancelled explicit exit resets close-to-tray behavior; tray menu Open restores the existing window");

            var popupField = icon.GetType().GetField("contextMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await PrepareForegroundInput(window);
            window.Close();
            await Until(() => !window.IsVisible);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x7B));
            await Until(() => popupField.GetValue(icon) is ContextMenu { IsOpen: true });
            var actualMenu = (ContextMenu)popupField.GetValue(icon)!;
            if (!actualMenu.Items.OfType<MenuItem>().Select(item => (string)item.Header).SequenceEqual(new[] { "打开百川汇", "完全退出" }))
                throw new InvalidOperationException("Tray popup has unexpected menu items.");
            if (!ActivateExisting()) throw new InvalidOperationException("Activation failed while tray menu was open.");
            await Until(() => window.IsVisible && !actualMenu.IsOpen);
            await TrayMenuClosed(actualMenu);
            await PrepareForegroundInput(window);
            window.Close();
            await Until(() => !window.IsVisible);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x7B));
            await Until(() => popupField.GetValue(icon) is ContextMenu { IsOpen: true });
            actualMenu = (ContextMenu)popupField.GetValue(icon)!;
            actualMenu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.IsVisible);
            await TrayMenuClosed(actualMenu);
            await PrepareForegroundInput(window);
            window.Close();
            await Until(() => !window.IsVisible);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            TraySendMessage(hwnd, 0x8047, IntPtr.Zero, (IntPtr)((1 << 16) | 0x7B));
            await Until(() => popupField.GetValue(icon) is ContextMenu { IsOpen: true });
            actualMenu = (ContextMenu)popupField.GetValue(icon)!;
            Screenshot(actualMenu, Path.Combine(directory, "tray-menu.png"));
            actualMenu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.HasClosed);
            if (ShellNotifyIconGetRect(ref identifier, out _) == 0 || ActivateExisting()
                || icon.GetType().GetField("menuAnchor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(icon) is not null)
                throw new InvalidOperationException("Full exit leaked a tray icon, menu host or activation listener.");
            var sessions = new ShopBrowserSessions(directory);
            using var restored = new WebView2();
            var hostWindow = new Window { Content = restored, Width = 500, Height = 300 };
            hostWindow.Show();
            try
            {
                await sessions.InitializeAsync(shop.Id, restored);
                var cookie = (await restored.CoreWebView2.CookieManager.GetCookiesAsync(origin.AbsoluteUri)).SingleOrDefault(item => item.Name == "tray-session");
                if (cookie?.Value != "changed") throw new InvalidOperationException("Explicit tray exit did not save the latest cookie.");
            }
            finally { hostWindow.Close(); }
            Console.WriteLine("PASS native menu Full Exit saves latest session, removes Shell icon and disposes activation listener");
            Console.WriteLine("PASS actual tray popup Open/Exit clicks and activation while menu is open remain responsive without a modal native loop");
        }
        finally
        {
            if (!window.HasClosed)
            {
                TrayMethod(window, "RequestExit");
                await Until(() => window.HasClosed);
            }
        }

        await CheckSystemExit(cancelled: true);
        await CheckSystemExit(cancelled: false);
        await CheckMissingTray();

        async Task CheckMissingTray()
        {
            var fallback = new MainWindow(registry, new ShopBrowserSessions(directory));
            fallback.Show();
            EnableTestTray(fallback, Guid.NewGuid());
            var missing = typeof(MainWindow).GetField("trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fallback)!;
            var data = missing.GetType().GetField("data", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(missing)!;
            missing.GetType().GetMethod("ShellNotifyIcon", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [2u, data]);
            missing.GetType().GetField("registered", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(missing, false);
            var dismissed = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                if (fallback.OwnedWindows.OfType<NoticeDialog>().FirstOrDefault() is not { } dialog) return;
                timer.Stop(); dismissed = true; dialog.Close();
            };
            timer.Start();
            _ = fallback.Dispatcher.BeginInvoke(new Action(() => typeof(MainWindow).GetMethod("ShowTrayFailure", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(fallback, [new InvalidOperationException("模拟托盘不可用")])));
            try { await Until(() => dismissed); }
            finally { timer.Stop(); }
            if (typeof(MainWindow).GetField("trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fallback) is not null || !fallback.IsVisible)
                throw new InvalidOperationException("Unavailable tray did not fall back to visible window mode.");
            fallback.Close();
            await Until(() => fallback.HasClosed);
            Console.WriteLine("PASS unavailable Shell tray restores visible window and disables hide-to-tray instead of losing access to the app");
        }

        async Task CheckSystemExit(bool cancelled)
        {
            var closing = new MainWindow(registry, new ShopBrowserSessions(directory));
            closing.Show();
            EnableTestTray(closing, Guid.NewGuid());
            TrayMethod(closing, "PrepareForSystemExit");
            if (cancelled)
            {
                TraySendMessage(new WindowInteropHelper(closing).Handle, 0x16, IntPtr.Zero, IntPtr.Zero);
                closing.Close();
                await Until(() => !closing.IsVisible);
                if (closing.HasClosed) throw new InvalidOperationException("Cancelled logoff left window-close in exit mode.");
                TrayMethod(closing, "RequestExit");
            }
            else closing.Close();
            await Until(() => closing.HasClosed);
            Console.WriteLine(cancelled ? "PASS cancelled system logoff restores close-to-tray mode" : "PASS simulated system ending closes directly without hiding or blocking shutdown");
        }
    }

    private static void EnableTestTray(MainWindow window, Guid id) =>
        typeof(MainWindow).GetMethod("EnableTrayLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [id]);
    private static void TrayMethod(MainWindow window, string method) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
    private static void ExecuteTrayCommand(object icon, uint command) =>
        icon.GetType().GetMethod("ExecuteCommand", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(icon, [command]);
    private static Task TrayMenuClosed(ContextMenu menu) => Until(() => !menu.IsOpen
        && (PresentationSource.FromVisual(menu) is not HwndSource source || !TrayWindowVisible(source.Handle)));

    private static async Task PrepareForegroundInput(MainWindow window)
    {
        // Synthetic Shell callbacks do not carry the foreground permission of a real
        // user click. Establish that input precondition only on the disposable CI desktop.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        TrayKeyboardEvent(0x12, 0, 0, UIntPtr.Zero);
        TrayKeyboardEvent(0x12, 0, 2, UIntPtr.Zero);
        var handle = new WindowInteropHelper(window).Handle;
        TraySetForeground(handle);
        await Until(() => TrayGetForeground() == handle);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    [StructLayout(LayoutKind.Sequential)] private struct TrayIdentifier { internal uint Size; internal IntPtr Window; internal uint Id; internal Guid Guid; }
    [StructLayout(LayoutKind.Sequential)] private struct TrayRect { internal int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconGetRect")] private static extern int ShellNotifyIconGetRect(ref TrayIdentifier identifier, out TrayRect rect);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr TraySendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TrayWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void TrayKeyboardEvent(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TraySetForeground(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr TrayGetForeground();
}
