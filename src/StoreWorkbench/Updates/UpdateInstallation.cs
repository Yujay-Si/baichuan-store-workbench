using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace StoreWorkbench.Updates;

public sealed record InstallTarget(string Directory, string UninstallCommand)
{
    public const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1CA8E5-0D58-48A1-A129-6AA866167C74}_is1";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string path, StringBuilder result, int count);

    public static string Normalize(string directory)
    {
        var result = new StringBuilder(32768);
        if (GetLongPathName(Path.GetFullPath(directory), result, result.Capacity) == 0)
            throw new UpdateFailure("install.path", "无法访问当前安装位置，请检查磁盘连接及文件夹权限。");
        return Path.TrimEndingDirectorySeparator(result.ToString());
    }

    public static InstallTarget Detect(string? runningDirectory = null, string registryPath = RegistryPath)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = hive.OpenSubKey(registryPath);
        if (key is null)
            throw new UpdateFailure("install.portable", "当前程序未登记为安装版。为避免另装一份，暂不自动升级；请前往 Release 页面手动下载安装。店铺资料仍会保留。");
        var directory = key.GetValue("Inno Setup: App Path") as string ?? key.GetValue("InstallLocation") as string;
        var uninstall = key.GetValue("UninstallString") as string;
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(uninstall))
            throw new UpdateFailure("install.registry", "现有安装登记不完整，请使用官方安装包修复安装后重试。");
        directory = Normalize(directory);
        if (!directory.Equals(Normalize(runningDirectory ?? AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
            throw new UpdateFailure("install.mismatch", "当前运行位置与已登记的安装目录不一致，已停止自动更新。请从原快捷方式启动安装版。");
        var match = Regex.Match(uninstall, "^(?:\"([^\"]+\\.exe)\"|(.+?\\.exe)(?:\\s|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var uninstaller = match.Success ? match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value : "";
        if (!File.Exists(uninstaller) || !Normalize(Path.GetDirectoryName(uninstaller)!).Equals(directory, StringComparison.OrdinalIgnoreCase))
            throw new UpdateFailure("install.uninstaller", "原卸载程序缺失或不在当前安装目录，已停止自动更新。");
        return new(directory, uninstall);
    }
}

public static class UpdateDiagnostics
{
    internal static string? DirectoryOverride { get; set; }
    public static void Write(string code)
    {
        // Only fixed event identifiers are accepted. Never log exceptions, HTTP headers,
        // cookie values, shop names, profile paths or signed CDN query strings.
        if (!Regex.IsMatch(code, "^[a-z][a-z0-9_.]{1,80}$", RegexOptions.CultureInvariant)) return;
        try
        {
            var directory = DirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoreWorkbench", "Logs");
            System.IO.Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, "updates.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024) File.Move(file, file + ".previous", true);
            File.AppendAllText(file, $"{DateTimeOffset.UtcNow:O} {code}\n", Encoding.UTF8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Debug.WriteLine("update.log_unavailable"); }
    }
}

public sealed class PreparedInstall(string directory, Process host) : IDisposable
{
    private bool committed;
    public string JobDirectory => directory;
    internal int HostProcessId => host.Id;
    public void Commit()
    {
        if (host.HasExited) throw new UpdateFailure("host.exited", "升级辅助进程已退出，已停止升级。请重试。");
        var pending = Path.Combine(directory, "go.pending");
        File.WriteAllText(pending, "saved-and-closing", new UTF8Encoding(false));
        File.Move(pending, Path.Combine(directory, "go"));
        committed = true;
    }
    public void Dispose()
    {
        try
        {
            if (!committed) File.WriteAllText(Path.Combine(directory, "cancel"), "cancelled", new UTF8Encoding(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // No atomic 'go' marker exists for an uncommitted job; even without the
            // cancellation marker the helper cannot install on a later normal exit.
            UpdateDiagnostics.Write("host.cancel_signal_failed");
        }
        finally { host.Dispose(); }
    }
}

public interface IUpdateHandoff
{
    InstallTarget GetTarget();
    Task<PreparedInstall> PrepareAsync(VerifiedInstaller installer, InstallTarget target, CancellationToken cancellation);
}

public sealed class UpdateHandoff : IUpdateHandoff
{
    private readonly Func<InstallTarget> locate;
    private readonly string? scriptOverride;
    public UpdateHandoff() : this(() => InstallTarget.Detect(), null) { }
    internal UpdateHandoff(Func<InstallTarget> locate, string? scriptOverride)
    { this.locate = locate; this.scriptOverride = scriptOverride; }
    public InstallTarget GetTarget() => locate();

    public static string CreateWorkspace(string? parent = null)
    {
        var directory = Path.Combine(parent ?? Path.Combine(Path.GetTempPath(), "BaichuanStoreWorkbench", "Updates"), Guid.NewGuid().ToString("N"));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(directory).Create(security);
        return directory;
    }

    public static async Task VerifyFileAsync(VerifiedInstaller installer, CancellationToken cancellation)
    {
        ReleaseUpdateClient.ValidateAssetUri(installer.Release.Installer!.Url, installer.Release.Tag, Path.GetFileName(installer.File));
        if (!File.Exists(installer.File)) throw new UpdateFailure("installer.missing", "校验过的安装包已被移除，请重新下载。");
        await using var input = new FileStream(installer.File, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation));
        if (!hash.Equals(installer.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateFailure("checksum.changed", "安装包在下载后发生变化，已停止更新，请重新下载。");
        var packageVersion = FileVersionInfo.GetVersionInfo(installer.File).ProductVersion?.Trim();
        if (packageVersion is null || SemanticVersion.Parse(packageVersion).Value != installer.Release.Version.Value)
            throw new UpdateFailure("installer.version", "安装程序内版本与 Release 版本不一致，已停止更新。");
        if (installer.Release.Version.CompareTo(SemanticVersion.Current) <= 0)
            throw new UpdateFailure("version.downgrade", "目标版本不高于当前程序版本，不允许降级或重复更新。");
    }

    public async Task<PreparedInstall> PrepareAsync(VerifiedInstaller installer, InstallTarget target, CancellationToken cancellation)
    {
        await VerifyFileAsync(installer, cancellation);
        var current = GetTarget();
        if (current != target) throw new UpdateFailure("install.changed", "安装登记发生变化，请重新检查更新。");
        var directory = Path.GetDirectoryName(installer.File)!;
        var script = Path.Combine(directory, "UpdateHost.ps1");
        if (scriptOverride is not null)
            await File.WriteAllTextAsync(script, scriptOverride, new UTF8Encoding(true), cancellation);
        else
            await using (var resource = typeof(UpdateHandoff).Assembly.GetManifestResourceStream("StoreWorkbench.Updates.UpdateHost.ps1")!)
            using (var reader = new StreamReader(resource, Encoding.UTF8))
                await File.WriteAllTextAsync(script, await reader.ReadToEndAsync(cancellation), new UTF8Encoding(true), cancellation);
        using var parent = Process.GetCurrentProcess();
        var job = new
        {
            Schema = 1, ParentProcessId = parent.Id, ParentStartTicks = parent.StartTime.ToUniversalTime().Ticks,
            InstallDirectory = target.Directory, OriginalUninstallCommand = target.UninstallCommand,
            Installer = installer.File, installer.Sha256, AssetUrl = installer.Release.Installer!.Url.AbsoluteUri,
            Tag = installer.Release.Tag, Version = installer.Release.Version.Value, PreviousVersion = SemanticVersion.Current.Value
        };
        var jobFile = Path.Combine(directory, "job.json");
        await File.WriteAllTextAsync(jobFile, JsonSerializer.Serialize(job), new UTF8Encoding(false), cancellation);
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script, "-JobFile", jobFile })
            start.ArgumentList.Add(arg);
        var host = Process.Start(start) ?? throw new UpdateFailure("host.start", "无法启动升级辅助进程。请检查系统策略或手动下载安装包。");
        var prepared = new PreparedInstall(directory, host);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!File.Exists(Path.Combine(directory, "ready")))
            {
                cancellation.ThrowIfCancellationRequested();
                if (host.HasExited || File.Exists(Path.Combine(directory, "result.json")))
                    throw new UpdateFailure("host.prepare", "升级辅助程序未通过准备检查，请查看更新状态日志或手动下载。当前程序保持打开。");
                if (DateTime.UtcNow > deadline) throw new UpdateFailure("host.timeout", "升级辅助程序启动超时，当前程序保持打开，请重试。");
                await Task.Delay(100, cancellation);
            }
            return prepared;
        }
        catch { prepared.Dispose(); throw; }
    }
}
