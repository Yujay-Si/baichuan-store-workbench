using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace StoreWorkbench;

public partial class MainWindow : Window
{
    public static RoutedUICommand SetAvatarCommand { get; } = new("设置店铺头像", nameof(SetAvatarCommand), typeof(MainWindow));
    private sealed class Page(Shop shop, bool isHome)
    {
        public Shop Shop { get; set; } = shop;
        public bool IsHome { get; } = isHome;
        public Page? Opener { get; set; }
        public string DocumentTitle { get; set; } = "";
        public long LastActivated { get; set; }
        public TabItem Tab { get; } = new();
        public WebView2 Browser { get; private set; } = new();
        public CoreWebView2? Core => Browser.CoreWebView2;
        public string Status { get; set; } = "正在启动浏览器…";
        public bool Closed { get; set; }
        public bool Failed { get; set; }
        public bool Initialized { get; set; }
        public Uri? LastWebAddress { get; set; }
        public int AvatarEpoch { get; set; }

        public void ResetBrowser()
        {
            Initialized = false;
            BrowserContextMenu.Dismiss(Browser);
            Browser.Dispose();
            Browser = new WebView2();
        }
    }

    private readonly StoreRegistry registry;
    private readonly ShopBrowserSessions sessions;
    private Page? ActivePage => (Pages.SelectedItem as TabItem)?.Tag as Page;

    public MainWindow(StoreRegistry registry, ShopBrowserSessions sessions, Uri? avatarTestOrigin = null)
    {
        this.registry = registry;
        this.sessions = sessions;
        sidebarLayout = new SidebarLayout(registry);
        shopMetadata = new ShopMetadata(registry);
        avatarPolicy = new AvatarSyncPolicy(registry);
        avatarSync = new AvatarSynchronizer(registry, avatarPolicy, avatarTestOrigin);
        InitializeComponent();
        ((ShopAnnotationConverter)Resources["ShopAnnotation"]).Metadata = shopMetadata;
        CommandBindings.Add(new CommandBinding(SetAvatarCommand,
            (_, e) => { SetShopAvatar(new MenuItem { DataContext = e.Parameter }, e); e.Handled = true; },
            (_, e) => { e.CanExecute = e.Parameter is Shop; e.Handled = true; }));
        InitializeChrome();
        InitializeSidebar();
        InitializeAvatarSync();
        InitializeSessionPersistence();
        RefreshShopList();
    }

    private void AddShop(object sender, RoutedEventArgs e) => EditShop(null);

    private void OpenShopMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(ShopList, source) is not ListBoxItem { DataContext: Shop shop } item)
            return;
        ShopList.SelectedItem = shop;
        // Let WPF open the shared menu so mouse and keyboard requests use the same theme.
    }

    private void SetShopAvatar(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: Shop shop })
            return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "百川汇 · 选择店铺头像",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.ico",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true)
            return;
        try
        {
            avatarPolicy.SetEnabled(shop.Id, false);
            var updated = registry.SetAvatar(shop, picker.FileName);
            RefreshShopList();
            ShopList.SelectedItem = updated;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            NoticeDialog.Show(this, $"设置店铺头像失败。\n{error.Message}", "百川汇", warning: true);
        }
    }

    private void RenameShop(object sender, RoutedEventArgs e)
    {
        if (ShopList.SelectedItem is Shop shop)
            EditShop(shop);
    }

    private async void EditShop(Shop? shop)
    {
        var editor = new ShopEditor(shop) { Owner = this };
        if (editor.ShowDialog() != true)
            return;

        try
        {
            var updated = shop is null
                ? registry.Add(editor.ShopName, editor.SelectedPlatform)
                : registry.Rename(shop, editor.ShopName);
            RefreshShopList();
            ShopList.SelectedItem = ShopList.Items.Contains(updated) ? updated : null;
            foreach (var page in Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag)
                         .Where(page => page.Shop.Id == updated.Id))
            {
                page.Shop = updated;
                SetHeader(page);
            }
            DisplayStatus();
            if (shop is null)
            {
                // The active filter can hide the new shop and leave an older selection in place.
                await OpenShopAsync(updated);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            NoticeDialog.Show(this, $"保存店铺失败。\n\n{error.Message}", "百川汇",
                warning: true);
        }
    }

    private async void OpenSelectedShop(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs mouse && (mouse.ChangedButton != MouseButton.Left
            || Environment.TickCount64 < ignoreSidebarClickUntil
            || Ancestor<ListBoxItem>(mouse.OriginalSource as DependencyObject)?.DataContext is not Shop))
            return;
        if (ShopList.SelectedItem is Shop shop)
            await OpenShopAsync(shop);
    }

    private async Task OpenShopAsync(Shop shop)
    {
        if (closingShops.Contains(shop.Id) || savingExit || exitSaved || !registry.Shops.Any(item => item.Id == shop.Id)) return;
        var opened = PreferredPage(shop.Id)?.Tab;
        if (opened is not null)
        {
            SelectPage((Page)opened.Tag);
            return;
        }

        var created = AddPage(shop, isHome: true);
        ShopList.SelectedItem = ShopList.Items.Contains(shop) ? shop : null;
        if (await InitializePageAsync(created))
            created.Core!.Navigate(shop.Platform.Home.AbsoluteUri);
    }

    private void ShopListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenSelectedShop(sender, e);
        }
    }

    private Page AddPage(Shop shop, bool isHome) => CreatePage(shop, isHome, null);

    private Page CreatePage(Shop shop, bool isHome, Page? opener)
    {
        var page = new Page(shop, isHome) { Opener = opener };
        page.Tab.Tag = page;
        page.Browser.Visibility = Visibility.Hidden;
        BrowserHost.Children.Add(page.Browser);
        SetHeader(page);
        Pages.Visibility = Visibility.Visible;
        BrowserHost.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        var insert = opener is not null ? Pages.Items.IndexOf(opener.Tab) + 1 : Pages.Items.Count;
        Pages.Items.Insert(insert, page.Tab);
        SelectPage(page);
        RefreshShopList();
        return page;
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (ShopList is not null && SearchHint is not null && StoreCount is not null && Pages is not null)
            RefreshShopList();
    }

    private void RefreshShopList()
    {
        var selected = ShopList.SelectedItem as Shop;
        var query = StoreSearch.Text.Trim();
        var openIds = Pages.Items.OfType<TabItem>().Select(tab => ((Page)tab.Tag).Shop.Id).ToHashSet();
        var shown = sidebarLayout.OrderedShops().Where(shop =>
            (OpenedStores.IsChecked != true || openIds.Contains(shop.Id)) &&
            shop.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        SetSidebarItems(shown, query.Length != 0 || OpenedStores.IsChecked == true);
        if (selected is not null)
            ShopList.SelectedItem = shown.FirstOrDefault(shop => shop.Id == selected.Id);
        SearchHint.Visibility = StoreSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StoreCount.Text = $"登记 {registry.Shops.Count} 家  ·  已打开 {openIds.Count} 家";
    }

    private void SetHeader(Page page)
    {
        var header = new DockPanel { LastChildFill = true };
        var close = new Button
        {
            Style = (Style)FindResource("TabCloseButton"),
            ToolTip = "关闭此页面",
        };
        var title = PageTitle(page);
        System.Windows.Automation.AutomationProperties.SetName(close, $"关闭页面：{page.Shop.DisplayName} · {title}");
        close.Click += async (_, e) =>
        {
            e.Handled = true;
            await ClosePageAsync(page);
        };
        // Button handles mouse-down itself, so closing an inactive tab keeps the current page selected.
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = title,
            MaxWidth = 210,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{page.Shop.DisplayName}\n{title}"
        });
        page.Tab.Header = header;
        System.Windows.Automation.AutomationProperties.SetName(page.Tab, $"{page.Shop.DisplayName} · {title}");
        page.Tab.ToolTip = $"{page.Shop.DisplayName}\n{title}\n按住标签文字可调整本店页面顺序；关闭子页面后返回来源页面";
    }

    private async Task<bool> InitializePageAsync(Page page)
    {
        try
        {
            await sessions.InitializeAsync(page.Shop.Id, page.Browser);
            if (page.Closed)
                return false;

            var core = page.Core!;
            await avatarSync.AttachAsync(page.Shop.Id, core);
            BrowserContextMenu.Attach(page.Browser, this, message => SetStatus(page, message));
            core.NewWindowRequested += (_, args) => OpenPopup(page, args);
            core.DocumentTitleChanged += (_, _) =>
            {
                if (page.Closed) return;
                page.DocumentTitle = core.DocumentTitle;
                SetHeader(page);
            };
            core.WindowCloseRequested += async (_, _) =>
            {
                browserCloseRequests++;
                if (!page.IsHome)
                    await ClosePageAsync(page);
            };
            core.NavigationStarting += (_, args) =>
            {
                page.AvatarEpoch++;
                if (!IsBrowserAddress(args.Uri))
                    args.Cancel = true;
                else if (IsWebAddress(args.Uri, out var address))
                {
                    page.LastWebAddress = address;
                    SetStatus(page, "正在加载…");
                }
            };
            core.NavigationCompleted += (sender, args) =>
            {
                if (!args.IsSuccess && args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
                    return;
                if (args.IsSuccess && !IsWebAddress(core.Source, out _))
                {
                    if (page.IsHome)
                        SetStatus(page, "店铺页面尚未打开，可以点击刷新重新加载。");
                    return;
                }
                SetStatus(page, args.IsSuccess
                    ? DescribeLocation(page.Shop.Platform, core.Source)
                    : $"页面加载失败（{args.WebErrorStatus}），可以点击刷新。");
                if (args.IsSuccess)
                {
                    ScheduleAvatarSync(page);
                    ScheduleSessionCheckpoint(page);
                }
            };
            core.HistoryChanged += (_, _) => { page.AvatarEpoch++; ScheduleAvatarSync(page); ScheduleSessionCheckpoint(page); };
            core.ProcessFailed += (_, args) =>
            {
                page.Failed = true;
                SetStatus(page, $"浏览器运行异常（{args.ProcessFailedKind}），可以点击刷新恢复。");
            };
            page.Initialized = true;
            return true;
        }
        catch (Exception error)
        {
            page.Failed = true;
            if (!page.Closed)
                SetStatus(page, $"浏览器启动失败，可以点击刷新重试。{error.Message}");
            return false;
        }
    }

    private async void OpenPopup(Page owner, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (savingExit || exitSaved || owner.Closed || closingShops.Contains(owner.Shop.Id) || !IsBrowserAddress(args.Uri))
            return;

        using var deferral = args.GetDeferral();
        var popup = CreatePage(owner.Shop, isHome: false, owner);
        if (await InitializePageAsync(popup) && !owner.Closed)
        {
            // Associate the popup with its opener while keeping it in the same shop environment.
            try
            {
                args.NewWindow = popup.Core;
                if (IsWebAddress(args.Uri, out var requested)) _ = RecoverBlankPopupAsync(popup, requested!);
                return;
            }
            catch (System.Runtime.InteropServices.COMException error)
            {
                SetStatus(owner, $"无法打开新页面。{error.Message}");
            }
        }
        RemovePage(popup);
    }

    private async Task RecoverBlankPopupAsync(Page page, Uri requested)
    {
        try
        {
            // WebView2 can occasionally accept a popup controller without starting the
            // requested navigation, notably after other popup controllers were disposed.
            // Wait beyond the deferral, and never interrupt a navigation or an existing document.
            await Task.Delay(2000, sessionLifetime.Token);
            if (page.Closed || HasClosed || savingExit || exitSaved || closingShops.Contains(page.Shop.Id)
                || page.LastWebAddress is not null || page.Core is not { Source: "about:blank" } core) return;
            core.Navigate(requested.AbsoluteUri);
        }
        catch (OperationCanceledException) when (sessionLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            if (!page.Closed && !HasClosed) SetStatus(page, $"新页面加载失败，可点击刷新重试。{error.Message}");
        }
    }

    private static bool IsBrowserAddress(string? address) => address == "about:blank" || IsWebAddress(address, out _);

    private static bool IsWebAddress(string? address, out Uri? uri) =>
        Uri.TryCreate(address, UriKind.Absolute, out uri) && uri.Scheme is "https" or "http";

    private static string DescribeLocation(Platform platform, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return "页面已打开";

        var signIn = platform.Id switch
        {
            "pdd" => uri.Host == "mms.pinduoduo.com" && uri.AbsolutePath.StartsWith("/login/", StringComparison.OrdinalIgnoreCase),
            "taobao" => uri.Host is "loginmyseller.taobao.com" or "login.taobao.com",
            "tmall" => uri.Host is "login.tmall.com" or "login.taobao.com" or "loginmyseller.taobao.com",
            "kuaishou" => uri.Host == "login.kwaixiaodian.com",
            "jd" => uri.Host == "passport.shop.jd.com",
            "douyin" => uri.Host == "fxg.jinritemai.com" && uri.AbsolutePath.StartsWith("/login/", StringComparison.OrdinalIgnoreCase),
            "1688" => uri.Host is "login.1688.com" or "login.taobao.com",
            _ => false
        };
        return signIn ? $"请在当前店铺的官方页面完成登录或验证 · {uri.Host}" : uri.Host;
    }

    private void GoBack(object sender, RoutedEventArgs e)
    {
        if (ActivePage is { Shop.Id: var id } && closingShops.Contains(id)) return;
        if (ActivePage is { Failed: false, Core: { CanGoBack: true } core })
            core.GoBack();
    }

    private void GoForward(object sender, RoutedEventArgs e)
    {
        if (ActivePage is { Shop.Id: var id } && closingShops.Contains(id)) return;
        if (ActivePage is { Failed: false, Core: { CanGoForward: true } core })
            core.GoForward();
    }

    private async void ReloadPage(object sender, RoutedEventArgs e)
    {
        if (ActivePage is { } page) await ReloadPageAsync(page);
    }

    private async Task ReloadPageAsync(Page page)
    {
        if (page.Closed || closingShops.Contains(page.Shop.Id)) return;
        if (page.Failed)
        {
            var address = page.LastWebAddress ?? page.Shop.Platform.Home;
            page.Failed = false;
            BrowserHost.Children.Remove(page.Browser);
            page.ResetBrowser();
            page.Browser.Visibility = page == ActivePage ? Visibility.Visible : Visibility.Hidden;
            BrowserHost.Children.Add(page.Browser);
            SetStatus(page, "正在恢复页面…");
            if (await InitializePageAsync(page))
                page.Core!.Navigate(address.AbsoluteUri);
        }
        else if (page.Core is { } core)
        {
            if (IsWebAddress(core.Source, out _))
                core.Reload();
            else
                core.Navigate((page.LastWebAddress ?? page.Shop.Platform.Home).AbsoluteUri);
        }
    }

    private void GoHome(object sender, RoutedEventArgs e)
    {
        if (ActivePage is { Failed: false, Core: { } core } page && !closingShops.Contains(page.Shop.Id))
            core.Navigate(page.Shop.Platform.Home.AbsoluteUri);
    }

    private async void CloseSelectedPage(object sender, RoutedEventArgs e)
    {
        if (ActivePage is { } page) await ClosePageAsync(page);
    }

    private async Task ClosePageAsync(Page page)
    {
        // Share the store-level lock with delete/close-all/exit to avoid disposing a browser during saving.
        if (page.Closed || savingExit || exitSaved || !closingShops.Add(page.Shop.Id)) return;
        var close = (page.Tab.Header as DockPanel)?.Children.OfType<Button>().FirstOrDefault();
        if (close is not null) close.IsEnabled = false;
        try
        {
            if (page.Initialized && page.Core is not null && !page.Failed)
                await sessions.SaveAsync(page.Browser);
            RemovePage(page);
        }
        catch (Exception error)
        {
            NoticeDialog.Show(this, $"保存店铺会话失败，请重试关闭。\n{error.Message}", "百川汇", warning: true);
        }
        finally
        {
            closingShops.Remove(page.Shop.Id);
            if (close is not null) close.IsEnabled = true;
        }
    }

    private void RemovePage(Page page)
    {
        if (page.Closed)
            return;
        var selected = ActivePage;
        var next = selected == page ? PageAfterClose(page) : selected;
        page.Closed = true;
        page.AvatarEpoch++;
        // Suppress WPF's temporary neighbor selection so it cannot overwrite another shop's recent page.
        reorderingPages = true;
        try
        {
            Pages.Items.Remove(page.Tab);
            foreach (var remaining in Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag))
                if (remaining.Opener == page) remaining.Opener = page.Opener;
            if (next is not null) SelectPage(next);
        }
        finally { reorderingPages = false; }
        BrowserContextMenu.Dismiss(page.Browser);
        BrowserHost.Children.Remove(page.Browser);
        page.Browser.Dispose();
        if (!Pages.Items.OfType<TabItem>().Any(tab => ((Page)tab.Tag).Shop.Id == page.Shop.Id))
            sessions.Release(page.Shop.Id);
        if (Pages.Items.Count == 0)
        {
            Pages.Visibility = Visibility.Collapsed;
            BrowserHost.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
        }
        UpdateActivePageVisibility();
        RefreshShopList();
        DisplayStatus();
    }

    private void SwitchPage(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == Pages && !reorderingPages) UpdateActivePageVisibility();
    }

    private void UpdateActivePageVisibility()
    {
        // Switching or moving tab headers must never detach the browser HWND from its parent.
        var active = ActivePage;
        if (active is not null) active.LastActivated = ++pageActivationSequence;
        foreach (var tab in Pages.Items.OfType<TabItem>())
        {
            var page = (Page)tab.Tag;
            tab.Visibility = page.Shop.Id == active?.Shop.Id ? Visibility.Visible : Visibility.Collapsed;
            page.Browser.Visibility = page == active ? Visibility.Visible : Visibility.Hidden;
        }
        UpdateShopWorkspace();
        DisplayStatus();
    }

    private void SetStatus(Page page, string status)
    {
        page.Status = status;
        if (page == ActivePage)
            DisplayStatus();
    }

    private void DisplayStatus()
    {
        UpdateShopWorkspace();
        var text = ActivePage is { } page ? $"{page.Shop.Name}  |  {page.Status}" : "";
        PageStatus.Text = text;
        PageStatus.ToolTip = text;
    }

    private bool exitSaved;
    private bool savingExit;
    private long browserCloseRequests;
    private bool checkingWindowClose;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (endingSystemSession)
        {
            // Windows must be allowed to finish logoff/shutdown synchronously. Periodic checkpoints
            // already protect open shops; their browser profiles also retain normal persistent state.
            base.OnClosing(e);
            return;
        }
        if (!exitSaved)
        {
            // WPF WebView2's built-in handler calls Window.Close before our tab-close handler.
            // Let the same event finish dispatching, then ignore that whole-window close request.
            e.Cancel = true;
            if (checkingWindowClose) return;
            checkingWindowClose = true;
            var requests = browserCloseRequests;
            try { await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); }
            finally { checkingWindowClose = false; }
            if (requests != browserCloseRequests) return;
        }
        if (trayIcon is not null && !exitRequested && !exitSaved)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (preparingUpdate && !exitSaved)
        {
            e.Cancel = true;
            exitRequested = false;
            updateWindow?.CancelOperation();
            return;
        }
        if (closingShops.Count != 0)
        {
            e.Cancel = true;
            exitRequested = false;
            if (!IsVisible) RestoreFromTray();
            NoticeDialog.Show(this, "正在保存店铺会话，请稍候再退出。", "百川汇");
            return;
        }
        if (!exitSaved)
        {
            e.Cancel = true;
            base.OnClosing(e);
            if (savingExit)
                return;
            savingExit = true;
            IsEnabled = false;
            try
            {
                await SaveExitStateAsync();
                exitSaved = true;
            }
            catch (Exception error)
            {
                exitRequested = false;
                if (!IsVisible) RestoreFromTray();
                NoticeDialog.Show(this, $"保存店铺会话失败，请重试退出。\n{error.Message}", "百川汇", warning: true);
            }
            finally
            {
                IsEnabled = true;
                savingExit = false;
            }
            if (exitSaved)
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!HasClosed)
                        Close();
                }));
            return;
        }
        base.OnClosing(e);
        if (pendingInstall is not null)
        {
            try
            {
                if (e.Cancel) { pendingInstall.Dispose(); exitSaved = false; }
                else { pendingInstall.Commit(); Updates.UpdateDiagnostics.Write("exit.committed"); }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Updates.UpdateFailure)
            {
                e.Cancel = true; exitSaved = false;
                pendingInstall.Dispose();
                NoticeDialog.Show(this, "无法完成升级交接，已停止退出。请重试或手动下载安装。", "百川汇 · 更新", warning: true);
            }
            if (e.Cancel) pendingInstall = null;
        }
        if (e.Cancel) { exitRequested = false; exitSaved = false; }
    }

    protected override void OnClosed(EventArgs e)
    {
        HasClosed = true;
        DisposeTray();
        ClearTabInsertion();
        sessionTimer.Stop();
        sessionLifetime.Cancel();
        avatarTimer.Stop();
        avatarLifetime.Cancel();
        avatarSync.Dispose();
        holdTimer.Stop();
        ClearDropMark();
        pendingInstall?.Dispose();
        if (Pages is not null)
            foreach (var tab in Pages.Items.OfType<TabItem>().ToArray())
                RemovePage((Page)tab.Tag);
        base.OnClosed(e);
    }
}
