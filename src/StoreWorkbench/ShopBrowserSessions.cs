using System.IO;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace StoreWorkbench;

public sealed class ShopBrowserSessions(string dataDirectory)
{
    private readonly Dictionary<Guid, Task<CoreWebView2Environment>> environments = [];
    private readonly HashSet<Guid> restored = [];

    public Task SaveAsync(WebView2 view) => SessionCookieStore.SaveAsync(view.CoreWebView2);

    public void Release(Guid shopId)
    {
        restored.Remove(shopId);
        environments.Remove(shopId);
    }

    public async Task InitializeAsync(Guid shopId, WebView2 view)
    {
        var profile = Path.GetFullPath(Path.Combine(dataDirectory, "Profiles", shopId.ToString("N")));
        if (!environments.TryGetValue(shopId, out var pending))
        {
            // The stable shop ID keeps the same browser data after a rename or restart.
            pending = CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            environments.Add(shopId, pending);
        }

        CoreWebView2Environment environment;
        try
        {
            environment = await pending;
            // A WebView2 environment or policy override must never redirect several shops to one profile.
            if (!string.Equals(Path.TrimEndingDirectorySeparator(environment.UserDataFolder), profile,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WebView2 的用户数据目录被系统设置覆盖，无法保证店铺会话隔离。");
        }
        catch
        {
            if (environments.TryGetValue(shopId, out var current) && current == pending)
                environments.Remove(shopId);
            throw;
        }

        await view.EnsureCoreWebView2Async(environment);
        var core = view.CoreWebView2;
        if (!restored.Contains(shopId))
        {
            SessionCookieStore.Restore(core);
            restored.Add(shopId);
        }
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
    }
}
