using AiResume.Gui;
using System.Text.Json;
using Xunit;

namespace AiResume.Tests;

public sealed class ControlPlaneBridgeDemoTests
{
    [Theory]
    [InlineData("projects.list")]
    [InlineData("quota.get")]
    [InlineData("providers.catalog")]
    [InlineData("claude.login.status")]
    [InlineData("claude.login.open")]
    [InlineData("arm.get")]
    [InlineData("arm.preview")]
    [InlineData("notifications.list")]
    [InlineData("notify.channel")]
    [InlineData("notify.check")]
    [InlineData("notify.recipient.detect")]
    [InlineData("notify.recipient.resolve")]
    [InlineData("app.info")]
    [InlineData("budget.get")]
    [InlineData("budget.setMode")]
    public async Task 截图模式只返回合成数据(string type)
    {
        var bridge = new ControlPlaneBridge(demoMode: true);

        string response = await bridge.HandleAsync($$"""{"id":"demo","type":"{{type}}"}""", CancellationToken.None);

        Assert.DoesNotContain(Environment.UserName, response, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), response,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".error", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 截图模式点重新登录不启动任何进程()
    {
        int launches = 0, resolves = 0;
        var launcher = new ClaudeLoginLauncher(
            launch: _ => { launches++; return null; },
            resolveExecutable: () => { resolves++; return @"D:\Demo\claude.exe"; });
        var bridge = new ControlPlaneBridge(demoMode: true, loginLauncher: launcher);

        string response = await bridge.HandleAsync(
            """{"id":"demo-login","type":"claude.login.open"}""",
            CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(response);
        Assert.Equal("claude.login.open.result", document.RootElement.GetProperty("type").GetString());
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.False(payload.GetProperty("started").GetBoolean());
        Assert.False(payload.GetProperty("alreadyRunning").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("problem").GetString()));
        Assert.Equal("none", payload.GetProperty("loginFlow").GetProperty("state").GetString());
        Assert.Equal(0, launches);
        Assert.Equal(0, resolves);
    }

    [Fact]
    public async Task 截图额度区分Scoped聚合与未归因限流()
    {
        var bridge = new ControlPlaneBridge(demoMode: true);

        string response = await bridge.HandleAsync(
            """{"id":"demo-quota","type":"quota.get"}""",
            CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(response);
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.True(payload.GetProperty("limitReached").GetBoolean());
        Assert.False(payload.GetProperty("unattributedLimitReached").GetBoolean());
        Assert.True(payload.GetProperty("globalHasCurrentData").GetBoolean());
        Assert.False(payload.GetProperty("globalHasCarried").GetBoolean());
        Assert.False(payload.GetProperty("globalLimitReached").GetBoolean());
    }

    [Fact]
    public async Task 截图模式续跑状态包含可显示语义()
    {
        var bridge = new ControlPlaneBridge(demoMode: true);

        string response = await bridge.HandleAsync(
            """{"id":"demo-arm","type":"arm.get"}""",
            CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(response);
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.Equal("claude-fable-5-1", payload.GetProperty("resumeModel").GetString());
        JsonElement[] statuses = payload
            .GetProperty("projectStatus")
            .EnumerateArray()
            .ToArray();

        Assert.NotEmpty(statuses);
        Assert.All(statuses, status =>
        {
            Assert.Equal("limited", status.GetProperty("status").GetString());
            Assert.Equal("waiting", status.GetProperty("category").GetString());
            Assert.Equal("等额度", status.GetProperty("text").GetString());
        });
    }
}
