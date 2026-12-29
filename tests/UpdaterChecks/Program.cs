using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using StoreWorkbench;
using StoreWorkbench.Updates;

internal static class Program
{
    private static readonly List<string> Passed = [];
    private static string root = "";
    private static readonly byte[] Payload = Enumerable.Range(0, 180000).Select(i => (byte)(i % 251)).ToArray();
    private static readonly string Sha = Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();
    private const string Asset = "Baichuan-Store-Workbench-0.3.0-win-x64-Setup.exe";
    private static readonly string Prefix = $"https://github.com/{ReleaseUpdateClient.Repository}/releases/download/v0.3.0/";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "handoff")
        {
            try { HandoffAsync(args[1]).GetAwaiter().GetResult(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length == 2 && args[0] == "live")
        {
            try
            {
                using var http = ReleaseUpdateClient.CreateHttpClient();
                var latest = new ReleaseUpdateClient(http).CheckAsync(UpdatePlatform.CurrentRuntime, default).GetAwaiter().GetResult();
                File.WriteAllText(args[1], JsonSerializer.Serialize(new { current = SemanticVersion.Current.Value, latest = latest.Version.Value,
                    updateAvailable = latest.Version.CompareTo(SemanticVersion.Current) > 0, noDownload = true }));
                Console.WriteLine("PASS anonymous live GitHub check; no package downloaded"); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
        }
        if (args.Length != 1) return 2;
        root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root);
        UpdateDiagnostics.DirectoryOverride = Path.Combine(root, "logs");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var frame = new Window { Width = 200, Height = 100, ShowInTaskbar = false, Opacity = 0, ShowActivated = false };
        frame.Loaded += async (_, _) =>
        {
            string? failure = null;
            try { await RunAsync(); }
            catch (Exception error) { failure = error.ToString(); Console.Error.WriteLine(error); }
            File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { passed = Passed, verified = failure is null, failure }, new JsonSerializerOptions { WriteIndented = true }));
            app.Shutdown(failure is null ? 0 : 1);
        };
        return app.Run(frame);
    }

    private sealed record HandoffInput(string Installer, string InstallDirectory, string RegistryPath, string HostOverlay, string ControllerDirectory, bool Commit);
    private static async Task HandoffAsync(string file)
    {
        var input = JsonSerializer.Deserialize<HandoffInput>(File.ReadAllText(file))!;
        var version = SemanticVersion.Parse(FileVersionInfo.GetVersionInfo(input.Installer).ProductVersion!.Trim());
        var workspace = UpdateHandoff.CreateWorkspace(Path.Combine(input.ControllerDirectory, "jobs"));
        var package = Path.Combine(workspace, Path.GetFileName(input.Installer)); File.Copy(input.Installer, package);
        var bytes = new FileInfo(package).Length;
        string digest;
        await using (var inputStream = File.OpenRead(package))
            digest = Convert.ToHexString(await SHA256.HashDataAsync(inputStream)).ToLowerInvariant();
        var tag = "v" + version;
        var asset = new ReleaseAsset(Path.GetFileName(package), new Uri($"https://github.com/{ReleaseUpdateClient.Repository}/releases/download/{tag}/{Path.GetFileName(package)}"), bytes, "sha256:" + digest);
        var release = new UpdateRelease(version, tag, ReleaseUpdateClient.ReleasesPage, DateTimeOffset.UtcNow, "local fixture", asset, null, null);
        var handoff = new UpdateHandoff(() => InstallTarget.Detect(input.InstallDirectory, input.RegistryPath), File.ReadAllText(input.HostOverlay));
        using var prepared = await handoff.PrepareAsync(new(release, package, digest), handoff.GetTarget(), default);
        File.WriteAllText(Path.Combine(input.ControllerDirectory, "parent-ready.json"), JsonSerializer.Serialize(new { jobDirectory = workspace, hostProcessId = prepared.HostProcessId, parentProcessId = Environment.ProcessId }));
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!File.Exists(Path.Combine(input.ControllerDirectory, "parent-stop")))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Controller did not finish the handoff fixture");
            await Task.Delay(100);
        }
        if (input.Commit) prepared.Commit();
    }

    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Pass(string message) { Passed.Add(message); Console.WriteLine("PASS " + message); }
    private static string DirectoryFor(string name) { var path = Path.Combine(root, name); Directory.CreateDirectory(path); return path; }
    private static async Task Expect(Func<Task> action, string code)
    {
        try { await action(); throw new InvalidOperationException("Expected failure: " + code); }
        catch (UpdateFailure error) { Check(error.Code == code, $"Expected {code}, got {error.Code}"); }
    }

    private static async Task RunAsync()
    {
        var sequence = new[] { "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.10.0", "2.0.0" };
        for (var i = 0; i < sequence.Length - 1; i++) Check(SemanticVersion.Parse(sequence[i]).CompareTo(SemanticVersion.Parse(sequence[i + 1])) < 0, "SemVer precedence failed");
        Check(SemanticVersion.Parse("1.0.0+build.1").CompareTo(SemanticVersion.Parse("1.0.0+build.2")) == 0, "Build metadata affected precedence");
        Check(SemanticVersion.Parse("999999999999999999999.0.0").CompareTo(SemanticVersion.Parse("20.0.0")) > 0, "Large version integer failed");
        foreach (var invalid in new[] { "1.2", "01.2.3", "1.2.3-01", "1.2.3-", "1.2.3+", "v1.2.3", "1.2.3.4", " 1.2.3" })
        {
            try { SemanticVersion.Parse(invalid); throw new InvalidOperationException("Bad SemVer accepted: " + invalid); } catch (FormatException) { }
        }
        Check(SemanticVersion.Current.Value == "0.2.1", "The running assembly does not expose the actual 0.2.1 release version");
        Pass("SemVer numeric/prerelease/build metadata/large integer rules and actual assembly version");

        Check(UpdatePlatform.Runtime(Architecture.X64, 17763) == "win-x64", "x64 runtime selection");
        Check(UpdatePlatform.Runtime(Architecture.Arm64, 22000) == "win-arm64", "Native OS architecture must win over process emulation");
        await Expect(() => Task.FromResult(UpdatePlatform.Runtime(Architecture.X86, 26100)), "platform.unsupported");
        await Expect(() => Task.FromResult(UpdatePlatform.Runtime(Architecture.Arm64, 19045)), "platform.unsupported");
        Pass("OS architecture selection and unsupported architecture/Windows rejection");

        using var handler = new FakeHandler(); using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var client = new ReleaseUpdateClient(http);
        var release = await client.CheckAsync("win-x64", default);
        Check(release.Installer?.Name == Asset && release.Version.Value == "0.3.0", "Asset selection failed");
        Check(handler.Packages == 0 && handler.Checksums == 0, "Checking downloaded an installer or checksum without consent");
        Pass("Public GitHub metadata uses no token/cookies and check-only does not download assets");

        var installCalls = 0;
        var ui = new UpdateDialog(client, (_, _) => { installCalls++; return Task.FromResult(true); }, SemanticVersion.Parse("0.3.0"), "win-x64", autoCheck: false);
        ui.Show(); await ui.CheckForUpdatesAsync();
        Check(ui.State == "current" && ((TextBlock)ui.FindName("StatusLabel")).Text.Contains("0.3.0"), "Current-version UI failed");
        Check(!((Button)ui.FindName("UpdateButton")).IsEnabled, "Current version offered a downgrade/reinstall"); ui.Close();
        ui = new UpdateDialog(client, (_, _) => { installCalls++; return Task.FromResult(true); }, SemanticVersion.Parse("0.4.0"), "win-x64", autoCheck: false);
        ui.Show(); await ui.CheckForUpdatesAsync(); Check(ui.State == "current", "Lower Release offered a downgrade"); ui.Close();
        Pass("Latest-version prompt includes the current version and lower releases never downgrade");

        ui = new UpdateDialog(client, (_, _) => { installCalls++; return Task.FromResult(true); }, SemanticVersion.Parse("0.2.0"), "win-x64", autoCheck: false);
        ui.Show();
        await Task.WhenAll(ui.CheckForUpdatesAsync(), ui.CheckForUpdatesAsync());
        Check(ui.State == "available", "New version not offered");
        Check(((TextBlock)ui.FindName("VersionLabel")).Text.Contains("0.2.0") && ((TextBlock)ui.FindName("VersionLabel")).Text.Contains("0.3.0") && ((TextBlock)ui.FindName("DateLabel")).Text.Contains("2026"), "Release details missing");
        ((Button)ui.FindName("DeferButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(handler.Packages == 0 && installCalls == 0, "Declining started a download/installer");
        Pass("New-version details, rejection, and duplicate check suppression");

        handler.Metadata = Metadata(assets: false);
        var missing = await client.CheckAsync("win-arm64", default);
        Check(missing.Installer is null && missing.UnavailableReason is not null, "Missing architecture was not identified");
        handler.Metadata = Metadata(draft: true); await Expect(() => client.CheckAsync("win-x64", default), "release.invalid");
        handler.Metadata = Metadata(prerelease: true); await Expect(() => client.CheckAsync("win-x64", default), "release.invalid");
        handler.Metadata = Metadata(tag: "v0.3.0-rc.1"); await Expect(() => client.CheckAsync("win-x64", default), "release.invalid");
        handler.Metadata = Metadata(tag: "vbad"); await Expect(() => client.CheckAsync("win-x64", default), "release.invalid");
        handler.Metadata = "{broken"; await Expect(() => client.CheckAsync("win-x64", default), "release.invalid");
        handler.Metadata = Metadata();
        Pass("Missing architecture, drafts, prereleases and malformed release metadata rejected");

        foreach (var (status, code) in new[] { (HttpStatusCode.Forbidden, "network.rate_limit"), (HttpStatusCode.TooManyRequests, "network.rate_limit"), (HttpStatusCode.NotFound, "release.not_found"), (HttpStatusCode.BadGateway, "network.http") })
        {
            handler.Status = status; await Expect(() => client.CheckAsync("win-x64", default), code);
        }
        handler.Status = HttpStatusCode.OK;
        handler.Offline = true; await Expect(() => client.CheckAsync("win-x64", default), "network.unavailable");
        handler.Offline = false; handler.CancelHeaders = true; await Expect(() => client.CheckAsync("win-x64", default), "network.timeout");
        handler.CancelHeaders = false;
        ui = new UpdateDialog(client, (_, _) => Task.FromResult(false), SemanticVersion.Parse("0.2.0"), "win-x64", autoCheck: false);
        ui.Show(); handler.Status = HttpStatusCode.TooManyRequests; await ui.CheckForUpdatesAsync(); Check(ui.State == "error", "Rate limit missing in UI");
        handler.Status = HttpStatusCode.OK; await ui.CheckForUpdatesAsync(); Check(ui.State == "available", "Retry did not recover UI"); ui.Close();
        Pass("Offline, timeout, 403/429, 404, service errors and user retry");

        var seen = new List<DownloadProgress>();
        var verified = await client.DownloadAsync(release, DirectoryFor("valid"), new InlineProgress(seen.Add), default);
        Check(File.ReadAllBytes(verified.File).SequenceEqual(Payload) && verified.Sha256 == Sha && seen.Last().Percent == 100, "Verified download/progress failed");
        Pass("Streaming download, progress, exact byte count and SHA256 verification");

        handler.Sums = new string('0', 64) + "  " + Asset;
        var noDigest = release with { Installer = release.Installer! with { Digest = null } };
        var failed = DirectoryFor("checksum-failed");
        await Expect(() => client.DownloadAsync(noDigest, failed, null, default), "checksum.mismatch");
        Check(!Directory.GetFiles(failed).Any(), "Failed integrity left an executable or partial file");
        handler.Sums = $"{Sha}  {Asset}\n{Sha}  {Asset}";
        await Expect(() => client.DownloadAsync(release, DirectoryFor("duplicate-sha"), null, default), "checksum.invalid");
        handler.Sums = "missing entry";
        await Expect(() => client.DownloadAsync(release, DirectoryFor("missing-sha"), null, default), "checksum.invalid");
        handler.Sums = $"{Sha}  {Asset}\n";
        var conflict = release with { Installer = release.Installer! with { Digest = "sha256:" + new string('0', 64) } };
        await Expect(() => client.DownloadAsync(conflict, DirectoryFor("conflicting-sha"), null, default), "checksum.conflict");
        Pass("Hash mismatch, duplicate/missing checksum entries and conflicting API digest cannot install");

        using (var cancel = new CancellationTokenSource())
        {
            var cancelled = DirectoryFor("cancelled");
            try
            {
                await client.DownloadAsync(release, cancelled, new InlineProgress(_ => cancel.Cancel()), cancel.Token);
                throw new InvalidOperationException("Cancellation did not cancel");
            }
            catch (OperationCanceledException) { }
            Check(!Directory.GetFiles(cancelled).Any(), "Cancellation left a partial executable");
        }
        handler.BrokenStream = true;
        await Expect(() => client.DownloadAsync(release, DirectoryFor("broken-stream"), null, default), "network.unavailable");
        handler.BrokenStream = false;
        handler.ShortBody = true;
        await Expect(() => client.DownloadAsync(release, DirectoryFor("short-body"), null, default), "download.incomplete");
        handler.ShortBody = false;
        Pass("Download cancellation/interruption/truncation stop and remove unfinished files");

        handler.Redirect = new Uri("https://attacker.invalid/setup.exe");
        await Expect(() => client.DownloadAsync(release, DirectoryFor("bad-redirect"), null, default), "redirect.source");
        handler.Redirect = new Uri("https://github.com/other/project/releases/download/v0.3.0/" + Asset);
        await Expect(() => client.DownloadAsync(release, DirectoryFor("cross-repo"), null, default), "redirect.source");
        handler.Redirect = new Uri("https://release-assets.githubusercontent.com/fixture/payload");
        await client.DownloadAsync(release, DirectoryFor("cdn"), null, default);
        handler.Redirect = null;
        var wrongSource = release with { Installer = release.Installer! with { Url = new Uri("https://example.com/" + Asset) } };
        await Expect(() => client.DownloadAsync(wrongSource, DirectoryFor("bad-source"), null, default), "asset.source");
        File.AppendAllText(verified.File, "tampered");
        await Expect(() => UpdateHandoff.VerifyFileAsync(verified, default), "checksum.changed");
        Pass("Official repository binding, approved CDN redirects and pre-launch rehash");

        ui = new UpdateDialog(client, (_, _) => { installCalls++; return Task.FromResult(true); }, SemanticVersion.Parse("0.2.0"), "win-x64", autoCheck: false);
        ui.Show(); await ui.CheckForUpdatesAsync();
        handler.DelayBody = true;
        var operation = ui.DownloadAndInstallAsync();
        await ui.DownloadAndInstallAsync();
        var ticks = 0;
        var heartbeat = new TaskCompletionSource();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { ticks++; heartbeat.TrySetResult(); }; timer.Start();
        // A fixed 120ms sleep races the dispatcher's background-priority timer under browser-test load.
        // Require an actual UI heartbeat within a bounded window before testing cancellation.
        try { await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(2)); ui.CancelOperation(); await operation; }
        finally { timer.Stop(); handler.DelayBody = false; }
        Check(ticks > 0 && ui.State == "cancelled" && installCalls == 0,
            $"UI blocked or duplicate download/installer started: ticks={ticks}, state={ui.State}, installs={installCalls}"); ui.Close();
        Pass("UI remains responsive while downloading; cancellation and duplicate Update clicks cannot start installers");
        var logs = File.ReadAllText(Path.Combine(root, "logs", "updates.log"));
        Check(!logs.Contains("Cookie", StringComparison.OrdinalIgnoreCase) && !logs.Contains("signed=") && !logs.Contains("UPDATER_SECRET"), "Sensitive values logged");
        Pass("Update diagnostics contain fixed codes rather than cookies, secrets or CDN URLs");
    }

    private static string Metadata(bool assets = true, bool draft = false, bool prerelease = false, string tag = "v0.3.0") => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease, published_at = "2026-12-29T01:00:00Z", body = "修复和改进\n- 保留原位置与店铺资料",
        assets = assets ? new object[]
        {
            new { name = Asset, browser_download_url = Prefix + Asset, size = Payload.LongLength, digest = "sha256:" + Sha, state = "uploaded" },
            new { name = "SHA256SUMS.txt", browser_download_url = Prefix + "SHA256SUMS.txt", size = 130, digest = (string?)null, state = "uploaded" }
        } : []
    });

    private sealed class InlineProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress> { public void Report(DownloadProgress value) => report(value); }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public string Metadata = Program.Metadata();
        public string Sums = $"{Sha}  {Asset}\n";
        public HttpStatusCode Status = HttpStatusCode.OK;
        public bool Offline, CancelHeaders, BrokenStream, ShortBody, DelayBody;
        public Uri? Redirect;
        public int Packages, Checksums;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Check(request.Headers.Authorization is null && !request.Headers.Contains("Cookie"), "Client sent auth/cookie data");
            if (Offline) throw new HttpRequestException("simulated offline");
            if (CancelHeaders) throw new TaskCanceledException("simulated request timeout");
            if (Status != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(Status));
            if (request.RequestUri == ReleaseUpdateClient.LatestApi)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Metadata, Encoding.UTF8, "application/json") });
            if (request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt"))
            {
                Checksums++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sums) });
            }
            if (Redirect is not null && request.RequestUri.Host == "github.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect); redirect.Headers.Location = Redirect; return Task.FromResult(redirect);
            }
            Check(request.RequestUri.AbsoluteUri == Prefix + Asset || request.RequestUri.Host == "release-assets.githubusercontent.com", "Contacted unapproved host");
            Packages++;
            Stream body = new TestStream(Payload, BrokenStream, ShortBody, DelayBody);
            var content = new StreamContent(body); content.Headers.ContentLength = Payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class TestStream(byte[] bytes, bool broken, bool shortBody, bool delay) : MemoryStream(bytes, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
        {
            if (delay) await Task.Delay(100, cancellation);
            if (broken && Position > 0) throw new HttpRequestException("simulated interrupted stream");
            if (shortBody && Position > 0) return 0;
            return await base.ReadAsync(buffer[..Math.Min(8192, buffer.Length)], cancellation);
        }
    }
}
