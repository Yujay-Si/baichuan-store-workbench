using System.IO;
using System.Text.Json;

namespace StoreWorkbench;

/// <summary>Window proportions are separate from shop identities, ordering and sessions.</summary>
public sealed class WindowLayoutSettings
{
    private sealed record Document(int Version, double SidebarShare);
    private readonly string file;
    private bool archiveInvalidFile;
    private bool readBlocked;

    public WindowLayoutSettings(string directory)
    {
        file = Path.Combine(directory, "window-layout.json");
        if (!File.Exists(file)) return;
        try { SidebarShare = Read(file); }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            archiveInvalidFile = true;
            LoadWarning = "窗口布局文件异常，已恢复默认比例。异常原件会在下次保存前备份。";
            try
            {
                if (File.Exists(file + ".bak"))
                {
                    SidebarShare = Read(file + ".bak");
                    LoadWarning = "窗口布局文件异常，已恢复上次备份的比例。异常原件会在下次保存前备份。";
                }
            }
            catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { LoadWarning = "窗口布局及备份无法恢复，已使用默认比例。异常原件会在下次保存前备份。"; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            readBlocked = true;
            LoadWarning = $"无法读取窗口布局，暂用默认比例。请检查文件权限后重新打开软件。\n{error.Message}";
        }
    }

    public double SidebarShare { get; private set; } = 0.22;
    public string? LoadWarning { get; }

    public void Save(double share)
    {
        if (!double.IsFinite(share) || share <= 0 || share >= 1)
            throw new ArgumentOutOfRangeException(nameof(share), "窗口布局比例必须介于 0 与 1 之间。");
        if (readBlocked)
            throw new IOException("原窗口布局无法读取，请检查 window-layout.json 的权限后重开软件。");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (archiveInvalidFile && File.Exists(file))
            File.Copy(file, file + ".invalid-" + Guid.NewGuid().ToString("N"));
        var pending = file + ".pending";
        using (var stream = File.Create(pending))
        {
            JsonSerializer.Serialize(stream, new Document(1, share));
            stream.Flush(flushToDisk: true);
        }
        // Publish atomically and retain the previous valid value for recovery.
        if (File.Exists(file)) File.Replace(pending, file, archiveInvalidFile ? null : file + ".bak");
        else File.Move(pending, file);
        SidebarShare = share;
        archiveInvalidFile = false;
    }

    private static double Read(string path)
    {
        var state = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
        if (state is null || state.Version != 1 || !double.IsFinite(state.SidebarShare)
            || state.SidebarShare <= 0 || state.SidebarShare >= 1)
            throw new InvalidDataException("窗口布局比例无效。");
        return state.SidebarShare;
    }
}
