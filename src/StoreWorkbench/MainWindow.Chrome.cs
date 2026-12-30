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
    private void ExitWorkbench(object sender, RoutedEventArgs e) => RequestExit();

    private void ShowUsage(object sender, RoutedEventArgs e) =>
        NoticeDialog.Show(this, "百川汇是一款多平台、多店铺管理工具，将各店铺的官方后台集中在一个窗口中，方便切换和日常操作。\n\n" +
            "不同店铺使用独立的登录会话，便于同时管理多个店铺。",
            "百川汇 · 使用说明", warning: false);

    private void ShowAbout(object sender, RoutedEventArgs e) =>
        NoticeDialog.Show(this, $"百川汇\n版本 {Updates.SemanticVersion.Current}\n\n" +
            "支持多平台店铺管理与独立浏览器会话。\n当前界面语言为简体中文。",
            "关于百川汇", warning: false);
}
