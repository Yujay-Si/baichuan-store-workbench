using System.IO;
using System.Windows;

namespace StoreWorkbench;

public partial class App : Application
{
    private FileStream? workspaceLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "StoreWorkbench");
        try
        {
            Directory.CreateDirectory(path);
            workspaceLock = File.Open(Path.Combine(path, "workspace.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var window = new MainWindow(new StoreRegistry(path), new ShopBrowserSessions(path));
            MainWindow = window;
            window.Show();
            try { window.EnableTrayLifetime(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                NoticeDialog.Show(window, "系统托盘暂不可用，当前仍可正常使用。关闭窗口将直接退出。\n" + error.Message,
                    "百川汇 · 系统托盘", warning: true);
            }
        }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException)
        {
            NoticeDialog.Show(null, $"无法读取店铺清单，请先备份并检查以下文件。\n{Path.Combine(path, "shops.json")}\n\n{error.Message}",
                "百川汇", warning: true);
            Shutdown(1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (workspaceLock is null && TrayActivation.TryActivate()) { Shutdown(); return; }
            NoticeDialog.Show(null, $"无法打开百川汇。请检查是否已有窗口打开，以及店铺数据目录是否可访问。\n\n{error.Message}",
                "百川汇", warning: true);
            Shutdown(1);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow window) window.PrepareForSystemExit();
        base.OnSessionEnding(e);
        if (e.Cancel && MainWindow is MainWindow cancelled) cancelled.CancelSystemExit();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        workspaceLock?.Dispose();
        base.OnExit(e);
    }
}
