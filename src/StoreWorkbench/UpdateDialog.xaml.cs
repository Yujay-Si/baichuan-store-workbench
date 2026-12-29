using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using StoreWorkbench.Updates;

namespace StoreWorkbench;

public partial class UpdateDialog : Window
{
    private readonly ReleaseUpdateClient client;
    private readonly Func<VerifiedInstaller, CancellationToken, Task<bool>> install;
    private readonly SemanticVersion current;
    private readonly string runtime;
    private readonly Func<string?>? eligibility;
    private CancellationTokenSource? operation;
    private bool closing;
    public bool IsBusy { get; private set; }
    public string State { get; private set; } = "idle";
    public UpdateRelease? Offer { get; private set; }

    public UpdateDialog(ReleaseUpdateClient client, Func<VerifiedInstaller, CancellationToken, Task<bool>> install,
        SemanticVersion? current = null, string? runtime = null, bool autoCheck = true, Func<string?>? eligibility = null)
    {
        this.client = client; this.install = install;
        this.current = current ?? SemanticVersion.Current;
        this.runtime = runtime ?? UpdatePlatform.CurrentRuntime;
        this.eligibility = eligibility;
        InitializeComponent();
        VersionLabel.Text = $"当前版本：{this.current}   ·   {this.runtime}";
        MaxHeight = Math.Max(380, SystemParameters.WorkArea.Height - 30);
        Width = Math.Min(680, SystemParameters.WorkArea.Width - 30);
        Closing += (_, _) => { closing = true; operation?.Cancel(); };
        if (autoCheck) Loaded += async (_, _) => await CheckForUpdatesAsync();
    }

    public async Task CheckForUpdatesAsync()
    {
        if (IsBusy) return;
        StartOperation("checking");
        Offer = null;
        DateLabel.Text = ""; ReleaseNotes.Text = "";
        StatusLabel.Text = "正在检查最新正式版本…";
        UpdateDiagnostics.Write("check.started");
        try
        {
            var release = await client.CheckAsync(runtime, operation!.Token);
            if (closing) return;
            if (release.Version.CompareTo(current) <= 0)
            {
                State = "current";
                StatusLabel.Text = $"当前版本 {current}，未发现更高的正式版本。";
                ReleaseNotes.Text = release.Version.CompareTo(current) == 0 ? "已是最新版。" : $"仓库最新正式版本为 {release.Version}，不会降级。";
                UpdateDiagnostics.Write("check.current");
            }
            else
            {
                if (release.UnavailableReason is null && eligibility?.Invoke() is { } reason)
                    release = release with { UnavailableReason = reason };
                Offer = release;
                State = release.UnavailableReason is null ? "available" : "unavailable";
                StatusLabel.Text = $"发现新版本 {release.Version}";
                VersionLabel.Text = $"当前版本：{current}   →   最新版本：{release.Version}   ·   {runtime}";
                DateLabel.Text = $"发布时间（本地时间）：{release.Published.ToLocalTime():yyyy-MM-dd HH:mm}";
                ReleaseNotes.Text = release.Notes + (release.UnavailableReason is null ? "" : "\n\n" + release.UnavailableReason);
                UpdateDiagnostics.Write(release.UnavailableReason is null ? "check.available" : "check.asset_unavailable");
            }
        }
        catch (OperationCanceledException) { ShowCancelled(); }
        catch (Exception error) { ShowFailure(error); }
        finally { EndOperation(); }
    }

    public async Task DownloadAndInstallAsync()
    {
        if (IsBusy || Offer is null || Offer.UnavailableReason is not null) return;
        StartOperation("downloading");
        StatusLabel.Text = "正在下载官方安装包…";
        DownloadBar.Visibility = Visibility.Visible;
        DownloadBar.Value = 0;
        UpdateDiagnostics.Write("download.started");
        try
        {
            var directory = UpdateHandoff.CreateWorkspace();
            var progress = new Progress<DownloadProgress>(value =>
            {
                if (closing) return;
                DownloadBar.Value = value.Percent;
                ProgressLabel.Text = $"{value.Percent:0.0}% · {value.Received / 1048576d:0.0} / {value.Total / 1048576d:0.0} MB";
            });
            var verified = await client.DownloadAsync(Offer, directory, progress, operation!.Token);
            if (closing) return;
            State = "preparing";
            StatusLabel.Text = "SHA256 校验通过，正在准备升级并保存店铺会话…";
            UpdateDiagnostics.Write("download.verified");
            if (await install(verified, operation.Token)) State = "installing";
            else throw new UpdateFailure("install.stopped", "升级未开始，当前程序保持打开。请重试。");
        }
        catch (OperationCanceledException) { ShowCancelled(); }
        catch (Exception error) { ShowFailure(error); }
        finally { EndOperation(); }
    }

    public void CancelOperation() => operation?.Cancel();

    private void StartOperation(string state)
    {
        operation?.Dispose(); operation = new CancellationTokenSource();
        IsBusy = true; State = state;
        RetryButton.IsEnabled = false; UpdateButton.IsEnabled = false;
        DeferButton.Content = "取消更新";
        ProgressLabel.Text = "";
    }

    private void EndOperation()
    {
        IsBusy = false;
        if (closing) return;
        RetryButton.IsEnabled = true;
        UpdateButton.IsEnabled = Offer?.UnavailableReason is null && Offer is not null && State is not "current";
        DeferButton.Content = "暂不更新";
    }

    private void ShowCancelled()
    {
        State = "cancelled";
        UpdateDiagnostics.Write("update.cancelled");
        if (!closing) StatusLabel.Text = "已取消更新，当前版本和店铺资料仍可使用。";
    }

    private void ShowFailure(Exception error)
    {
        State = "error";
        var (code, message) = error switch
        {
            UpdateFailure failure => (failure.Code, failure.Message),
            UnauthorizedAccessException => ("storage.permission", "没有写入更新临时目录或安装目录的权限，请检查文件夹权限或手动下载安装。"),
            IOException => ("storage.io", "更新文件无法读写，可能被占用或磁盘空间不足。请检查后重试。"),
            _ => ("update.failed", "更新操作未能完成，当前版本保持可用。请重试或前往 Release 页面手动下载。")
        };
        UpdateDiagnostics.Write(code);
        if (!closing) { StatusLabel.Text = message; ProgressLabel.Text = "可点击“重新检查”重试，或打开 GitHub Release 页面。"; }
    }

    private async void CheckAgain(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync();
    private async void InstallUpdate(object sender, RoutedEventArgs e) => await DownloadAndInstallAsync();
    private void Defer(object sender, RoutedEventArgs e) { if (IsBusy) CancelOperation(); else Close(); }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void DragHeader(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private void OpenManual(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo((Offer?.Page ?? ReleaseUpdateClient.ReleasesPage).AbsoluteUri) { UseShellExecute = true }); }
        catch { StatusLabel.Text = $"无法打开浏览器，请手动访问 {ReleaseUpdateClient.ReleasesPage}"; }
    }
}
