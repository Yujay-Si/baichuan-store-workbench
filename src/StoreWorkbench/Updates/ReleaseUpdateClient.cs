using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoreWorkbench.Updates;

public sealed class UpdateFailure(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record ReleaseAsset(string Name, Uri Url, long Size, string? Digest);
public sealed record UpdateRelease(SemanticVersion Version, string Tag, Uri Page, DateTimeOffset Published,
    string Notes, ReleaseAsset? Installer, ReleaseAsset? Checksums, string? UnavailableReason);
public sealed record DownloadProgress(long Received, long Total)
{
    public double Percent => Total > 0 ? Math.Min(100, Received * 100d / Total) : 0;
}
public sealed record VerifiedInstaller(UpdateRelease Release, string File, string Sha256);

public static class UpdatePlatform
{
    public static string Runtime(Architecture architecture, int windowsBuild) => architecture switch
    {
        Architecture.X64 when windowsBuild >= 17763 => "win-x64",
        Architecture.Arm64 when windowsBuild >= 22000 => "win-arm64",
        _ => throw new UpdateFailure("platform.unsupported", "当前 Windows 版本或系统架构没有受支持的安装包，请前往 Release 页面确认。")
    };
    public static string CurrentRuntime => Runtime(RuntimeInformation.OSArchitecture, Environment.OSVersion.Version.Build);
}

public sealed class ReleaseUpdateClient(HttpClient http)
{
    public const string Repository = "Yujay-Si/baichuan-store-workbench";
    public static Uri ReleasesPage { get; } = new($"https://github.com/{Repository}/releases");
    public static Uri LatestApi { get; } = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private const long MaximumInstaller = 2L * 1024 * 1024 * 1024;
    private static readonly Regex Hash = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record AssetDto(string Name, [property: JsonPropertyName("browser_download_url")] string Url, long Size, string? Digest, string State);
    private sealed record ReleaseDto([property: JsonPropertyName("tag_name")] string Tag, bool Draft, bool Prerelease,
        [property: JsonPropertyName("published_at")] DateTimeOffset? Published, string? Body, AssetDto[] Assets);

    public static HttpClient CreateHttpClient() => new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
    { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<UpdateRelease> CheckAsync(string runtime, CancellationToken cancellation)
    {
        try
        {
            var bytes = await ReadSmallAsync(LatestApi, 2 * 1024 * 1024, cancellation);
            var dto = JsonSerializer.Deserialize<ReleaseDto>(bytes, Json)
                ?? throw new FormatException();
            var version = SemanticVersion.Parse(dto.Tag, allowTagPrefix: true);
            if (dto.Draft || dto.Prerelease || version.IsPrerelease || dto.Published is null || dto.Assets is null)
                throw new UpdateFailure("release.invalid", "GitHub 返回的版本不是有效的正式 Release，请前往发布页面确认。");
            if (runtime is not ("win-x64" or "win-arm64")) throw new UpdateFailure("platform.unsupported", "没有匹配当前架构的安装包。");
            var file = $"Baichuan-Store-Workbench-{version}-{runtime}-Setup.exe";
            ReleaseAsset? Select(string name)
            {
                var matches = dto.Assets.Where(asset => asset.Name == name).ToArray();
                if (matches.Length > 1) throw new UpdateFailure("release.ambiguous", "Release 资产名称重复，不能安全选择安装包。");
                if (matches.Length == 0) return null;
                var item = matches[0];
                var uri = new Uri(item.Url);
                ValidateAssetUri(uri, dto.Tag, name);
                if (item.State != "uploaded" || item.Size <= 0) throw new FormatException();
                return new ReleaseAsset(item.Name, uri, item.Size, item.Digest);
            }
            var installer = Select(file);
            var checksums = Select("SHA256SUMS.txt");
            return new(version, dto.Tag, new Uri($"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(dto.Tag)}"),
                dto.Published.Value, Summarize(dto.Body), installer, checksums,
                installer is null ? $"此 Release 未提供 {runtime} 安装包，可前往发布页面手动确认。"
                    : checksums is null ? "此 Release 缺少 SHA256SUMS.txt，暂不能自动更新。" : null);
        }
        catch (JsonException) { throw new UpdateFailure("release.invalid", "GitHub 版本信息格式异常，请稍后重试或手动下载。"); }
        catch (Exception error) when (error is FormatException or ArgumentException)
        { throw new UpdateFailure("release.invalid", "GitHub 版本号或资产信息异常，请前往发布页面确认。"); }
    }

    public async Task<VerifiedInstaller> DownloadAsync(UpdateRelease release, string directory,
        IProgress<DownloadProgress>? progress, CancellationToken cancellation)
    {
        var asset = release.Installer ?? throw new UpdateFailure("asset.missing", "没有匹配架构的安装包。");
        var sums = release.Checksums ?? throw new UpdateFailure("checksum.missing", "Release 缺少 SHA256 校验文件。");
        ValidateAssetUri(asset.Url, release.Tag, asset.Name);
        ValidateAssetUri(sums.Url, release.Tag, "SHA256SUMS.txt");
        if (asset.Size > MaximumInstaller) throw new UpdateFailure("asset.too_large", "安装包大小异常，已停止下载。");
        var checksumText = Encoding.UTF8.GetString(await ReadSmallAsync(sums.Url, 256 * 1024, cancellation));
        var expected = ReadChecksum(checksumText, asset.Name);
        if (asset.Digest is { Length: > 0 } digest && (!digest.StartsWith("sha256:", StringComparison.Ordinal)
            || !Hash.IsMatch(digest[7..]) || !digest[7..].Equals(expected, StringComparison.OrdinalIgnoreCase)))
            throw new UpdateFailure("checksum.conflict", "GitHub 资产摘要与 SHA256 文件不一致，已停止更新。");
        Directory.CreateDirectory(directory);
        var pending = Path.Combine(directory, asset.Name + ".part");
        var destination = Path.Combine(directory, asset.Name);
        try
        {
            using var response = await GetAsync(asset.Url, cancellation);
            if (response.Content.Headers.ContentLength is { } size && size != asset.Size)
                throw new UpdateFailure("download.size", "安装包大小与 Release 记录不一致，请重试。");
            await using var input = await response.Content.ReadAsStreamAsync(cancellation);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                while (true)
                {
                    var count = await input.ReadAsync(buffer, cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellation);
                    if (count == 0) break;
                    received += count;
                    if (received > asset.Size) throw new UpdateFailure("download.size", "下载内容超过安装包声明大小，已停止更新。");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    progress?.Report(new(received, asset.Size));
                }
                await output.FlushAsync(cancellation);
                output.Flush(true);
            }
            if (received != asset.Size) throw new UpdateFailure("download.incomplete", "安装包下载不完整，请重试。");
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new UpdateFailure("checksum.mismatch", "安装包 SHA256 校验失败，文件可能损坏。已停止更新，请重试或手动下载。");
            cancellation.ThrowIfCancellationRequested();
            File.Move(pending, destination);
            return new(release, destination, actual);
        }
        catch (TimeoutException) { throw new UpdateFailure("network.timeout", "下载长时间没有响应，请检查网络后重试。"); }
        catch (HttpRequestException) { throw new UpdateFailure("network.unavailable", "无法下载安装包，请检查网络后重试。"); }
        finally
        {
            // Remove only this attempt's unfinished file, never a user's document or shop data.
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    public static string ReadChecksum(string text, string filename)
    {
        var matches = new List<string>();
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var match = Regex.Match(line, @"^([0-9a-fA-F]{64})[ \t]+\*?([^\r\n]+)$", RegexOptions.CultureInvariant);
            if (match.Success && match.Groups[2].Value == filename) matches.Add(match.Groups[1].Value.ToLowerInvariant());
        }
        if (matches.Count != 1) throw new UpdateFailure("checksum.invalid", "SHA256 文件中未找到唯一匹配的安装包校验值。");
        return matches[0];
    }

    public static void ValidateAssetUri(Uri uri, string tag, string filename)
    {
        if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo != ""
            || uri.Query != "" || uri.Fragment != "" || Uri.UnescapeDataString(uri.AbsolutePath)
            != $"/{Repository}/releases/download/{tag}/{filename}")
            throw new UpdateFailure("asset.source", "安装包不是该官方仓库当前 Release 的资产，已停止更新。");
    }

    private async Task<byte[]> ReadSmallAsync(Uri uri, int limit, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using var response = await GetAsync(uri, timeout.Token);
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await input.ReadAsync(buffer, timeout.Token);
                if (count == 0) return output.ToArray();
                if (output.Length + count > limit) throw new UpdateFailure("release.too_large", "版本或校验信息过大，已停止检查。");
                output.Write(buffer, 0, count);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new UpdateFailure("network.timeout", "访问 GitHub 超时，请检查网络后重试。"); }
        catch (HttpRequestException)
        { throw new UpdateFailure("network.unavailable", "无法连接 GitHub，请检查网络或代理设置后重试。"); }
        catch (TimeoutException)
        { throw new UpdateFailure("network.timeout", "访问 GitHub 超时，请稍后重试。"); }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancellation)
    {
        var original = uri;
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd($"BaichuanStoreWorkbench-Updater/{SemanticVersion.Current}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            headersTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headersTimeout.Token); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new UpdateFailure("network.timeout", "连接 GitHub 超时，请稍后重试。"); }
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new UpdateFailure("redirect.invalid", "GitHub 下载重定向异常。");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "" ||
                    uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com") ||
                    (uri.Host == "github.com" && uri.AbsolutePath != original.AbsolutePath))
                    throw new UpdateFailure("redirect.source", "下载跳转到了非 GitHub 资产服务，已停止更新。");
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            throw status switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => new UpdateFailure("network.rate_limit", "GitHub 暂时限制了访问，请稍后重试，也可前往发布页面手动下载。无需配置 Token。"),
                HttpStatusCode.NotFound => new UpdateFailure("release.not_found", "未找到正式 Release 或安装资产，请前往发布页面确认。"),
                _ => new UpdateFailure("network.http", $"GitHub 服务返回 HTTP {(int)status}，请稍后重试。")
            };
        }
        throw new UpdateFailure("redirect.loop", "下载重定向过多，请前往 GitHub Release 页面手动下载。");
    }

    private static string Summarize(string? body)
    {
        var lines = (body ?? "此版本未提供更新说明。").Replace("\r", "").Split('\n').Take(14);
        var text = string.Join('\n', lines).Trim();
        return text.Length <= 1800 ? text : text[..1800] + "…";
    }
}
