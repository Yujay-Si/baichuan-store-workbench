using System.IO;
using System.Windows;
using StoreWorkbench.Updates;

namespace StoreWorkbench;

public partial class MainWindow
{
    private UpdateDialog? updateWindow;
    private PreparedInstall? pendingInstall;
    private bool preparingUpdate;
    internal bool HasClosed { get; private set; }

    private void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (updateWindow is { IsLoaded: true }) { updateWindow.Activate(); return; }
        try
        {
            var http = ReleaseUpdateClient.CreateHttpClient();
            updateWindow = new UpdateDialog(new ReleaseUpdateClient(http), (installer, token) => BeginUpdateAsync(installer, new UpdateHandoff(), token), eligibility: () =>
            {
                try { InstallTarget.Detect(); return null; }
                catch (UpdateFailure failure) { return failure.Message; }
            }) { Owner = this };
            updateWindow.Closed += (_, _) => http.Dispose();
            // Modeless: downloading must not disable the store workbench.
            updateWindow.Show();
        }
        catch (Exception error) when (error is UpdateFailure or FormatException)
        { NoticeDialog.Show(this, error.Message + "\n可访问 https://github.com/Yujay-Si/baichuan-store-workbench/releases 手动下载。", "百川汇 · 检查更新", warning: true); }
    }

    public async Task<bool> BeginUpdateAsync(VerifiedInstaller installer, IUpdateHandoff handoff, CancellationToken cancellation)
    {
        if (preparingUpdate || savingExit || exitSaved || closingShops.Count != 0)
            throw new UpdateFailure("update.busy", "正在保存或关闭店铺页面，请稍候再检查更新。");
        preparingUpdate = true;
        PreparedInstall? prepared = null;
        try
        {
            prepared = await handoff.PrepareAsync(installer, handoff.GetTarget(), cancellation);
            UpdateDiagnostics.Write("handoff.ready");
            IsEnabled = false;
            savingExit = true;
            try { await SaveExitStateAsync(); UpdateDiagnostics.Write("session.saved"); }
            catch
            {
                UpdateDiagnostics.Write("session.save_failed");
                throw new UpdateFailure("session.save_failed", "无法保存店铺会话或本地配置。请检查资料文件夹权限、占用及 WebView2 状态。已停止升级，当前程序仍可使用。");
            }
            cancellation.ThrowIfCancellationRequested();
            pendingInstall = prepared;
            exitSaved = true;
            Close();
            if (!HasClosed)
            {
                pendingInstall = null; exitSaved = false;
                throw new UpdateFailure("exit.cancelled", "程序退出被取消，升级未开始。当前程序仍可使用。");
            }
            prepared = null; // ownership transferred to the accepted closing path
            return true;
        }
        finally
        {
            prepared?.Dispose();
            if (!HasClosed) IsEnabled = true;
            savingExit = false;
            preparingUpdate = false;
        }
    }

    private async Task SaveExitStateAsync()
    {
        var pages = Pages.Items.OfType<System.Windows.Controls.TabItem>().Select(tab => (Page)tab.Tag)
            .Where(page => page.Initialized && !page.Failed && page.Core is not null)
            .GroupBy(page => page.Shop.Id).Select(group => group.First()).ToArray();
        foreach (var page in pages) await sessions.SaveAsync(page.Browser);
        // Existing metadata edits are synchronous. Persist the current pane setting with
        // exceptions propagated: a configuration write failure must stop an upgrade.
        if (sidebarVisible && SidebarColumn.ActualWidth > 0 && WorkspaceColumn.ActualWidth > 0)
        {
            var left = SidebarColumn.Width; var right = WorkspaceColumn.Width;
            var share = left.IsStar && right.IsStar ? left.Value / (left.Value + right.Value)
                : SidebarColumn.ActualWidth / (SidebarColumn.ActualWidth + WorkspaceColumn.ActualWidth);
            if (Math.Abs(share - windowLayout.SidebarShare) > 0.00001) windowLayout.Save(share);
        }
    }
}
