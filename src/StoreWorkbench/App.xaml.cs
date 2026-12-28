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
            MainWindow = new MainWindow(new StoreRegistry(path), new ShopBrowserSessions(path));
            MainWindow.Show();
        }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException)
        {
            NoticeDialog.Show(null, $"无法读取店铺清单，请先备份并检查以下文件。\n{Path.Combine(path, "shops.json")}\n\n{error.Message}",
                "百川汇", warning: true);
            Shutdown(1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NoticeDialog.Show(null, $"无法打开百川汇。请检查是否已有窗口打开，以及店铺数据目录是否可访问。\n\n{error.Message}",
                "百川汇", warning: true);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        workspaceLock?.Dispose();
        base.OnExit(e);
    }
}
