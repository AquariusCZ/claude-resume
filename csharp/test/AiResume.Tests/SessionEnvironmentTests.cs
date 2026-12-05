using AiResume.Core;
using Xunit;

namespace AiResume.Tests;

/// <summary>常驻进程丢掉父会话注入的 Claude 变量、只留用户与系统配置的。只测纯函数,不改本测试进程的环境。</summary>
public sealed class SessionEnvironmentTests
{
    [Fact]
    public void 会话注入的变量删掉_注册表里配置的保留或改回_别的变量不动()
    {
        // 名字照桌面会话里实际注入的那批变量取(2026-11-03 本机 env 实测),值是合成的。
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CLAUDECODE"] = "1",
            ["CLAUDE_CODE_HOST_SESSION_ID"] = "synthetic",
            ["CLAUDE_CODE_MESSAGING_TOKEN"] = "synthetic",
            ["ANTHROPIC_BASE_URL"] = "http://127.0.0.1:1/",
            ["MCP_CONNECTION_NONBLOCKING"] = "1",
            ["AI_AGENT"] = "synthetic",
            ["USE_STAGING_OAUTH"] = "synthetic",
            ["API_TIMEOUT_MS"] = "synthetic",
            ["CLAUDE_CODE_LOCAL_BINARY"] = @"C:\b\claude.exe",
            ["CLAUDE_CONFIG_DIR"] = @"D:\session-root",
            ["PATH"] = @"C:\Windows",
            ["HTTPS_PROXY"] = "http://127.0.0.1:10808",
        };
        var configured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CLAUDE_CODE_LOCAL_BINARY"] = @"C:\b\claude.exe",
            ["CLAUDE_CONFIG_DIR"] = @"D:\user-root",
            ["ANTHROPIC_MODEL"] = "claude-opus-5-5",
        };

        Dictionary<string, string?> plan = SessionEnvironment.Plan(current, configured)
            .ToDictionary(change => change.Key, change => change.Value, StringComparer.OrdinalIgnoreCase);

        foreach (string injected in new[] { "CLAUDECODE", "CLAUDE_CODE_HOST_SESSION_ID", "CLAUDE_CODE_MESSAGING_TOKEN", "ANTHROPIC_BASE_URL", "MCP_CONNECTION_NONBLOCKING", "AI_AGENT", "USE_STAGING_OAUTH", "API_TIMEOUT_MS" })
        {
            Assert.True(plan.TryGetValue(injected, out string? value) && value is null, injected + " 应被删掉");
        }

        // 会话改过的用户配置改回注册表的值;注册表里有、进程里缺的补上;值一样的不动
        Assert.Equal(@"D:\user-root", plan["CLAUDE_CONFIG_DIR"]);
        Assert.Equal("claude-opus-5-5", plan["ANTHROPIC_MODEL"]);
        Assert.False(plan.ContainsKey("CLAUDE_CODE_LOCAL_BINARY"));
        // 不是这几族的变量(PATH、代理)一概不碰
        Assert.False(plan.ContainsKey("PATH"));
        Assert.False(plan.ContainsKey("HTTPS_PROXY"));
        Assert.Equal(10, plan.Count);
    }

    [Fact]
    public void 变量族按前缀且不分大小写()
    {
        Assert.True(SessionEnvironment.IsSessionFamily("claude_code_entrypoint"));
        Assert.True(SessionEnvironment.IsSessionFamily("Anthropic_Api_Key"));
        Assert.False(SessionEnvironment.IsSessionFamily("PATH"));
        Assert.False(SessionEnvironment.IsSessionFamily("AIRESUME_SHADOW_DIR"));
    }
}
