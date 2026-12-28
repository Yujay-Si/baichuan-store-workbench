using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using StoreWorkbench;

internal static partial class Program
{
    // Explicit diagnostic mode only: no credential input or shop/thumbnail writes.
    private static async Task InspectLiveAvatarAsync(string directory, string? onlyPlatform = null)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StoreWorkbench");
        using var workspaceLock = File.Open(Path.Combine(root, "workspace.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var registry = new StoreRegistry(root);
        foreach (var platformId in new[] { "pdd", "taobao", "jd", "douyin", "weixin", "kuaishou" }.Where(id => onlyPlatform is null || id == onlyPlatform))
        {
        var shop = registry.Shops.FirstOrDefault(item => item.PlatformId == platformId);
        if (shop is null) continue;
        var sessions = new ShopBrowserSessions(root);
        using var view = new WebView2();
        var window = new Window { Title = "百川汇 · 头像结构检查", Width = 1250, Height = 820, Content = view };
        window.Show();
        try
        {
            await sessions.InitializeAsync(shop.Id, view);
            var cache = Path.Combine(directory, "validation-cache-" + platformId);
            Directory.CreateDirectory(cache);
            var shadow = new StoreRegistry(cache);
            var sample = shadow.Add("头像读取验证", shop.Platform);
            var mode = new AvatarSyncPolicy(shadow);
            using var avatarReader = new AvatarSynchronizer(shadow, mode);
            await avatarReader.AttachAsync(sample.Id, view.CoreWebView2);
            var loaded = new TaskCompletionSource();
            view.NavigationCompleted += (_, _) => loaded.TrySetResult();
            view.CoreWebView2.Navigate(shop.Platform.Home.AbsoluteUri);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(25));
            await Task.Delay(platformId == "jd" ? 15000 : 5000);
            var structure = await view.CoreWebView2.ExecuteScriptAsync("""
                (()=>({images:Array.from(document.querySelectorAll('img')).filter(e=>{let r=e.getBoundingClientRect();return r.width>=20&&r.top>=0&&r.top<330&&r.left<innerWidth}).slice(0,15).map(e=>{let r=e.getBoundingClientRect();let p=e.parentElement;let chain=[];for(let i=0;p&&i<4;i++,p=p.parentElement)chain.push(String(p.className||'').slice(0,160));let host='';try{host=new URL(e.currentSrc||e.src).host}catch(_){}return {classes:String(e.className||'').slice(0,160),parents:chain,host,width:Math.round(r.width),height:Math.round(r.height),left:Math.round(r.left),top:Math.round(r.top)}})}))()
                """);
            var backgrounds = await view.CoreWebView2.ExecuteScriptAsync("""
                (()=>Array.from(document.querySelectorAll('div,span')).filter(e=>{let r=e.getBoundingClientRect();return r.width>=20&&r.width<=180&&r.height>=20&&r.height<=180&&r.top>=0&&r.top<520}).slice(0,350).map(e=>{let r=e.getBoundingClientRect();let b=getComputedStyle(e).backgroundImage;if(!b||b==='none')return null;let chain=[];let p=e.parentElement;for(let i=0;p&&i<4;i++,p=p.parentElement)chain.push(String(p.className||'').slice(0,160));return {classes:String(e.className||'').slice(0,160),parents:chain,width:Math.round(r.width),height:Math.round(r.height),left:Math.round(r.left),top:Math.round(r.top),hasImage:b.startsWith('url(')}}).filter(Boolean))()
                """);
            using var scriptStream = typeof(MainWindow).Assembly.GetManifestResourceStream("StoreWorkbench.AvatarProbe.js")!;
            using var reader = new StreamReader(scriptStream);
            using var probe = JsonDocument.Parse(await view.CoreWebView2.ExecuteScriptAsync(reader.ReadToEnd().Replace("__BCH_PLATFORM__", JsonSerializer.Serialize(platformId))));
            var value = probe.RootElement;
            var location = new Uri(view.CoreWebView2.Source);
            AvatarSyncResult? imageValidation = null;
            if (value.TryGetProperty("reason", out var found) && found.GetString() == "found")
            {
                var source = view.CoreWebView2.Source;
                imageValidation = await avatarReader.SyncAsync(sample.Id, view.CoreWebView2, () => view.CoreWebView2.Source == source, true, CancellationToken.None);
            }
            var output = new
            {
                Platform = shop.PlatformId, Origin = location.GetLeftPart(UriPartial.Authority), LoginPage = AvatarSourcePolicy.IsSignIn(location), MerchantPage = AvatarSourcePolicy.PageAllowed(shop.PlatformId, location),
                Reason = value.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
                CanvasReadable = value.TryGetProperty("png", out var png) && png.ValueKind == JsonValueKind.String,
                ImageValidation = imageValidation,
                Structure = JsonSerializer.Deserialize<JsonElement>(structure), Backgrounds = JsonSerializer.Deserialize<JsonElement>(backgrounds)
            };
            var json = JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(directory, platformId + "-avatar-structure.json"), json);
            Console.WriteLine(json);
            await sessions.SaveAsync(view);
        }
        finally { view.Dispose(); window.Close(); }
        }
    }
}
