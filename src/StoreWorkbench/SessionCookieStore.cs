using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace StoreWorkbench;

internal static class SessionCookieStore
{
    private sealed record Cookie(string Name, string Value, string Domain, string Path,
        bool Secure, bool HttpOnly, CoreWebView2CookieSameSiteKind SameSite);

    private static string FilePath(CoreWebView2 core) =>
        Path.Combine(core.Environment.UserDataFolder, "session-cookies.bin");

    public static void Restore(CoreWebView2 core)
    {
        var path = FilePath(core);
        if (!File.Exists(path))
            return;
        var encrypted = File.ReadAllBytes(path);
        var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            var cookies = JsonSerializer.Deserialize<Cookie[]>(bytes)
                ?? throw new InvalidDataException("保存的店铺会话为空。");
            foreach (var saved in cookies)
            {
                var cookie = core.CookieManager.CreateCookie(saved.Name, saved.Value, saved.Domain, saved.Path);
                cookie.IsSecure = saved.Secure;
                cookie.IsHttpOnly = saved.HttpOnly;
                cookie.SameSite = saved.SameSite;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static async Task SaveAsync(CoreWebView2 core)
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
            var path = FilePath(core);
            using (var stream = File.Create(path + ".pending"))
            {
                stream.Write(encrypted);
                stream.Flush(true);
            }
            File.Move(path + ".pending", path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
