using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace StoreWorkbench;

public partial class MainWindow
{
    private bool sidebarVisible = true;
    private GridLength sidebarExpandedWidth = new(22, GridUnitType.Star);
    private WindowLayoutSettings windowLayout = null!;

    private void InitializeChrome()
    {
        windowLayout = new WindowLayoutSettings(registry.DataDirectory);
        SidebarColumn.Width = sidebarExpandedWidth = new GridLength(windowLayout.SidebarShare, GridUnitType.Star);
        WorkspaceColumn.Width = new GridLength(1 - windowLayout.SidebarShare, GridUnitType.Star);
        SidebarSplitter.DragCompleted += (_, _) => SavePaneLayout();
        SidebarSplitter.KeyUp += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right)
                SavePaneLayout();
        };
        if (windowLayout.LoadWarning is { } warning)
            Loaded += (_, _) => NoticeDialog.Show(this, warning, "百川汇 · 窗口布局", warning: true);
        MainMenu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler(UpdateMenuAvailability));
        StateChanged += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
            MaximizeButton.ToolTip = maximized ? "还原窗口" : "最大化";
            AutomationProperties.SetName(MaximizeButton, (string)MaximizeButton.ToolTip);
        };
    }

    private void SavePaneLayout()
    {
        UpdateLayout();
        // A collapsed sidebar must never overwrite the remembered expanded width with zero.
        if (!sidebarVisible || SidebarColumn.ActualWidth <= 0 || WorkspaceColumn.ActualWidth <= 0) return;
        try
        {
            windowLayout.Save(SidebarColumn.ActualWidth / (SidebarColumn.ActualWidth + WorkspaceColumn.ActualWidth));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NoticeDialog.Show(this, $"无法保存区域宽度，本次调整仍然有效。请检查本地数据目录权限。\n{error.Message}",
                "百川汇 · 窗口布局", warning: true);
        }
    }

    private void UpdateMenuAvailability(object sender, RoutedEventArgs e)
    {
        foreach (var group in MainMenu.Items.OfType<MenuItem>())
        foreach (var item in group.Items.OfType<MenuItem>())
            item.IsEnabled = (item.Tag as string) switch
            {
                "selection" => ShopList.SelectedItem is Shop,
                "page" => ActivePage is not null,
                "back" => ActivePage is { Failed: false, Core: { CanGoBack: true } },
                "forward" => ActivePage is { Failed: false, Core: { CanGoForward: true } },
                _ => true
            };
    }

    private void ToggleSidebar(object sender, RoutedEventArgs e) => SetSidebarVisible(!sidebarVisible);

    private void SetSidebarVisible(bool visible)
    {
        // Both panes keep star widths so narrowing the window respects their minimum sizes.
        // Save the user's proportion before collapsing; repeated search must not reset it.
        if (sidebarVisible && !visible)
            sidebarExpandedWidth = SidebarColumn.Width;
        if (sidebarVisible != visible)
            SidebarColumn.Width = visible ? sidebarExpandedWidth : new GridLength(0);
        sidebarVisible = visible;
        StoreSidebar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.MinWidth = visible ? 234 : 0;
        SidebarSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SidebarDividerColumn.Width = new GridLength(visible ? 8 : 0);
        SidebarMenu.IsChecked = visible;
        SidebarButton.ToolTip = visible ? "收起店铺列表" : "显示店铺列表";
        AutomationProperties.SetName(SidebarButton, (string)SidebarButton.ToolTip);
    }

    private void FocusSearch(object sender, RoutedEventArgs e)
    {
        SetSidebarVisible(true);
        StoreSearch.Focus();
        StoreSearch.SelectAll();
    }

    private void SetSelectedAvatar(object sender, RoutedEventArgs e)
    {
        if (ShopList.SelectedItem is Shop shop)
            SetShopAvatar(new MenuItem { DataContext = shop }, e);
    }

    private void OpenDataFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoreWorkbench"))
            { UseShellExecute = true });
        }
        catch (Exception error)
        {
            NoticeDialog.Show(this, $"无法打开本地数据文件夹。\n{error.Message}", "百川汇", warning: true);
        }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
    private void ExitWorkbench(object sender, RoutedEventArgs e) => Close();

    private void ShowUsage(object sender, RoutedEventArgs e) =>
        NoticeDialog.Show(this, "添加店铺后，在官方页面完成登录或验证。同平台不同店铺请分别添加。\n\n" +
            "新增店铺默认自动同步平台已有头像：完成登录并进入商家后台后识别、缓存，未登录或未识别时保留占位头像。手动设置或恢复默认头像会暂停自动同步，可右键重新启用或立即同步。\n\n" +
            "单击左侧店铺即可打开或切换到对应店铺后台，顶部标签用于切换页面。搜索可以按店名或平台筛选。\n\n" +
            "按住顶部标签文字拖动，可调整已打开页面的前后顺序；根据插入位置提示松开，按 Esc 可取消。排序保留原网页，标签右侧 × 仍用于关闭。\n\n" +
            "右键店铺可打开或切换后台、刷新或返回首页、重命名、设置或恢复头像、复制名称、编辑备注和标记、移动到组内顶部或底部，或关闭该店铺的全部页面。\n\n" +
            "删除店铺会先确认并保存会话，再移入“最近删除”。从“文件 → 最近删除”或列表右键入口可恢复，保留原店铺 ID 和浏览器资料。\n\n" +
            "店铺卡片按住鼠标左键约 0.35 秒后移动，即可拖动排序；看到落点提示后松开，按 Esc 可取消。\n\n" +
            "右键店铺列表可新建分组；右键店铺选择“移至分组”，或直接拖到分组标题上归组。单击分组标题可折叠或展开。\n\n" +
            "右键分组标题可重命名或移除分组，移除时店铺回到“未分组”。顺序和分组会本地保存。\n\n" +
            "左右拖动列表与后台之间的分隔线，可调整两侧区域大小，松开后自动保存，下次启动恢复上次比例。点击左上角按钮可收起列表，再展开时保留调整的比例；通过“编辑 → 搜索店铺”可重新展开并搜索。\n\n" +
            "通过“视图”菜单后退、前进、刷新或关闭当前页面。\n\n" +
            "拖动顶部空白区域可移动窗口，双击可最大化或还原。退出时会保存店铺会话，登录有效期由平台决定。",
            "百川汇 · 使用说明", warning: false);

    private void ShowAbout(object sender, RoutedEventArgs e) =>
        NoticeDialog.Show(this, $"百川汇\n版本 {Updates.SemanticVersion.Current}\n\n" +
            "支持多平台店铺管理与独立浏览器会话。\n当前界面语言为简体中文。",
            "关于百川汇", warning: false);
}
