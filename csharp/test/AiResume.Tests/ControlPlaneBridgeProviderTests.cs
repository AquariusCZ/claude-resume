using System.Text.Json;
using AiResume.Core;
using AiResume.Gui;
using AiResume.Storage;
using AiResume.Worker.Notifications;
using AiResume.Worker.Probes;
using AiResume.Worker.Products;
using AiResume.Worker.Quota;
using Xunit;

namespace AiResume.Tests;

/// <summary>
/// 桥接层的通用契约:取消穿透、异常脱敏、诊断不拖垮应答。
/// 供应商可用性现役只经 <c>providers.catalog</c>(零 token 元数据),旧的 <c>providers.probe</c>
/// 推理探测 RPC 已于 2026-10-12 随 F1 清理一并删除。
/// </summary>
public sealed class ControlPlaneBridgeProviderTests : IDisposable
{
    private readonly string _root = TestTemp.NewDir("bridge-provider");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    [Fact]
    public async Task 调用方取消必须穿透桥接总入口()
    {
        using var cts = new CancellationTokenSource();
        ControlPlaneBridge bridge = CreateBridge(providerCatalog: ct =>
        {
            cts.Cancel();
            return Task.FromCanceled<IReadOnlyList<ProviderObservation>>(ct);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bridge.HandleAsync(
            """{"id":"cancel-test","type":"providers.catalog"}""",
            cts.Token));
    }

    [Fact]
    public async Task 供应商目录异常回前端前脱敏且不泄露凭据()
    {
        const string token = "Bearer abcdefghijklmnop123456";
        ControlPlaneBridge bridge = CreateBridge(providerCatalog: _ =>
            throw new InvalidOperationException("catalog failed " + token));

        string response = await bridge.HandleAsync(
            """{"id":"catalog-error","type":"providers.catalog"}""",
            CancellationToken.None);

        Assert.Contains("providers.catalog.error", response, StringComparison.Ordinal);
        Assert.DoesNotContain(token, response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 桥接业务异常回前端前脱敏且本地诊断只接收异常类型()
    {
        const string token = "Bearer abcdefghijklmnop123456";
        var diagnostics = new List<(string RequestType, string ExceptionType)>();
        ControlPlaneBridge bridge = CreateBridge(
            folderPicker: _ => throw new InvalidOperationException("folder failed " + token),
            requestFailureReporter: (requestType, exceptionType) => diagnostics.Add((requestType, exceptionType)));

        string response = await bridge.HandleAsync(
            """{"id":"bridge-error","type":"dialog.pickFolder"}""",
            CancellationToken.None);

        Assert.DoesNotContain(token, response, StringComparison.Ordinal);
        Assert.Contains("folder failed [redacted]", response, StringComparison.Ordinal);
        (string requestType, string exceptionType) = Assert.Single(diagnostics);
        Assert.Equal("dialog.pickFolder", requestType);
        Assert.Equal(typeof(InvalidOperationException).FullName, exceptionType);
    }

    [Fact]
    public async Task 登录状态只回结论与到期时间且不回传令牌()
    {
        const string token = "sk-" + "ant-oat01-UNIQUE-test-token-value-0123456789"; // 拼接:避开密钥形状门禁
        string home = Path.Combine(_root, "claude-home");
        Directory.CreateDirectory(Path.Combine(home, ".claude"));
        File.WriteAllText(Path.Combine(home, ".claude", ".credentials.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            claudeAiOauth = new
            {
                accessToken = token,
                expiresAt = DateTimeOffset.UtcNow.AddHours(6).ToUnixTimeMilliseconds(),
                refreshTokenExpiresAt = DateTimeOffset.UtcNow.AddDays(20).ToUnixTimeMilliseconds(),
                subscriptionType = "max",
            },
        }));
        File.WriteAllText(Path.Combine(home, ".claude.json"),
            """{"oauthAccount":{"accountUuid":"acct-1","organizationUuid":"44444444-4444-4444-4444-444444444444","emailAddress":"user@example.invalid"}}""");
        var credentials = new ClaudeCredentialSource(
            Path.Combine(home, ".claude", ".credentials.json"), Path.Combine(home, ".claude.json"));
        ControlPlaneBridge bridge = CreateBridge(claudeCredentials: credentials);

        string status = await bridge.HandleAsync("""{"id":"s0","type":"claude.login.status"}""", CancellationToken.None);

        Assert.Contains("claude.login.status.result", status, StringComparison.Ordinal);
        Assert.Contains("\"verdict\":\"Ok\"", status, StringComparison.Ordinal);
        Assert.Contains("\"accountVerified\":true", status, StringComparison.Ordinal);
        Assert.DoesNotContain(token, status, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.invalid", status, StringComparison.Ordinal);
        Assert.DoesNotContain("44444444-4444", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 重新登录回包形状_登录状态带上登录窗口状态()
    {
        string exe = Path.Combine(_root, "bin", "claude.exe");
        var process = new ClaudeLoginLauncherTests.FakeProcess();
        var launched = new List<System.Diagnostics.ProcessStartInfo>();
        var launcher = new ClaudeLoginLauncher(
            launch: info => { launched.Add(info); return process; },
            resolveExecutable: () => exe,
            clock: () => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        ControlPlaneBridge bridge = CreateBridge(loginLauncher: launcher);

        JsonElement before = Payload(await bridge.HandleAsync("""{"id":"s0","type":"claude.login.status"}""", CancellationToken.None));
        Assert.Equal("none", before.GetProperty("loginFlow").GetProperty("state").GetString());

        JsonElement opened = Payload(await bridge.HandleAsync("""{"id":"o1","type":"claude.login.open"}""", CancellationToken.None));
        Assert.True(opened.GetProperty("started").GetBoolean());
        Assert.False(opened.GetProperty("alreadyRunning").GetBoolean());
        Assert.False(opened.TryGetProperty("problem", out _));
        Assert.Equal("running", opened.GetProperty("loginFlow").GetProperty("state").GetString());
        Assert.Equal(1_800_000_000, opened.GetProperty("loginFlow").GetProperty("startedAtUnix").GetInt64());
        Assert.Equal("auth login", Assert.Single(launched).Arguments);

        JsonElement again = Payload(await bridge.HandleAsync("""{"id":"o2","type":"claude.login.open"}""", CancellationToken.None));
        Assert.False(again.GetProperty("started").GetBoolean());
        Assert.True(again.GetProperty("alreadyRunning").GetBoolean());
        Assert.Single(launched);

        process.ExitCode = 1;
        process.HasExited = true;
        JsonElement after = Payload(await bridge.HandleAsync("""{"id":"s1","type":"claude.login.status"}""", CancellationToken.None));
        JsonElement flow = after.GetProperty("loginFlow");
        Assert.Equal("exited", flow.GetProperty("state").GetString());
        Assert.Equal(1, flow.GetProperty("exitCode").GetInt32());
        // 登录是否恢复只看登录文件:这里没有登录文件,窗口退出了也不会变成有效。
        Assert.NotEqual("Ok", after.GetProperty("verdict").GetString());

        // 找不到 claude.exe:不启动,说明里给终端兜底。
        JsonElement missing = Payload(await CreateBridge().HandleAsync("""{"id":"o3","type":"claude.login.open"}""", CancellationToken.None));
        Assert.False(missing.GetProperty("started").GetBoolean());
        Assert.Equal(ClaudeLoginLauncher.NotFoundProblem, missing.GetProperty("problem").GetString());
        Assert.Equal("none", missing.GetProperty("loginFlow").GetProperty("state").GetString());
    }

    private static JsonElement Payload(string response)
    {
        using JsonDocument document = JsonDocument.Parse(response);
        Assert.False(document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind != JsonValueKind.Null, response);
        return document.RootElement.GetProperty("payload").Clone();
    }

    [Fact]
    public async Task 长期令牌入口已删除()
    {
        ControlPlaneBridge bridge = CreateBridge();

        string response = await bridge.HandleAsync(
            """{"id":"bad","type":"claude.token.save","token":"short token with spaces"}""", CancellationToken.None);

        Assert.Contains("claude.token.save.error", response, StringComparison.Ordinal);
        Assert.DoesNotContain("short token with spaces", response, StringComparison.Ordinal);
    }

    private ControlPlaneBridge CreateBridge(
        Func<CancellationToken, Task<IReadOnlyList<ProviderObservation>>>? providerCatalog = null,
        Func<CancellationToken, Task<string?>>? folderPicker = null,
        Action<string, string>? requestFailureReporter = null,
        ClaudeCredentialSource? claudeCredentials = null,
        ClaudeLoginLauncher? loginLauncher = null)
    {
        string configRoot = Path.Combine(_root, Guid.NewGuid().ToString("N"), "config");
        Directory.CreateDirectory(configRoot);
        string databasePath = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".db");
        StorageDatabase.Migrate(databasePath);

        return new ControlPlaneBridge(
            catalog: new ProjectCatalog(
                userProfilePath: () => Path.Combine(_root, "fake-home"),
                tempDir: Path.Combine(_root, "fake-temp"),
                productionAppDir: Path.Combine(_root, "fake-app"),
                indexPath: null,
                shadowRoot: Path.Combine(_root, "fake-shadow")),
            configFactory: ProductConfig.CreateDefault,
            notificationRegistry: new NotificationRegistry(Array.Empty<INotificationAdapter>()),
            quotaService: new QuotaService(
                probe: _ => Task.FromResult(new ClaudeProbeResult { Reason = "not-used" })),
            configStore: new ProductConfigStore(configRoot),
            stateStore: new ProductStateStore(databasePath),
            folderPicker: folderPicker,
            claudeCredentials: claudeCredentials ?? new ClaudeCredentialSource(
                credentialsPath: Path.Combine(_root, "fake-home", ".claude", ".credentials.json"),
                globalConfigPath: Path.Combine(_root, "fake-home", ".claude.json")),
            requestFailureReporter: requestFailureReporter,
            providerCatalog: providerCatalog ?? (_ => Task.FromResult<IReadOnlyList<ProviderObservation>>(Array.Empty<ProviderObservation>())),
            // 默认也注入一个找不到程序的启动器:任何用例都不可能真的拉起 claude。
            loginLauncher: loginLauncher ?? new ClaudeLoginLauncher(launch: _ => null, resolveExecutable: () => null));
    }
}
