using System.Windows;
using System.Windows.Interop;

namespace StoreWorkbench;

public partial class MainWindow
{
    private NativeTrayIcon? trayIcon;
    private TrayActivation? trayActivation;
    private bool exitRequested, endingSystemSession;
    private WindowState lastVisibleState = WindowState.Normal;

    internal void EnableTrayLifetime(Guid? testIdentity = null)
    {
        if (trayIcon is not null) return;
        try
        {
            trayIcon = new NativeTrayIcon(this, RestoreFromTray, RequestExit, ShowTrayFailure, testIdentity);
            trayActivation = new TrayActivation(Dispatcher, RestoreFromTray,
                testIdentity is { } id ? TrayActivation.DefaultName + "." + id.ToString("N") : null);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(TraySessionMessage);
            StateChanged += (_, _) =>
            {
                if (WindowState != WindowState.Minimized) lastVisibleState = WindowState;
            };
            CloseWindowButton.ToolTip = "收起到系统托盘";
            System.Windows.Automation.AutomationProperties.SetName(CloseWindowButton, "收起到系统托盘");
        }
        catch
        {
            trayActivation?.Dispose(); trayActivation = null;
            trayIcon?.Dispose(); trayIcon = null;
            throw;
        }
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void RestoreFromTray()
    {
        if (HasClosed) return;
        trayIcon?.CloseMenu();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = lastVisibleState;
        Activate();
        foreach (Window owned in OwnedWindows)
            if (owned.IsVisible) owned.Activate();
    }

    internal void RequestExit()
    {
        if (HasClosed || savingExit || checkingWindowClose) return;
        exitRequested = true;
        Close();
    }

    private void ShowTrayFailure(Exception error)
    {
        if (trayIcon is { IsRegistered: false })
        {
            // Never allow a window to be hidden once Windows has lost its only tray entry.
            DisposeTray();
            CloseWindowButton.ToolTip = "关闭窗口";
            System.Windows.Automation.AutomationProperties.SetName(CloseWindowButton, "关闭窗口");
        }
        RestoreFromTray();
        NoticeDialog.Show(this, error.Message, "百川汇 · 系统托盘", warning: true);
    }

    internal void PrepareForSystemExit() => endingSystemSession = true;
    internal void CancelSystemExit() => endingSystemSession = false;

    private IntPtr TraySessionMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Another application can cancel logoff after our SessionEnding event.
        if (message == 0x16 && wParam == IntPtr.Zero) endingSystemSession = false;
        return IntPtr.Zero;
    }

    private void DisposeTray()
    {
        trayActivation?.Dispose(); trayActivation = null;
        trayIcon?.Dispose(); trayIcon = null;
    }
}
