using System.Collections;

namespace AiResume.Core;

/// <summary>
/// 常驻进程(Worker、控制面)的环境只认用户自己的配置。
///
/// Claude Code 与 Claude 桌面端会给它拉起的子进程注入一整套会话专属变量:CLAUDECODE、CLAUDE_CODE_HOST_SESSION_ID、
/// 会话 ID 与消息令牌、指向桌面端本地代理的 ANTHROPIC_BASE_URL、MCP 连接参数……从某个 Claude 会话里执行 install
/// (或在那里手动启动)时,新 Worker 会把它们整套继承下来,续跑执行器据此判定「路由或认证模式不能固定」而拒绝启动:
/// 界面说会续跑,实际一次也起不来(2026-11-03 实证,Worker 由桌面会话里的 install 拉起)。
///
/// 这里把这几族变量对齐到用户与系统在注册表里配置的值:注册表里有的取注册表的值(用户级优先),没有的一律删掉。
/// 开机时由计划任务或启动项拉起本来就是这份环境。只管会影响续跑路由、认证与子进程行为的这些变量,不是整份环境的复刻
/// (PATH 等照旧继承);install 优先用不继承调用者环境的方式启动 Worker,这里是直接启动时的兜底。
/// 只返回变量名给日志用,值(可能含令牌)绝不外露。
/// </summary>
public static class SessionEnvironment
{
    private static readonly string[] Families = ["CLAUDE", "ANTHROPIC_", "MCP_", "AI_AGENT"];

    // 不带前缀、但同样是桌面会话注入并会改变子进程 claude 行为的变量(2026-11-03 本机 env 实测)。
    private static readonly string[] ExactNames =
    [
        "API_TIMEOUT_MS", "BAGGAGE", "SENTRY-TRACE", "DISABLE_AUTOUPDATER", "DISABLE_MICROCOMPACT", "NODE_USE_SYSTEM_CA", "USE_LOCAL_OAUTH", "USE_STAGING_OAUTH",
    ];

    public static bool IsSessionFamily(string name) =>
        Families.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
        ExactNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 要改的变量:值为 null 表示删除。<paramref name="current"/> 是本进程环境,<paramref name="configured"/>
    /// 是注册表里配置的同族变量(已按用户优先合并、已展开)。
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Plan(
        IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> configured)
    {
        var changes = new List<KeyValuePair<string, string?>>();
        foreach ((string name, string value) in current)
        {
            if (!IsSessionFamily(name)) continue;
            string? want = configured.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
            if (want is null) changes.Add(new(name, null));
            else if (!string.Equals(want, value, StringComparison.Ordinal)) changes.Add(new(name, want));
        }

        foreach ((string name, string value) in configured)
        {
            if (IsSessionFamily(name) && !current.Keys.Any(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)))
            {
                changes.Add(new(name, value));
            }
        }

        return changes;
    }

    /// <summary>
    /// 对齐本进程环境;返回删掉或改写的变量名(不含值)。读不出注册表时什么都不改,原样返回空:
    /// 宁可让执行器照旧拒绝,也不凭猜测删改用户配置。
    /// </summary>
    public static IReadOnlyList<string> AlignToUserConfiguration()
    {
        Dictionary<string, string> configured;
        try
        {
            configured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // 先机器级再用户级:同名时用户级覆盖,与登录时生成环境块的顺序一致。
            foreach (EnvironmentVariableTarget target in new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User })
            {
                foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables(target))
                {
                    if (entry.Key is string name && IsSessionFamily(name) && entry.Value is string value)
                    {
                        // .NET 读注册表时已经展开了 REG_EXPAND_SZ;这里再展开会把 REG_SZ 里字面的 %X% 也改掉。
                        configured[name] = value;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }

        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value) current[name] = value;
        }

        IReadOnlyList<KeyValuePair<string, string?>> changes = Plan(current, configured);
        foreach ((string name, string? value) in changes)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        return changes.Select(change => change.Key).ToArray();
    }
}
