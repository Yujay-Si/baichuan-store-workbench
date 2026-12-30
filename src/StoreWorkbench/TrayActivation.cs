using System.Security.Principal;
using System.Windows.Threading;

namespace StoreWorkbench;

// The existing workspace lock remains authoritative. This signal only brings its owner's UI forward.
internal sealed class TrayActivation : IDisposable
{
    internal static string DefaultName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return @"Local\BaichuanStoreWorkbench.Activate." + identity.User!.Value;
        }
    }
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle registration;
    private volatile bool disposed;

    internal TrayActivation(Dispatcher dispatcher, Action restore, string? name = null)
    {
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, name ?? DefaultName);
        registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            if (!disposed && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(() => { if (!disposed) restore(); }));
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    internal static bool TryActivate(string? name = null)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name ?? DefaultName, out var existing)) return false;
            using (existing) return existing.Set();
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        registration.Unregister(null);
        signal.Dispose();
    }
}
