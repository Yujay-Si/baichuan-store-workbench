using System.IO;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace StoreWorkbench;

internal static class SessionCookieStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Cookie(string Name, string Value, string Domain, string Path,
        bool Secure, bool HttpOnly, CoreWebView2CookieSameSiteKind SameSite);

    private static string FilePath(CoreWebView2 core) =>
        Path.Combine(core.Environment.UserDataFolder, "session-cookies.bin");

    public static async Task RestoreAsync(CoreWebView2 core)
    {
        var path = FilePath(core);
        var gate = Gates.GetOrAdd(path, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            if (!File.Exists(path)) return;
            var encrypted = File.ReadAllBytes(path);
            var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try
            {
                var cookies = JsonSerializer.Deserialize<Cookie[]>(bytes)
                    ?? throw new InvalidDataException("保存的店铺会话为空。");
                if (cookies.Any(saved => saved is null || string.IsNullOrWhiteSpace(saved.Name)
                    || saved.Value is null || string.IsNullOrWhiteSpace(saved.Domain)
                    || string.IsNullOrEmpty(saved.Path) || !saved.Path.StartsWith('/') || !Enum.IsDefined(saved.SameSite)))
                    throw new InvalidDataException("保存的店铺会话格式无效。");
                // Chromium may still have newer cookies when the last tab is reopened or after a crash.
                // A recovery snapshot must only fill missing keys, never roll a refreshed token back.
                var existing = (await core.CookieManager.GetCookiesAsync(null))
                    .Select(cookie => Key(cookie.Name, cookie.Domain, cookie.Path)).ToHashSet();
                var count = 0;
                foreach (var saved in cookies)
                {
                    if (existing.Contains(Key(saved.Name, saved.Domain, saved.Path))) continue;
                    var cookie = core.CookieManager.CreateCookie(saved.Name, saved.Value, saved.Domain, saved.Path);
                    cookie.IsSecure = saved.Secure;
                    cookie.IsHttpOnly = saved.HttpOnly;
                    cookie.SameSite = saved.SameSite;
                    core.CookieManager.AddOrUpdateCookie(cookie);
                    count++;
                }
                Record(core, "restore", count);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException
            or JsonException or ArgumentException)
        {
            // A damaged optional snapshot must not block the intact browser profile or official login page.
            Record(core, "restore-failed", error: error);
        }
        finally { gate.Release(); }
    }

    public static async Task SaveAsync(CoreWebView2 core)
    {
        var path = FilePath(core);
        var gate = Gates.GetOrAdd(path, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(null);
            // Replace the complete snapshot so cookies removed by logout cannot be restored later.
            var session = cookies.Where(cookie => cookie.IsSession).Select(cookie =>
                new Cookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path,
                    cookie.IsSecure, cookie.IsHttpOnly, cookie.SameSite)).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(session);
            try
            {
                var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                using (var stream = File.Create(path + ".pending"))
                {
                    stream.Write(encrypted);
                    stream.Flush(true);
                }
                File.Move(path + ".pending", path, true);
                Record(core, "save", session.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally { gate.Release(); }
    }

    private static (string, string, string) Key(string name, string domain, string path) =>
        (name, domain.ToLowerInvariant(), path);

    internal static void Record(CoreWebView2 core, string action, int? count = null, Exception? error = null)
    {
        try
        {
            var file = Path.Combine(core.Environment.UserDataFolder, "session-events.jsonl");
            if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                File.Move(file, file + ".previous", true);
            // Deliberately exclude cookie names/values, page URLs, account information and exception messages.
            File.AppendAllText(file, JsonSerializer.Serialize(new
            {
                Utc = DateTimeOffset.UtcNow, Action = action, SessionCookies = count,
                ErrorType = error?.GetType().Name, HResult = error?.HResult
            }) + Environment.NewLine);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException) { /* Diagnostics cannot prevent session saving or recovery. */ }
    }
}
