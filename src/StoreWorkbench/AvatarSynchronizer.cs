using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace StoreWorkbench;

public sealed record AvatarSyncResult(bool Updated, string Status, string? ErrorKind = null);

public sealed class AvatarSynchronizer : IDisposable
{
    private sealed class State { public bool Busy; public DateTimeOffset RetryAt; public DateTimeOffset ImageAt; public string? Url; }
    private sealed record Probe(string Reason, string? Url, string? Png);
    private static readonly string Script = ReadScript();
    private readonly StoreRegistry registry;
    private readonly AvatarSyncPolicy settings;
    private readonly Dictionary<Guid, State> states = [];
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(7) };
    private readonly SemaphoreSlim downloads = new(2);
    private readonly Uri? testOrigin;
    private readonly Dictionary<Guid, string> status = [];
    private sealed class Responses(Guid owner) { public Guid Owner { get; } = owner; public Dictionary<string, (string RequestId, string Mime)> Images { get; } = []; }
    private readonly ConditionalWeakTable<CoreWebView2, Responses> loadedImages = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public AvatarSynchronizer(StoreRegistry registry, AvatarSyncPolicy settings, Uri? testOrigin = null)
    {
        if (testOrigin is not null && (!testOrigin.IsLoopback || testOrigin.Scheme != "http")) throw new ArgumentException("仅接受本地测试源。");
        this.registry = registry; this.settings = settings; this.testOrigin = testOrigin;
    }
    public string Status(Guid id) => status.GetValueOrDefault(id) ?? "登录商家后台后自动同步";
    public async Task AttachAsync(Guid id, CoreWebView2 core)
    {
        if (loadedImages.TryGetValue(core, out _)) return;
        var platform = registry.RequireShop(id).PlatformId;
        var cache = new Responses(id); loadedImages.Add(core, cache);
        core.NavigationStarting += (_, _) => cache.Images.Clear();
        core.GetDevToolsProtocolEventReceiver("Network.responseReceived").DevToolsProtocolEventReceived += (_, args) =>
        {
            try
            {
                using var payload = JsonDocument.Parse(args.ParameterObjectAsJson);
                var data = payload.RootElement;
                if (data.GetProperty("type").GetString() != "Image") return;
                var response = data.GetProperty("response");
                if (!Uri.TryCreate(response.GetProperty("url").GetString(), UriKind.Absolute, out var uri) || !ImageAllowed(platform, uri)) return;
                var mime = response.GetProperty("mimeType").GetString() ?? "";
                if (cache.Images.Count < 128 || cache.Images.ContainsKey(uri.AbsoluteUri))
                    cache.Images[uri.AbsoluteUri] = (data.GetProperty("requestId").GetString()!, mime);
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
            { status[id] = "图片响应暂不可用，稍后重新识别头像"; }
        };
        // Internal CDP only: no remote-debugging port. Bound Chromium's response buffer.
        try { await core.CallDevToolsProtocolMethodAsync("Network.enable", "{\"maxTotalBufferSize\":16777216,\"maxResourceBufferSize\":2097152}").WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { status[id] = "浏览器图片缓存暂不可用，将使用通用头像读取方式"; }
    }
    private bool PageAllowed(string platform, Uri uri) => !AvatarSourcePolicy.IsSignIn(uri) && (AvatarSourcePolicy.PageAllowed(platform, uri) || SameTestOrigin(uri));
    private bool SameTestOrigin(Uri uri) => testOrigin is not null && uri.GetLeftPart(UriPartial.Authority) == testOrigin.GetLeftPart(UriPartial.Authority);
    private bool ImageAllowed(string platform, Uri uri) => AvatarSourcePolicy.ImageAllowed(platform, uri) || SameTestOrigin(uri);

    public async Task<AvatarSyncResult> SyncAsync(Guid id, CoreWebView2 core, Func<bool> current, bool force, CancellationToken token)
    {
        if (!states.TryGetValue(id, out var state)) states[id] = state = new State();
        if (state.Busy || (!force && state.RetryAt > DateTimeOffset.UtcNow)) return new(false, Status(id));
        state.Busy = true; state.RetryAt = DateTimeOffset.UtcNow.AddSeconds(3);
        AvatarSyncResult Result(string message, bool updated = false) { status[id] = message; return new(updated, message); }
        try
        {
            var shop = registry.RequireShop(id);
            if (!current() || !settings.Enabled(shop)) return Result("已保留手动头像，自动同步已暂停");
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || !PageAllowed(shop.PlatformId, page)) return Result("请先登录对应平台的商家后台首页");
            var script = Script.Replace("__BCH_PLATFORM__", JsonSerializer.Serialize(shop.PlatformId), StringComparison.Ordinal);
            var probe = JsonSerializer.Deserialize<Probe>(await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3), token), Json);
            if (probe?.Reason != "found" || probe.Url is null) return Result(probe?.Reason == "ambiguous" ? "检测到多个头像候选，暂未替换" : "尚未识别到店铺头像，登录后会继续尝试");
            if (probe.Url != state.Url) state.ImageAt = DateTimeOffset.MinValue;
            if (!force && probe.Png is null && state.Url == probe.Url && state.ImageAt > DateTimeOffset.UtcNow) return Result("店铺头像已同步");
            byte[] png;
            if (probe.Png is not null)
            {
                if (!probe.Url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                    && !probe.Url.StartsWith("blob:" + page.GetLeftPart(UriPartial.Authority) + "/", StringComparison.Ordinal)
                    && (!Uri.TryCreate(probe.Url, UriKind.Absolute, out var image) || !ImageAllowed(shop.PlatformId, image))) return Result("头像来源未在当前平台允许范围内，保留原头像");
                png = DecodePng(probe.Png);
            }
            else
            {
                if (!Uri.TryCreate(probe.Url, UriKind.Absolute, out var image) || !ImageAllowed(shop.PlatformId, image)) return Result("头像来源未在当前平台允许范围内，保留原头像");
                await downloads.WaitAsync(token);
                try
                {
                    var native = await LoadedImageAsync(id, core, image, token);
                    var (bytes, mime) = native ?? await DownloadAsync(shop.PlatformId, image, page, token);
                    if (!current()) return Result("页面已变化，已取消本次同步");
                    // Decode downloaded raster formats inside Chromium, then return a small PNG to WPF.
                    var data = JsonSerializer.Serialize(Convert.ToBase64String(bytes));
                    var type = JsonSerializer.Serialize(mime);
                    var expression = $"(async()=>{{const s=atob({data});const b=Uint8Array.from(s,c=>c.charCodeAt(0));const i=await createImageBitmap(new Blob([b],{{type:{type}}}),{{resizeWidth:128,resizeHeight:128}});const c=document.createElement('canvas');c.width=c.height=128;c.getContext('2d').drawImage(i,0,0,128,128);i.close();return c.toDataURL('image/png')}})()";
                    var response = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true })).WaitAsync(TimeSpan.FromSeconds(5), token);
                    using var document = JsonDocument.Parse(response);
                    png = DecodePng(document.RootElement.GetProperty("result").GetProperty("value").GetString() ?? "");
                }
                finally { downloads.Release(); }
            }
            token.ThrowIfCancellationRequested();
            if (!current() || !settings.Enabled(registry.RequireShop(id))) return Result("页面或头像设置已变化，已取消本次同步");
            var confirmation = JsonSerializer.Deserialize<Probe>(await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3), token), Json);
            if (!current() || !settings.Enabled(registry.RequireShop(id)) || confirmation?.Reason != "found" || confirmation.Url != probe.Url) return Result("页面头像已变化，稍后重新同步");
            var updated = registry.SetSyncedAvatar(id, png);
            state.Url = probe.Url; state.ImageAt = DateTimeOffset.UtcNow.AddMinutes(10);
            return Result(updated ? "店铺头像已更新" : "店铺头像已同步", updated);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return Result("已取消头像同步"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or JsonException or System.Runtime.InteropServices.COMException or KeyNotFoundException or TaskCanceledException or InvalidDataException or FormatException or TimeoutException or NotSupportedException)
        { state.RetryAt = DateTimeOffset.UtcNow.AddSeconds(30); return Result("头像暂未同步，保留原头像；可稍后重试") with { ErrorKind = error.GetType().Name + (error is HttpRequestException http ? "/" + http.StatusCode : "") }; }
        finally { state.Busy = false; }
    }

    private async Task<(byte[], string)?> LoadedImageAsync(Guid id, CoreWebView2 core, Uri uri, CancellationToken token)
    {
        if (!loadedImages.TryGetValue(core, out var cache) || cache.Owner != id || !cache.Images.TryGetValue(uri.AbsoluteUri, out var response)) return null;
        var mime = response.Mime.ToLowerInvariant();
        if (mime is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/avif" or "image/bmp")) return null;
        try
        {
            var payload = await core.CallDevToolsProtocolMethodAsync("Network.getResponseBody", JsonSerializer.Serialize(new { requestId = response.RequestId })).WaitAsync(TimeSpan.FromSeconds(3), token);
            using var result = JsonDocument.Parse(payload);
            if (!result.RootElement.GetProperty("base64Encoded").GetBoolean()) return null;
            var body = result.RootElement.GetProperty("body").GetString() ?? "";
            if (body.Length > 3 * 1024 * 1024) throw new InvalidDataException("头像图片过大。");
            var bytes = Convert.FromBase64String(body);
            if (bytes.Length > 2 * 1024 * 1024) throw new InvalidDataException("头像图片过大。");
            return (bytes, mime);
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or TimeoutException or JsonException or KeyNotFoundException or FormatException)
        { return null; }
    }

    private async Task<(byte[], string)> DownloadAsync(string platform, Uri uri, Uri page, CancellationToken token)
    {
        for (var redirects = 0; redirects < 4; redirects++)
        {
            if (!ImageAllowed(platform, uri)) throw new InvalidOperationException("不支持的头像来源。");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = new Uri(page.GetLeftPart(UriPartial.Authority));
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            { uri = location.IsAbsoluteUri ? location : new Uri(uri, location); continue; }
            response.EnsureSuccessStatusCode();
            var mime = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (mime is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/avif" or "image/bmp")) throw new InvalidDataException("不是支持的头像图片。");
            if (response.Content.Headers.ContentLength > 2 * 1024 * 1024) throw new InvalidDataException("头像图片过大。");
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var result = new MemoryStream();
            var buffer = new byte[16384]; int count;
            while ((count = await stream.ReadAsync(buffer, token)) > 0)
            {
                if (result.Length + count > 2 * 1024 * 1024) throw new InvalidDataException("头像图片过大。");
                result.Write(buffer, 0, count);
            }
            return (result.ToArray(), mime);
        }
        throw new InvalidDataException("头像重定向次数过多。");
    }
    private static byte[] DecodePng(string value)
    {
        const string prefix = "data:image/png;base64,";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length > 256 * 1024) throw new InvalidDataException("头像编码不受支持。");
        return Convert.FromBase64String(value[prefix.Length..]);
    }
    private static string ReadScript()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("StoreWorkbench.AvatarProbe.js") ?? throw new InvalidOperationException("头像识别脚本缺失。");
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    public void Dispose() { loadedImages.Clear(); client.Dispose(); }
}
