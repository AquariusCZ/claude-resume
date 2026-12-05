using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AiResume.Core;
using AiResume.Gui;
using AiResume.Storage;
using AiResume.Worker.Products;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AiResume.Tests;

[Collection(SqliteCollection.Name)]
public class ControlPlaneBridgeProjectsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _configDir;
    private readonly string _dbPath;
    private readonly string _fakeHome;
    private readonly string _systemp;
    private readonly string _prodApp;
    private readonly string _shadowRoot;

    public ControlPlaneBridgeProjectsTests()
    {
        // 创建临时目录,避免触碰真实用户目录与 shadow 根
        _tempRoot = TestTemp.NewDir("AiResumeTests");
        _configDir = Path.Combine(_tempRoot, "config");
        _fakeHome = Path.Combine(_tempRoot, "fakehome");
        _systemp = Path.Combine(_tempRoot, "systemp");
        _prodApp = Path.Combine(_tempRoot, "prodapp");
        _shadowRoot = Path.Combine(_tempRoot, "shadow");

        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(_fakeHome);
        Directory.CreateDirectory(_systemp);
        Directory.CreateDirectory(_prodApp);
        Directory.CreateDirectory(_shadowRoot);

        _dbPath = Path.Combine(_tempRoot, "state.db");

        // 必须先建表,否则 Load/Save 会抛 SQLite no such table
        AiResume.Storage.StorageDatabase.Migrate(_dbPath);
    }

    public void Dispose()
    {
        // 清理 SQLite 连接池,避免文件被占用
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // 清理失败不阻塞测试
        }
    }

    /// <summary>
    /// 构造被测桥。必须注入 catalog(不能传 null),否则默认 catalog 会去扫真实的
    /// %USERPROFILE%\.claude\projects——测试红线禁止触碰真实用户目录。
    /// configFactory 传 null,让实现走默认值 ()=>configStore.Load(),正是被测行为。
    /// </summary>
    private ControlPlaneBridge CreateBridge()
    {
        var catalog = new ProjectCatalog(
            userProfilePath: () => _fakeHome,
            tempDir: _systemp,
            productionAppDir: _prodApp,
            indexPath: null,
            shadowRoot: _shadowRoot);

        return new ControlPlaneBridge(
            catalog: catalog,
            configFactory: null,
            notificationRegistry: null,
            quotaService: null,
            configStore: new ProductConfigStore(_configDir),
            stateStore: new ProductStateStore(_dbPath));
    }

    /// <summary>
    /// 构造被测桥,可注入 folderPicker。
    /// </summary>
    private ControlPlaneBridge CreateBridge(Func<CancellationToken, Task<string?>>? folderPicker)
    {
        var catalog = new ProjectCatalog(
            userProfilePath: () => _fakeHome,
            tempDir: _systemp,
            productionAppDir: _prodApp,
            indexPath: null,
            shadowRoot: _shadowRoot);

        return new ControlPlaneBridge(
            catalog: catalog,
            configFactory: null,
            notificationRegistry: null,
            quotaService: null,
            configStore: new ProductConfigStore(_configDir),
            stateStore: new ProductStateStore(_dbPath),
            folderPicker: folderPicker);
    }

    /// <summary>
    /// 把字符串转义成可直接嵌进 JSON 字面量的形式。
    /// Windows 路径里的反斜杠不转义会让请求 JSON 直接解析失败(实测踩到:
    /// C:\proj\lpha 里的 \p 被当成非法转义符)。
    /// </summary>
    private static string J(string raw) => System.Text.Json.JsonEncodedText.Encode(raw).ToString();

    private static JsonElement GetPayload(string responseJson)
    {
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        // 先把 error 摊开:否则拿不到 payload 时只会看到一个 KeyNotFoundException,
        // 真正的失败原因被吞掉,排查要多花一轮。
        if (doc.RootElement.TryGetProperty("error", out JsonElement err) && err.ValueKind == JsonValueKind.String)
        {
            Assert.Fail("期望成功应答,实际返回 error:" + err.GetString());
        }

        return doc.RootElement.GetProperty("payload").Clone();
    }

    private static string GetType(string responseJson)
    {
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        return doc.RootElement.GetProperty("type").GetString() ?? string.Empty;
    }

    private static string GetError(string responseJson)
    {
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        return doc.RootElement.TryGetProperty("error", out JsonElement errEl)
            ? errEl.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string GetId(string responseJson)
    {
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        return doc.RootElement.GetProperty("id").GetString() ?? string.Empty;
    }

    /// <summary>从 payload 中提取 items 的 path 列表。</summary>
    private static List<string> GetItemPaths(JsonElement payload)
    {
        return payload.GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("path").GetString() ?? string.Empty)
            .ToList();
    }

    /// <summary>从 payload 中提取 hidden 的 path 列表。</summary>
    private static List<string> GetHiddenPaths(JsonElement payload)
    {
        return payload.GetProperty("hidden").EnumerateArray()
            .Select(e => e.GetProperty("path").GetString() ?? string.Empty)
            .ToList();
    }

    /// <summary>判断 payload.items 中是否存在指定路径且 isCustom 为 true。</summary>
    private static bool HasCustomItem(JsonElement payload, string path)
    {
        return payload.GetProperty("items").EnumerateArray()
            .Any(e => string.Equals(e.GetProperty("path").GetString(), path, StringComparison.OrdinalIgnoreCase)
                      && e.GetProperty("isCustom").GetBoolean());
    }

    /// <summary>判断 payload.items 中是否存在指定路径(不关心 isCustom)。</summary>
    private static bool HasItem(JsonElement payload, string path)
    {
        return payload.GetProperty("items").EnumerateArray()
            .Any(e => string.Equals(e.GetProperty("path").GetString(), path, StringComparison.OrdinalIgnoreCase));
    }

    // ==================== 添加 ====================

    [Fact]
    public async Task Add_写入CustomProjects并出现在列表里()
    {
        // Arrange
        string projectDir = Path.Combine(_tempRoot, "proj_add_1");
        Directory.CreateDirectory(projectDir);
        var bridge = CreateBridge();
        string request = $$"""{"id":"1","type":"projects.add","path":"{{J(projectDir)}}"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert: 应答形状
        Assert.Equal("projects.add.result", GetType(response));
        Assert.Equal("1", GetId(response));
        Assert.Empty(GetError(response));
        JsonElement payload = GetPayload(response);
        Assert.True(HasCustomItem(payload, projectDir), "items 应包含刚添加的路径且 isCustom==true");

        // Assert: 持久化到磁盘
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Contains(config.CustomProjects, c => string.Equals(c.Path, projectDir, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Add_重复添加不产生重复项()
    {
        // Arrange
        string projectDir = Path.Combine(_tempRoot, "proj_add_2");
        Directory.CreateDirectory(projectDir);
        var bridge = CreateBridge();
        string request = $$"""{"id":"2","type":"projects.add","path":"{{J(projectDir)}}"}""";

        // Act: 连加两次
        await bridge.HandleAsync(request, CancellationToken.None);
        string response2 = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert: 配置里只有一条
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Single(config.CustomProjects);

        // Assert: items 里也只有一条
        JsonElement payload = GetPayload(response2);
        var matching = payload.GetProperty("items").EnumerateArray()
            .Where(e => string.Equals(e.GetProperty("path").GetString(), projectDir, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(matching);
    }

    [Fact]
    public async Task Add_目录不存在时返回error且不写配置()
    {
        // Arrange
        string missingDir = Path.Combine(_tempRoot, "does_not_exist");
        var bridge = CreateBridge();
        string request = $$"""{"id":"3","type":"projects.add","path":"{{J(missingDir)}}"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("projects.add.error", GetType(response));
        Assert.False(string.IsNullOrEmpty(GetError(response)));

        // 配置未被写入
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Empty(config.CustomProjects);
    }

    [Fact]
    public async Task Add_保留区目录被拒绝()
    {
        // Arrange: 用 productionAppDir 下的真实子目录
        string reservedDir = Path.Combine(_prodApp, "sub");
        Directory.CreateDirectory(reservedDir);
        var bridge = CreateBridge();
        string request = $$"""{"id":"4","type":"projects.add","path":"{{J(reservedDir)}}"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("projects.add.error", GetType(response));
        Assert.False(string.IsNullOrEmpty(GetError(response)));

        // 配置未被写入
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Empty(config.CustomProjects);
    }

    [Fact]
    public async Task Add_能把先前移除的项目恢复回来()
    {
        // Arrange
        string projectDir = Path.Combine(_tempRoot, "proj_add_5");
        Directory.CreateDirectory(projectDir);
        var bridge = CreateBridge();

        // 先移除
        string removeRequest = $$"""{"id":"5a","type":"projects.remove","path":"{{J(projectDir)}}"}""";
        await bridge.HandleAsync(removeRequest, CancellationToken.None);

        // Act: 再添加同一路径
        string addRequest = $$"""{"id":"5b","type":"projects.add","path":"{{J(projectDir)}}"}""";
        string response = await bridge.HandleAsync(addRequest, CancellationToken.None);

        // Assert: 应答里能看到它
        Assert.Equal("projects.add.result", GetType(response));
        JsonElement payload = GetPayload(response);
        Assert.True(HasCustomItem(payload, projectDir), "items 应包含恢复的项目");

        // Assert: 磁盘上 HiddenProjects 不含它、CustomProjects 含它
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.DoesNotContain(config.HiddenProjects, h => string.Equals(h, projectDir, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(config.CustomProjects, c => string.Equals(c.Path, projectDir, StringComparison.OrdinalIgnoreCase));
    }

    // ==================== 移除 ====================

    [Fact]
    public async Task Remove_把自定义项目移出列表并写入HiddenProjects()
    {
        // Arrange
        string projectDir = Path.Combine(_tempRoot, "proj_remove_1");
        Directory.CreateDirectory(projectDir);
        var bridge = CreateBridge();

        // 先添加
        string addRequest = $$"""{"id":"6a","type":"projects.add","path":"{{J(projectDir)}}"}""";
        await bridge.HandleAsync(addRequest, CancellationToken.None);

        // Act: 再移除
        string removeRequest = $$"""{"id":"6b","type":"projects.remove","path":"{{J(projectDir)}}"}""";
        string response = await bridge.HandleAsync(removeRequest, CancellationToken.None);

        // Assert: 应答形状
        Assert.Equal("projects.remove.result", GetType(response));
        JsonElement payload = GetPayload(response);
        Assert.False(HasItem(payload, projectDir), "items 不应包含已移除的项目");
        Assert.Contains(GetHiddenPaths(payload), h => string.Equals(h, projectDir, StringComparison.OrdinalIgnoreCase));

        // Assert: 磁盘持久化
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Empty(config.CustomProjects);
        Assert.Contains(config.HiddenProjects, h => string.Equals(h, projectDir, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Remove_同时把项目移出Selected()
    {
        // Arrange: 手工写一份含 Selected=[p1,p2]、Armed=true 的配置
        string p1 = Path.Combine(_tempRoot, "proj_remove_2a");
        string p2 = Path.Combine(_tempRoot, "proj_remove_2b");
        Directory.CreateDirectory(p1);
        Directory.CreateDirectory(p2);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            Armed = true,
            ArmCycleId = "abc",
            Selected = new List<ProjectRef>
            {
                new() { Name = Path.GetFileName(p1), Path = p1 },
                new() { Name = Path.GetFileName(p2), Path = p2 }
            }
        });

        var bridge = CreateBridge();

        // Act: 移除 p1
        string removeRequest = $$"""{"id":"7","type":"projects.remove","path":"{{J(p1)}}"}""";
        string response = await bridge.HandleAsync(removeRequest, CancellationToken.None);

        // Assert: 应答成功
        Assert.Equal("projects.remove.result", GetType(response));

        // Assert: 磁盘 Selected 只剩 p2,Armed 仍为 true,cycleId 不变
        ProductConfig config = configStore.Load();
        Assert.Single(config.Selected);
        Assert.Equal(p2, config.Selected[0].Path, ignoreCase: true);
        Assert.True(config.Armed);
        Assert.Equal("abc", config.ArmCycleId);
    }

    [Fact]
    public async Task Remove_最后一个已开启续跑项目时连带停止续跑()
    {
        // Arrange: 手工写一份含 Selected=[p1]、Armed=true 的配置
        string p1 = Path.Combine(_tempRoot, "proj_remove_3");
        Directory.CreateDirectory(p1);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            Armed = true,
            ArmCycleId = "abc",
            Selected = new List<ProjectRef>
            {
                new() { Name = Path.GetFileName(p1), Path = p1 }
            }
        });

        var bridge = CreateBridge();

        // Act: 移除 p1
        string removeRequest = $$"""{"id":"8","type":"projects.remove","path":"{{J(p1)}}"}""";
        string response = await bridge.HandleAsync(removeRequest, CancellationToken.None);

        // Assert: 应答成功
        Assert.Equal("projects.remove.result", GetType(response));

        // Assert: 磁盘 Selected 为空、Armed=false、cycleId 为空串
        ProductConfig config = configStore.Load();
        Assert.Empty(config.Selected);
        Assert.False(config.Armed);
        Assert.Equal(string.Empty, config.ArmCycleId);
    }

    [Fact]
    public async Task Remove_重复移除是幂等的()
    {
        // Arrange
        string projectDir = Path.Combine(_tempRoot, "proj_remove_4");
        Directory.CreateDirectory(projectDir);
        var bridge = CreateBridge();
        string removeRequest = $$"""{"id":"9","type":"projects.remove","path":"{{J(projectDir)}}"}""";

        // Act: 移除两次
        await bridge.HandleAsync(removeRequest, CancellationToken.None);
        string response2 = await bridge.HandleAsync(removeRequest, CancellationToken.None);

        // Assert: HiddenProjects 里该路径只出现一次
        Assert.Equal("projects.remove.result", GetType(response2));
        var configStore = new ProductConfigStore(_configDir);
        ProductConfig config = configStore.Load();
        Assert.Single(config.HiddenProjects, h => string.Equals(h, projectDir, StringComparison.OrdinalIgnoreCase));
    }

    // ==================== 恢复 ====================

    [Fact]
    public async Task Restore_单个路径只恢复该项()
    {
        // Arrange: 先隐藏两个
        string p1 = Path.Combine(_tempRoot, "proj_restore_1a");
        string p2 = Path.Combine(_tempRoot, "proj_restore_1b");
        Directory.CreateDirectory(p1);
        Directory.CreateDirectory(p2);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            HiddenProjects = new List<string> { p1, p2 }
        });

        var bridge = CreateBridge();

        // Act: 只恢复 p1
        string request = $$"""{"id":"10","type":"projects.restore","path":"{{J(p1)}}"}""";
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert: 应答成功,hidden 只剩 p2
        Assert.Equal("projects.restore.result", GetType(response));
        JsonElement payload = GetPayload(response);
        var hiddenPaths = GetHiddenPaths(payload);
        Assert.DoesNotContain(hiddenPaths, h => string.Equals(h, p1, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(hiddenPaths, h => string.Equals(h, p2, StringComparison.OrdinalIgnoreCase));

        // Assert: 磁盘 HiddenProjects 只剩 p2
        ProductConfig config = configStore.Load();
        Assert.Single(config.HiddenProjects);
        Assert.Equal(p2, config.HiddenProjects[0], ignoreCase: true);
    }

    [Fact]
    public async Task Restore_不带path时全部恢复()
    {
        // Arrange: 先隐藏两个
        string p1 = Path.Combine(_tempRoot, "proj_restore_2a");
        string p2 = Path.Combine(_tempRoot, "proj_restore_2b");
        Directory.CreateDirectory(p1);
        Directory.CreateDirectory(p2);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            HiddenProjects = new List<string> { p1, p2 }
        });

        var bridge = CreateBridge();

        // Act: 不带 path 全部恢复
        string request = """{"id":"11","type":"projects.restore"}""";
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert: 应答成功,hidden 为空
        Assert.Equal("projects.restore.result", GetType(response));
        JsonElement payload = GetPayload(response);
        Assert.Empty(GetHiddenPaths(payload));

        // Assert: 磁盘 HiddenProjects 为空
        ProductConfig config = configStore.Load();
        Assert.Empty(config.HiddenProjects);
    }

    // ==================== 列表读回 ====================

    [Fact]
    public async Task List_开窗时读回持久化的自定义项目()
    {
        // Arrange: 直接写配置,含 CustomProjects=[真实临时目录]
        string projectDir = Path.Combine(_tempRoot, "proj_list_1");
        Directory.CreateDirectory(projectDir);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            CustomProjects = new List<ProjectRef>
            {
                new() { Name = Path.GetFileName(projectDir), Path = projectDir }
            }
        });

        // Act: 新建 bridge 实例(模拟重开窗口)
        var bridge = CreateBridge();
        string request = """{"id":"12","type":"projects.list"}""";
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("projects.list.result", GetType(response));
        JsonElement payload = GetPayload(response);
        Assert.True(HasCustomItem(payload, projectDir), "items 应包含持久化的自定义项目");
    }

    [Fact]
    public async Task List_持久化的HiddenProjects会出现在hidden字段里()
    {
        // Arrange: 直接写配置,含 HiddenProjects
        string hiddenDir = Path.Combine(_tempRoot, "proj_list_2");
        Directory.CreateDirectory(hiddenDir);

        var configStore = new ProductConfigStore(_configDir);
        configStore.Save(new ProductConfig
        {
            HiddenProjects = new List<string> { hiddenDir }
        });

        // Act: 新建 bridge 实例(模拟重开窗口)
        var bridge = CreateBridge();
        string request = """{"id":"13","type":"projects.list"}""";
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("projects.list.result", GetType(response));
        JsonElement payload = GetPayload(response);
        Assert.Contains(GetHiddenPaths(payload), h => string.Equals(h, hiddenDir, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>在假 Claude 配置根下写一份会话转录:首行带 cwd,其后是给定的元数据行。返回转录路径。</summary>
    private static string WriteTranscript(string claudeRoot, string folder, string sessionId, string cwd, params string[] lines)
    {
        string dir = Path.Combine(claudeRoot, "projects", folder);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, sessionId + ".jsonl");
        string head = JsonSerializer.Serialize(new { type = "user", cwd, sessionId, message = new { role = "user", content = "x" } });
        File.WriteAllText(path, string.Join("\n", new[] { head }.Concat(lines)) + "\n");
        return path;
    }

    [Fact]
    public async Task List_临时工作区附上会话名_没有名字不附_普通项目不读会话名()
    {
        // Arrange: 假用户目录下的 Claude 会话(测试红线:不碰真实 ~/.claude)。
        string claudeRoot = Path.Combine(_fakeHome, ".claude");
        string workspaces = Path.Combine(_tempRoot, "Claude-Data", "claude_x", "scratch-workspaces", "g1", "g2");
        string named = Path.Combine(workspaces, "scratch-2026-10-28-f22194");
        string untitled = Path.Combine(workspaces, "scratch-2026-10-29-03a48e");
        string normal = Path.Combine(_tempRoot, "ledger-api");
        foreach (string dir in new[] { named, untitled, normal })
        {
            Directory.CreateDirectory(dir);
        }

        const string namedSession = "11111111-1111-1111-1111-111111111111";
        WriteTranscript(claudeRoot, "C--scratch-a", namedSession, named,
            """{"type":"custom-title","customTitle":"旧标题","sessionId":"11111111-1111-1111-1111-111111111111"}""",
            """{"type":"custom-title","customTitle":"整理\n发布说明","sessionId":"11111111-1111-1111-1111-111111111111"}""");
        WriteTranscript(claudeRoot, "C--scratch-b", "22222222-2222-2222-2222-222222222222", untitled);
        WriteTranscript(claudeRoot, "C--ledger-api", "33333333-3333-3333-3333-333333333333", normal,
            """{"type":"custom-title","customTitle":"不该出现在应答里","sessionId":"33333333-3333-3333-3333-333333333333"}""");
        var bridge = CreateBridge();

        // Act
        string response = await bridge.HandleAsync("""{"id":"n1","type":"projects.list"}""", CancellationToken.None);
        JsonElement items = GetPayload(response).GetProperty("items");
        JsonElement Item(string path) => items.EnumerateArray()
            .Single(e => string.Equals(e.GetProperty("path").GetString(), path, StringComparison.OrdinalIgnoreCase));

        // Assert: 后端只给事实(目录名照旧、scratch 标记、清洗后的会话名),怎么显示由页面视图模型决定。
        Assert.Equal("scratch-2026-10-28-f22194", Item(named).GetProperty("name").GetString());
        Assert.True(Item(named).GetProperty("scratch").GetBoolean());
        Assert.Equal("整理 发布说明", Item(named).GetProperty("sessionName").GetString());
        Assert.True(Item(untitled).GetProperty("scratch").GetBoolean());
        Assert.False(Item(untitled).TryGetProperty("sessionName", out _), "没有名字时不附 sessionName,页面写「临时会话」");
        Assert.False(Item(normal).GetProperty("scratch").GetBoolean());
        Assert.False(Item(normal).TryGetProperty("sessionName", out _));
        Assert.DoesNotContain("不该出现在应答里", response, StringComparison.Ordinal);

        // 会话开着时进程登记里的名字(桌面端侧栏标题)优先,与飞书通知同一读法。
        Directory.CreateDirectory(Path.Combine(claudeRoot, "sessions"));
        File.WriteAllText(Path.Combine(claudeRoot, "sessions", "41440.json"),
            JsonSerializer.Serialize(new { pid = 41440, sessionId = namedSession, cwd = named, name = "通知文案重做", entrypoint = "claude-desktop" }));
        items = GetPayload(await bridge.HandleAsync("""{"id":"n2","type":"projects.list"}""", CancellationToken.None)).GetProperty("items");
        Assert.Equal("通知文案重做", Item(named).GetProperty("sessionName").GetString());
    }

    [Fact]
    public async Task 开启续跑的临时工作区用绑定会话自己的名字_不拿目录里最新会话的名字顶替()
    {
        // Arrange: 同一个临时工作区里有原会话(开启续跑时绑定)和后来 fork 出的会话(目录里最新)。
        string claudeRoot = Path.Combine(_fakeHome, ".claude");
        string scratch = Path.Combine(_tempRoot, "Claude-Data", "claude_x", "scratch-workspaces", "g1", "g2", "scratch-2026-10-28-f22194");
        string normal = Path.Combine(_tempRoot, "ledger-api");
        Directory.CreateDirectory(scratch);
        Directory.CreateDirectory(normal);
        const string bound = "11111111-1111-1111-1111-111111111111";
        string original = WriteTranscript(claudeRoot, "C--scratch", bound, scratch,
            """{"type":"custom-title","customTitle":"整理发布说明","sessionId":"11111111-1111-1111-1111-111111111111"}""");
        string fork = WriteTranscript(claudeRoot, "C--scratch", "22222222-2222-2222-2222-222222222222", scratch,
            """{"type":"custom-title","customTitle":"整理发布说明 (fork)","sessionId":"22222222-2222-2222-2222-222222222222"}""");
        WriteTranscript(claudeRoot, "C--ledger-api", "33333333-3333-3333-3333-333333333333", normal);
        File.SetLastWriteTimeUtc(original, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(fork, DateTime.UtcNow.AddMinutes(-5));
        new ProductConfigStore(_configDir).Save(new ProductConfig
        {
            Selected = new List<ProjectRef>
            {
                new() { Name = "scratch-2026-10-28-f22194", Path = scratch, SessionId = bound },
                new() { Name = "ledger-api", Path = normal, SessionId = "33333333-3333-3333-3333-333333333333" },
            },
        });
        var bridge = new ControlPlaneBridge(
            catalog: new ProjectCatalog(userProfilePath: () => _fakeHome, tempDir: _systemp, productionAppDir: _prodApp, indexPath: null, shadowRoot: _shadowRoot),
            configStore: new ProductConfigStore(_configDir),
            stateStore: new ProductStateStore(_dbPath),
            engineProcessDetector: () => true,
            workerPing: () => true);

        // Act: 页面先列队列(记下每个项目的会话目录),再读续跑状态。
        JsonElement items = GetPayload(await bridge.HandleAsync("""{"id":"q","type":"projects.list"}""", CancellationToken.None)).GetProperty("items");
        JsonElement projects = GetPayload(await bridge.HandleAsync("""{"id":"a","type":"arm.get"}""", CancellationToken.None)).GetProperty("projects");
        JsonElement Project(string path) => projects.EnumerateArray()
            .Single(e => string.Equals(e.GetProperty("path").GetString(), path, StringComparison.OrdinalIgnoreCase));

        // Assert: 队列行说的是目录里最近的会话;续跑项说的是开启续跑时绑定的那个。配置里的 name 仍是目录名(它会进续跑引擎日志)。
        Assert.Equal("整理发布说明 (fork)", items.EnumerateArray()
            .Single(e => string.Equals(e.GetProperty("path").GetString(), scratch, StringComparison.OrdinalIgnoreCase)).GetProperty("sessionName").GetString());
        Assert.Equal("scratch-2026-10-28-f22194", Project(scratch).GetProperty("name").GetString());
        Assert.True(Project(scratch).GetProperty("scratch").GetBoolean());
        Assert.Equal("整理发布说明", Project(scratch).GetProperty("sessionName").GetString());
        Assert.False(Project(normal).GetProperty("scratch").GetBoolean());
        Assert.False(Project(normal).TryGetProperty("sessionName", out _));
        Assert.Equal("scratch-2026-10-28-f22194", new ProductConfigStore(_configDir).Load().Selected[0].Name);
    }

    [Fact]
    public async Task List_会话名读不了只丢名字_不丢整行()
    {
        string claudeRoot = Path.Combine(_fakeHome, ".claude");
        string scratch = Path.Combine(_tempRoot, "Claude-Data", "claude_x", "scratch-workspaces", "g1", "g2", "scratch-2026-10-28-f22194");
        Directory.CreateDirectory(scratch);
        string transcript = WriteTranscript(claudeRoot, "C--scratch", "11111111-1111-1111-1111-111111111111", scratch,
            """{"type":"custom-title","customTitle":"整理发布说明","sessionId":"11111111-1111-1111-1111-111111111111"}""");
        // 带索引:再次发现时 cwd 取自索引、不重读转录,这样行能否留下与 3 秒发现缓存是否过期无关。
        var bridge = new ControlPlaneBridge(
            catalog: new ProjectCatalog(userProfilePath: () => _fakeHome, tempDir: _systemp, productionAppDir: _prodApp,
                indexPath: Path.Combine(_shadowRoot, "project-index.json"), shadowRoot: _shadowRoot),
            configStore: new ProductConfigStore(_configDir),
            stateStore: new ProductStateStore(_dbPath));
        JsonElement first = GetPayload(await bridge.HandleAsync("""{"id":"r1","type":"projects.list"}""", CancellationToken.None));
        Assert.Equal("整理发布说明", first.GetProperty("items").EnumerateArray().Single().GetProperty("sessionName").GetString());

        // 转录被独占打开(读不了):再列一次,行还在、只是没有会话名(页面写「临时会话」)。
        using (new FileStream(transcript, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            JsonElement item = GetPayload(await bridge.HandleAsync("""{"id":"r2","type":"projects.list"}""", CancellationToken.None))
                .GetProperty("items").EnumerateArray().Single();
            Assert.True(item.GetProperty("scratch").GetBoolean());
            Assert.False(item.TryGetProperty("sessionName", out _));
        }
    }

    // ==================== 选目录 ====================

    [Fact]
    public async Task PickFolder_返回选中的路径()
    {
        // Arrange
        string pickedPath = Path.Combine(_tempRoot, "picked_folder");
        var bridge = CreateBridge(_ => Task.FromResult<string?>(pickedPath));
        string request = """{"id":"14","type":"dialog.pickFolder"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("dialog.pickFolder.result", GetType(response));
        Assert.Empty(GetError(response));
        JsonElement payload = GetPayload(response);
        Assert.True(payload.TryGetProperty("path", out JsonElement pathEl), "payload 应包含 path 键");
        Assert.Equal(pickedPath, pathEl.GetString());
    }

    [Fact]
    public async Task PickFolder_用户取消时不报错()
    {
        // Arrange: 注入返回 null 的选择器
        var bridge = CreateBridge(_ => Task.FromResult<string?>(null));
        string request = """{"id":"15","type":"dialog.pickFolder"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert: 是 result 不是 error
        Assert.Equal("dialog.pickFolder.result", GetType(response));
        Assert.Empty(GetError(response));

        // Assert: payload 里没有非空 path(实现用 WhenWritingNull,null 时键不出现)
        JsonElement payload = GetPayload(response);
        Assert.False(payload.TryGetProperty("path", out JsonElement pathEl) && pathEl.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(pathEl.GetString()));
    }

    [Fact]
    public async Task PickFolder_宿主未注入选择器时返回error()
    {
        // Arrange: folderPicker 传 null
        var bridge = CreateBridge(folderPicker: null);
        string request = """{"id":"16","type":"dialog.pickFolder"}""";

        // Act
        string response = await bridge.HandleAsync(request, CancellationToken.None);

        // Assert
        Assert.Equal("dialog.pickFolder.error", GetType(response));
        Assert.False(string.IsNullOrEmpty(GetError(response)));
    }
}