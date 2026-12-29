using System.Windows.Controls;
using System.Windows.Threading;

namespace StoreWorkbench;

public partial class MainWindow
{
    private readonly DispatcherTimer sessionTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HashSet<Guid> checkpointing = [];
    private readonly CancellationTokenSource sessionLifetime = new();
    private bool checkpointTick;

    private void InitializeSessionPersistence()
    {
        sessionTimer.Tick += async (_, _) =>
        {
            if (checkpointTick) return;
            checkpointTick = true;
            try
            {
                // Background token refreshes do not necessarily navigate. Save once per shop, including hidden tabs.
                var pages = Pages.Items.OfType<TabItem>().Select(tab => (Page)tab.Tag)
                    .Where(page => page.Initialized && !page.Closed && !page.Failed && page.Core is not null)
                    .GroupBy(page => page.Shop.Id).Select(group => group.First()).ToArray();
                foreach (var page in pages) await CheckpointSessionAsync(page);
            }
            finally { checkpointTick = false; }
        };
        sessionTimer.Start();
    }

    private async Task CheckpointSessionAsync(Page page)
    {
        if (sessionLifetime.IsCancellationRequested || savingExit || exitSaved || !page.Initialized || page.Closed || page.Failed
            || page.Core is null || closingShops.Contains(page.Shop.Id) || !checkpointing.Add(page.Shop.Id)) return;
        var core = page.Core;
        try
        {
            // The cookie store serializes checkpoints with explicit close/exit saves for this profile.
            await sessions.SaveAsync(page.Browser);
        }
        catch (Exception error)
        {
            SessionCookieStore.Record(core, "checkpoint-failed", error: error);
            if (!page.Closed && !savingExit && !exitSaved)
                SetStatus(page, "自动保存会话失败，请检查本地数据目录空间和权限；关闭页面时会重试保存。");
        }
        finally { checkpointing.Remove(page.Shop.Id); }
    }

    private void ScheduleSessionCheckpoint(Page page)
    {
        var epoch = page.AvatarEpoch;
        _ = Delayed();
        async Task Delayed()
        {
            try
            {
                // Allow login redirects and immediate post-login scripts to settle before taking the snapshot.
                await Task.Delay(TimeSpan.FromSeconds(2), sessionLifetime.Token);
                if (page.AvatarEpoch == epoch) await CheckpointSessionAsync(page);
            }
            catch (OperationCanceledException) when (sessionLifetime.IsCancellationRequested) { }
        }
    }
}
