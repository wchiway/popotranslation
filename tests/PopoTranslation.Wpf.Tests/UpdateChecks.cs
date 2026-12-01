using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using popotranslation.Services;

internal static class UpdateChecks
{
    public static async Task RunAsync()
    {
        var valid = await CheckAsync("1.0.3", Payload("1.0.3"));
        Check(!valid.IsUpdateAvailable && valid.Release.Version == "1.0.3",
            "版本相等时不得提示更新");

        var newer = await CheckAsync("1.0.2", Payload("1.0.3"));
        Check(newer.IsUpdateAvailable && newer.Release.Version == "1.0.3",
            "稳定版本较新时应提示更新");

        var lower = await CheckAsync("1.0.4", Payload("1.0.3"));
        Check(!lower.IsUpdateAvailable, "发布版本低于当前版本时不得降级");

        var badDigest = await ThrowsUpdateAsync(() => CheckAsync("1.0.2", Payload("1.0.3", digest: "sha256:bad")));
        Check(badDigest.Error == ReleaseUpdateError.InvalidDigest,
            "无效的元数据 digest 必须拒绝");

        var badUrl = await ThrowsUpdateAsync(() => CheckAsync("1.0.2", Payload("1.0.3", installerUrl:
            "https://example.invalid/PopoTranslation.1.0.3.Setup.x64.exe")));
        Check(badUrl.Error == ReleaseUpdateError.InvalidInstallerUrl,
            "非预期安装器 URL 必须拒绝");

        using var entered = new ManualResetEventSlim(false);
        using var httpClient = CreateClient(new FakeHttpMessageHandler(async (_, cancellationToken) =>
        {
            entered.Set();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("取消后的 handler 不应继续");
        }));
        var service = new ReleaseUpdateService(httpClient);
        using var cancellation = new CancellationTokenSource();
        var pending = service.CheckForUpdateAsync("1.0.2", cancellation.Token);
        Check(entered.Wait(TimeSpan.FromSeconds(5)), "取消检查请求未进入 fake handler");
        cancellation.Cancel();
        try
        {
            await pending;
            throw new InvalidOperationException("取消令牌应中止更新检查");
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<ReleaseUpdateCheckResult> CheckAsync(string currentVersion, string payload)
    {
        using var client = CreateClient(new FakeHttpMessageHandler((request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                "https://api.github.com/repos/wchiway/popotranslation/releases/latest",
                "更新检查必须使用 latest release API");
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                RequestMessage = request
            };
            return Task.FromResult(response);
        }));
        return await new ReleaseUpdateService(client).CheckForUpdateAsync(currentVersion);
    }

    private static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    private static string Payload(
        string version,
        string digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        string? installerUrl = null)
    {
        var fileName = $"PopoTranslation.{version}.Setup.x64.exe";
        installerUrl ??= $"https://github.com/wchiway/popotranslation/releases/download/v{version}/{fileName}";
        return $$"""
            {"tag_name":"v{{version}}","draft":false,"prerelease":false,
             "html_url":"https://github.com/wchiway/popotranslation/releases/tag/v{{version}}",
             "assets":[{"name":"{{fileName}}","state":"uploaded","size":1234,
             "digest":"{{digest}}","browser_download_url":"{{installerUrl}}"}]}
            """;
    }

    private static async Task<ReleaseUpdateException> ThrowsUpdateAsync(Func<Task<ReleaseUpdateCheckResult>> action)
    {
        try { await action(); }
        catch (ReleaseUpdateException exception) { return exception; }
        throw new InvalidOperationException("预期更新检查拒绝无效元数据。");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
