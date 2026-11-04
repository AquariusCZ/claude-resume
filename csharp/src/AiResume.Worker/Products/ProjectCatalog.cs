using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiResume.Core;

namespace AiResume.Worker.Products;

/// <summary>发现的项目条目。<paramref name="IsCustom"/> 为真表示来自用户手动添加(customProjects),
/// 而非会话扫描发现——这类条目没有"最近使用"时间,界面据此显示"手动添加"。
/// <paramref name="TranscriptPath"/> 是发现它的那份会话转录(会话目录里最近修改的一份,"最近使用"时间也取自它);
/// 手动添加的条目没有。</summary>
public sealed record ProjectEntry(string Name, string Path, DateTimeOffset LastWriteUtc, bool IsCustom = false, string? TranscriptPath = null);

/// <summary>
/// 项目发现(产品状态迁移 S5-A)。语义与现役 discoverProjects(feishu-runtime.js)对齐:
///
/// 1. 发现根(默认 ~/.claude/projects,测试可注入)下每个会话目录的最新 jsonl 头部
///    (前 64KiB/60 行)提取 "cwd" 字段,存在且未被排除则收录;
/// 2. 排除:hiddenProjects(全路径小写精确匹配)、生产 AppDir(%LOCALAPPDATA%\ClaudeResume)、
///    **本产品 shadow 根**(%LOCALAPPDATA%\ClaudeResumeShadow)、
///    系统 temp、Windows 系统根(^[a-z]:\windows);
/// 3. 按路径去重(保最新)、按最近使用排序;customProjects 追加(存在、未排除、未重复,
///    不参与重排);
/// 4. 3 秒缓存 + 配置指纹(hidden/custom/projectHome),指纹变化立即重算。
///
/// 只读会话元数据(不读生产 config.json、不写任何状态);测试经构造参数注入发现根与
/// temp/AppDir 边界,避免系统 temp 语义干扰断言。
/// </summary>
public sealed class ProjectCatalog
{
    private const int CacheMilliseconds = 3000;
    /// <summary>会话头部最多读这么多字节(按行读，单行不设上限;见 <see cref="ReadHeadString"/>)。</summary>
    private const int ReadHeadBytes = 32 * 1024 * 1024;
    private const int ScanLines = 60;

    private static readonly TimeSpan CacheWindow = TimeSpan.FromMilliseconds(CacheMilliseconds);

    private static readonly Regex WindowsRoot = new(@"^[a-z]:\\windows", RegexOptions.Compiled);

    /// <summary>
    /// 包管理器与应用安装目录(全小写、无尾部反斜杠)。这些位置下不会有用户项目,
    /// 但 AI 曾在其中运行过就会被发现逻辑当成项目。取不到的环境变量产出空串,由调用方跳过。
    /// </summary>
    private static readonly string[] InstallRoots = BuildInstallRoots();

    private static string[] BuildInstallRoots()
    {
        static string Norm(string? p) => string.IsNullOrWhiteSpace(p)
            ? string.Empty
            : p.TrimEnd('\\').ToLowerInvariant();

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        return
        [
            // WinGet / UWP 包:每装一个包就多一个候选目录。
            Norm(string.IsNullOrEmpty(localAppData) ? null : Path.Combine(localAppData, "Microsoft", "WinGet")),
            Norm(string.IsNullOrEmpty(localAppData) ? null : Path.Combine(localAppData, "Packages")),
            Norm(Environment.GetEnvironmentVariable("ProgramFiles")),
            Norm(Environment.GetEnvironmentVariable("ProgramFiles(x86)")),
            Norm(Environment.GetEnvironmentVariable("ProgramData")),
        ];
    }

    private readonly Func<string?> _userProfilePath;
    private readonly string? _claudeConfigRoot;
    private readonly string _tempDir;
    private readonly string _productionAppDir;
    private readonly string _shadowRoot;
    private readonly string? _indexPath;
    private readonly object _gate = new();
    private List<ProjectEntry>? _cache;
    private DateTimeOffset _cachedAt;
    private string? _cacheFingerprint;

    public ProjectCatalog(
        Func<string?>? userProfilePath = null,
        string? tempDir = null,
        string? productionAppDir = null,
        string? indexPath = null,
        string? shadowRoot = null)
    {
        _userProfilePath = userProfilePath ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        // 会话目录与 Claude Code 一致跟随 CLAUDE_CONFIG_DIR(与会话绑定、续跑取证同一个根);注入了用户目录的测试不读环境变量。
        _claudeConfigRoot = userProfilePath is null && Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } configDir
            ? configDir
            : null;
        _tempDir = string.IsNullOrWhiteSpace(tempDir) ? Path.GetTempPath() : tempDir;
        _productionAppDir = string.IsNullOrWhiteSpace(productionAppDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeResume")
            : productionAppDir;
        // shadow 根是本产品自己的状态目录,语义同 AppDir。额度探测把 claude 的工作目录
        // 设在这里,会在 ~/.claude/projects 下留下会话——不排除就会作为"项目"冒到队列里
        // (S7-C 实测踩到:ClaudeResumeShadow 一度排在续跑队列第一位)。
        _shadowRoot = string.IsNullOrWhiteSpace(shadowRoot) ? ShadowPaths.Root : shadowRoot;
        _indexPath = indexPath;
    }

    public List<ProjectEntry> Discover(ProductConfig config, string? discoveryRoot = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        string fingerprint = Fingerprint(config);
        lock (_gate)
        {
            if (_cache is not null && DateTimeOffset.UtcNow - _cachedAt < CacheWindow && _cacheFingerprint == fingerprint)
            {
                return _cache;
            }
        }

        var discovered = new List<ProjectEntry>();
        string root = discoveryRoot ?? Path.Combine(_claudeConfigRoot ?? Path.Combine(_userProfilePath() ?? string.Empty, ".claude"), "projects");
        ProjectIndex? index = null;
        try
        {
            if (_indexPath is not null)
            {
                index = ProjectIndex.Load(_indexPath);
            }
        }
        catch (Exception)
        {
            // 索引读取失败:静默降级为全量扫描,索引为 null 表示不启用。
            index = null;
        }

        try
        {
            if (Directory.Exists(root))
            {
                foreach (string sessionDir in Directory.EnumerateDirectories(root))
                {
                    DateTimeOffset dirWriteUtc;
                    try
                    {
                        dirWriteUtc = new DirectoryInfo(sessionDir).LastWriteTimeUtc;
                    }
                    catch (Exception)
                    {
                        // 目录信息不可读:跳过该目录。
                        continue;
                    }

                    // 最新那份转录每次都按文件修改时间重挑(只列目录、不读内容):目录修改时间只在增删文件时变,
                    // 续写已有会话不会改它——只认目录时间,「最近会话」时间、排序和临时工作区的会话名都会停在旧会话上
                    // (2026-11 本机实测:fork 出新会话后又接着写原会话,索引一直指着 fork,目录时间比最新转录早 96 小时)。
                    // 索引只用来省掉重读头部:挑出的仍是索引里那一份就复用 cwd(上次没读出 cwd 而文件又变了才重读)。
                    (string Path, DateTimeOffset WriteUtc)? latest = LatestJsonl(sessionDir);
                    ProjectIndexEntry? cached = index is not null && index.TryGetEntry(sessionDir, out ProjectIndexEntry hit) ? hit : null;
                    string? jsonl = latest?.Path;
                    DateTimeOffset jsonlWriteUtc = latest?.WriteUtc ?? DateTimeOffset.MinValue;
                    string? cwd = jsonl is null
                        ? null
                        : cached is not null && string.Equals(cached.JsonlPath, jsonl, StringComparison.OrdinalIgnoreCase) &&
                          (cached.Cwd is not null || cached.JsonlWriteUtc == jsonlWriteUtc)
                            ? cached.Cwd
                            : ExtractCwd(jsonl);
                    if (index is not null)
                    {
                        // 没有 jsonl、cwd 为 null 也要记下,避免每次重读;条目没变就不标脏,不重写索引文件。
                        var fresh = new ProjectIndexEntry(sessionDir, dirWriteUtc, jsonl, jsonlWriteUtc, cwd);
                        if (fresh != cached)
                        {
                            index.Put(fresh);
                        }
                    }

                    if (jsonl is null || string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd) || IsExcluded(cwd, config))
                    {
                        continue;
                    }

                    discovered.Add(new ProjectEntry(Path.GetFileName(cwd.TrimEnd('\\', '/')), cwd, jsonlWriteUtc, TranscriptPath: jsonl));
                }
            }
        }
        catch (Exception)
        {
            // 发现根不可读/枚举失败:容错,继续 custom(现役 catch 后同样继续)。
        }

        // 索引清理与持久化(仅在启用索引时)。
        if (index is not null)
        {
            try
            {
                index.RemoveUnseen();
                index.SaveIfChanged(_indexPath!);
            }
            catch (Exception)
            {
                // 索引写失败不阻断发现结果。
            }
        }

        // 按路径去重(保最新),按最近使用排序。
        var byPath = new Dictionary<string, ProjectEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ProjectEntry entry in discovered)
        {
            if (!byPath.TryGetValue(entry.Path, out ProjectEntry? existing) || entry.LastWriteUtc > existing.LastWriteUtc)
            {
                byPath[entry.Path] = entry;
            }
        }

        var list = byPath.Values
            .OrderByDescending(e => e.LastWriteUtc)
            .Select(e => e with { Name = Path.GetFileName(e.Path.TrimEnd('\\', '/')) })
            .ToList();

        // customProjects 追加(存在、未排除、未重复;不重排)。
        var seen = new HashSet<string>(list.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        foreach (ProjectRef custom in config.CustomProjects)
        {
            if (string.IsNullOrWhiteSpace(custom.Path))
            {
                continue;
            }

            string customPath;
            try
            {
                customPath = Path.GetFullPath(custom.Path);
            }
            catch (Exception)
            {
                continue;
            }

            if (!Directory.Exists(customPath) || IsExcluded(customPath, config) || !seen.Add(customPath))
            {
                continue;
            }

            list.Add(new ProjectEntry(
                string.IsNullOrWhiteSpace(custom.Name) ? Path.GetFileName(customPath.TrimEnd('\\', '/')) : custom.Name,
                customPath,
                DateTimeOffset.MinValue,
                IsCustom: true));
        }

        lock (_gate)
        {
            _cache = list;
            _cachedAt = DateTimeOffset.UtcNow;
            _cacheFingerprint = fingerprint;
        }

        return list;
    }

    /// <summary>清除缓存(测试辅助)。</summary>
    public void ClearCache()
    {
        lock (_gate)
        {
            _cache = null;
            _cacheFingerprint = null;
        }
    }

    private bool IsExcluded(string cwd, ProductConfig config)
    {
        string lower;
        try
        {
            lower = Path.GetFullPath(cwd).TrimEnd('\\').ToLowerInvariant();
        }
        catch (Exception)
        {
            return true;
        }

        if (config.HiddenProjects.Any(h =>
                !string.IsNullOrWhiteSpace(h) &&
                SafeFullPath(h, out string hidden) &&
                hidden.TrimEnd('\\').ToLowerInvariant() == lower))
        {
            return true;
        }

        return IsReserved(cwd);
    }

    /// <summary>
    /// 该路径是否属于**内建保留区**(生产 AppDir、本产品 shadow 根、系统 temp、Windows 目录)。
    /// 与用户的 hiddenProjects 无关。
    ///
    /// 手动添加项目时先用它挡一道:保留区里的目录即使写进 customProjects,
    /// 发现阶段也会被过滤掉,只会表现为"添加了但没出现",不如当场告诉用户原因。
    /// </summary>
    public bool IsReserved(string path)
    {
        string lower;
        try
        {
            lower = Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant();
        }
        catch (Exception)
        {
            return true;
        }

        string appDir = _productionAppDir.TrimEnd('\\').ToLowerInvariant();
        if (lower == appDir || lower.StartsWith(appDir + "\\", StringComparison.Ordinal))
        {
            return true;
        }

        string shadow = _shadowRoot.TrimEnd('\\').ToLowerInvariant();
        if (lower == shadow || lower.StartsWith(shadow + "\\", StringComparison.Ordinal))
        {
            return true;
        }

        string temp = _tempDir.TrimEnd('\\').ToLowerInvariant();
        if (lower == temp || lower.StartsWith(temp + "\\", StringComparison.Ordinal))
        {
            return true;
        }

        // 包管理器与应用安装目录不是项目。
        //
        // 发现是按 AI 会话的 cwd 历史推的,所以只要在某个安装目录下跑过一次 AI,
        // 那个目录就会混进项目清单。实测:
        //   %LOCALAPPDATA%\Microsoft\WinGet\Packages\CodeZeno.ClaudeCodeUsageMonitor_…8wekyb3d8bbwe
        // 出现在续跑队列第 3 位。用户可以手动隐藏,但下一个装的包又会冒出来,
        // 治标不治本 —— 这类路径整体排除。
        foreach (string installRoot in InstallRoots)
        {
            if (installRoot.Length > 0 &&
                (lower == installRoot || lower.StartsWith(installRoot + "\\", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return WindowsRoot.IsMatch(lower);
    }

    private static bool SafeFullPath(string path, out string full)
    {
        try
        {
            full = Path.GetFullPath(path);
            return true;
        }
        catch (Exception)
        {
            full = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// 会话目录里最近修改的一份顶层 jsonl 与它的修改时间;修改时间随列目录一并取得,不另外读文件。
    /// 没有或读不了返回 null;修改时间相同时取先列到的那份。
    /// </summary>
    private static (string Path, DateTimeOffset WriteUtc)? LatestJsonl(string sessionDir)
    {
        try
        {
            FileInfo? latest = null;
            foreach (FileInfo file in new DirectoryInfo(sessionDir).EnumerateFiles("*.jsonl"))
            {
                if (latest is null || file.LastWriteTimeUtc > latest.LastWriteTimeUtc)
                {
                    latest = file;
                }
            }

            return latest is null ? null : (latest.FullName, latest.LastWriteTimeUtc);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 上一次发现里这个项目的会话目录(发现它的那份转录所在目录);还没发现过、不在结果里或是手动添加的返回 null。
    /// 开启续跑时绑定的会话与目录里最新的会话可能不是同一个(开启续跑后又 fork 了):调用方按会话 ID 在这个目录里找它自己的转录。
    /// </summary>
    public string? SessionDirectoryOf(string projectPath)
    {
        List<ProjectEntry>? last;
        lock (_gate)
        {
            last = _cache;
        }

        string? transcript = last?.FirstOrDefault(entry => ProjectPaths.Equal(entry.Path, projectPath))?.TranscriptPath;
        return transcript is null ? null : Path.GetDirectoryName(transcript);
    }

    internal static string? ExtractCwd(string jsonlPath) => ReadHeadString(jsonlPath, "cwd");

    /// <summary>
    /// 会话文件开头第一条带字符串属性 <paramref name="property"/> 的记录里的值;找不到或文件不可读返回 null。
    /// 按行读(最多 <see cref="ScanLines"/> 行、<see cref="ReadHeadBytes"/> 字节),单行不设上限:首条提问里贴了截图时
    /// 图片以 base64 内联在那一行——2026-11 本机 138 个会话里 43 个的首条带 cwd 的记录超过 64 KiB(最长约 2 MB),
    /// 只读前 64 KiB 会把这些会话整份当成「读不出目录」。
    /// </summary>
    internal static string? ReadHeadString(string jsonlPath, string property)
    {
        byte[] needle = Encoding.UTF8.GetBytes("\"" + property + "\"");
        try
        {
            foreach (byte[] line in ReadHeadLines(jsonlPath))
            {
                if (line.AsSpan().IndexOf(needle) < 0)
                {
                    continue;
                }

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line.AsMemory());
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty(property, out JsonElement value) &&
                        value.ValueKind == JsonValueKind.String)
                    {
                        return value.GetString();
                    }
                }
                catch (JsonException)
                {
                    // 单行损坏或正在被追加的末行:跳过,继续下一行。
                }
            }
        }
        catch (Exception)
        {
            // 文件不可读:返回 null(该会话目录跳过)。
        }

        return null;
    }

    /// <summary>
    /// 逐行产出文件开头的完整行(UTF-8 字节，不含换行),最多 <see cref="ScanLines"/> 行;
    /// 超出 <see cref="ReadHeadBytes"/> 字节预算的那一行不完整，不产出。打开或读取失败时由枚举方收到异常。
    /// </summary>
    internal static IEnumerable<byte[]> ReadHeadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var line = new MemoryStream();
        byte[] buffer = new byte[65536];
        long total = 0;
        int lines = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            int start = 0;
            while (start < read)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                if (newline < 0)
                {
                    line.Write(buffer, start, read - start);
                    break;
                }

                line.Write(buffer, start, newline - start);
                yield return line.ToArray();
                line.SetLength(0);
                start = newline + 1;
                if (++lines >= ScanLines)
                {
                    yield break;
                }
            }

            if (total >= ReadHeadBytes)
            {
                yield break;
            }
        }

        if (line.Length > 0)
        {
            // 末行没有换行符:可能正被追加，交给 JSON 解析判断完整与否。
            yield return line.ToArray();
        }
    }

    private static string Fingerprint(ProductConfig config)
    {
        string hidden = string.Join("\u0002", config.HiddenProjects.Where(h => !string.IsNullOrWhiteSpace(h)).OrderBy(h => h, StringComparer.Ordinal));
        string custom = string.Join("\u0002", config.CustomProjects
            .Where(c => !string.IsNullOrWhiteSpace(c.Path))
            .Select(c => c.Name + "=" + c.Path)
            .OrderBy(s => s, StringComparer.Ordinal));
        string payload = hidden + "\u0001" + custom + "\u0001" + config.ProjectHome;
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash)[..16];
    }
}
