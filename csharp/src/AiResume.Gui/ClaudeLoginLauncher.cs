using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace AiResume.Gui;

/// <summary>本程序拉起的登录窗口里那个进程:只需要知道它退出没有、退出码是多少。</summary>
public interface IClaudeLoginProcess
{
    bool HasExited { get; }

    int ExitCode { get; }
}

/// <summary>登录窗口的状态快照:<c>none</c>(本窗口没打开过)/ <c>running</c> / <c>exited</c>。</summary>
public sealed record ClaudeLoginFlow(string State, int? ExitCode, long? StartedAtUnix, long? ExitedAtUnix)
{
    public static readonly ClaudeLoginFlow None = new("none", null, null, null);
}

/// <summary>一次「重新登录」点击的结果。<see cref="Problem"/> 只是固定中文说明,不含路径、令牌或环境变量值。</summary>
public sealed record ClaudeLoginStart(bool Started, bool AlreadyRunning, string? Problem, ClaudeLoginFlow Flow);

/// <summary>
/// 右栏「重新登录」按钮背后的启动器:给 Claude Code 官方命令 <c>claude auth login</c> 开一个可见的控制台窗口,
/// 由它打开浏览器完成 Claude 订阅授权、自己写回登录文件。AI Resume 不碰凭据,只事后重读登录文件判定是否恢复。
///
/// <list type="bullet">
/// <item>只直接启动真正的 <c>claude.exe</c>(先 <c>%USERPROFILE%\.local\bin</c>,再 PATH 的绝对路径条目),
///   **绝不经 <c>cmd.exe</c> 或 <c>claude.cmd</c> 垫片**;参数是常量 <see cref="Arguments"/>。</item>
/// <item>ShellExecute 启动:控制台程序会得到自己的新窗口;不重定向 stdio、不读输出。</item>
/// <item>**不登记 <c>process_registry</c>、绝不终止这个进程。** 登记表(ADR-0002 / RUN-CONTRACT)用于 AI Resume
///   会终止、会监督的运行;这个窗口是用户自己的交互会话,只启动、不监督、不终止,关不关由用户决定。</item>
/// <item>同一时刻只开一个:本程序拉起的登录窗口还开着时再点不会再开第二个。</item>
/// </list>
/// 启动动作可注入:测试绝不能真的拉起 claude 或浏览器。
/// </summary>
public sealed class ClaudeLoginLauncher
{
    /// <summary>官方子命令,默认即 Claude 订阅登录(打开浏览器授权)。常量,不拼接任何外部输入。</summary>
    public const string Arguments = "auth login";

    public const string NotFoundProblem = "找不到 Claude Code(claude.exe):请在终端运行 claude 后执行 /login";

    private readonly Func<ProcessStartInfo, IClaudeLoginProcess?> _launch;
    private readonly Func<string?> _resolveExecutable;
    private readonly Func<string?> _workingDirectory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private IClaudeLoginProcess? _process;
    private long? _startedAtUnix;
    private long? _exitedAtUnix;
    private int? _exitCode;

    public ClaudeLoginLauncher(
        Func<ProcessStartInfo, IClaudeLoginProcess?>? launch = null,
        Func<string?>? resolveExecutable = null,
        Func<string?>? workingDirectory = null,
        Func<DateTimeOffset>? clock = null)
    {
        _launch = launch ?? LaunchSystemProcess;
        _resolveExecutable = resolveExecutable ?? (() => ResolveExecutable(
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        _workingDirectory = workingDirectory ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// 找真正的 <c>claude.exe</c>:先 <c>&lt;userProfile&gt;\.local\bin\claude.exe</c>(官方安装器的位置),
    /// 再按 PATH 顺序找各条目下的 <c>claude.exe</c>。条目去掉引号;相对路径条目一律跳过(否则会按当前目录解析);
    /// 只认存在的 .exe 文件,不找 <c>claude.cmd</c> 等垫片。找不到返回 null。
    /// </summary>
    public static string? ResolveExecutable(string? pathEnv, string? userProfile)
    {
        foreach (string directory in CandidateDirectories(pathEnv, userProfile))
        {
            try
            {
                string executable = Path.Combine(directory, "claude.exe");
                if (Path.IsPathFullyQualified(executable) && File.Exists(executable)) return executable;
            }
            catch (Exception)
            {
                // PATH 里的坏条目不作为候选。
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories(string? pathEnv, string? userProfile)
    {
        string profile = Clean(userProfile);
        if (profile.Length > 0 && Path.IsPathFullyQualified(profile))
        {
            yield return Path.Combine(profile, ".local", "bin");
        }

        foreach (string raw in (pathEnv ?? string.Empty).Split(Path.PathSeparator))
        {
            string directory = Clean(raw);
            if (directory.Length == 0 || !Path.IsPathFullyQualified(directory)) continue;
            yield return directory;
        }
    }

    private static string Clean(string? value) => (value ?? string.Empty).Trim().Trim('"').Trim();

    /// <summary>打开登录窗口。本程序拉起的那个还开着时不再开,回 alreadyRunning。</summary>
    public ClaudeLoginStart Start()
    {
        lock (_gate)
        {
            if (_process is not null && SnapshotLocked().State == "running")
            {
                return new ClaudeLoginStart(false, true, null, SnapshotLocked());
            }

            string? executable;
            try
            {
                executable = _resolveExecutable();
            }
            catch (Exception)
            {
                executable = null;
            }

            if (executable is null)
            {
                return new ClaudeLoginStart(false, false, NotFoundProblem, SnapshotLocked());
            }

            string? workingDirectory = null;
            try
            {
                string? candidate = _workingDirectory();
                if (!string.IsNullOrWhiteSpace(candidate) && Path.IsPathFullyQualified(candidate) && Directory.Exists(candidate))
                {
                    workingDirectory = candidate;
                }
            }
            catch (Exception)
            {
                // 拿不到用户目录就用系统默认的工作目录,不影响登录。
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = Arguments,
                // ShellExecute:控制台程序拿到自己的新窗口,用户看得见、能操作;不重定向 stdio。
                UseShellExecute = true,
            };
            if (workingDirectory is not null) startInfo.WorkingDirectory = workingDirectory;

            IClaudeLoginProcess? process;
            try
            {
                process = _launch(startInfo);
            }
            catch (Win32Exception ex)
            {
                // 系统错误消息里可能带路径(含用户名):只回错误码。
                return new ClaudeLoginStart(false, false,
                    $"没能打开登录窗口(系统错误 {ex.NativeErrorCode}):请在终端运行 claude 后执行 /login", SnapshotLocked());
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return new ClaudeLoginStart(false, false,
                    "没能打开登录窗口:请在终端运行 claude 后执行 /login", SnapshotLocked());
            }

            if (process is null)
            {
                return new ClaudeLoginStart(false, false,
                    "没能打开登录窗口:请在终端运行 claude 后执行 /login", SnapshotLocked());
            }

            // 上一个窗口已经退出:只释放句柄(Dispose 不会终止进程)。
            (_process as IDisposable)?.Dispose();
            _process = process;
            _startedAtUnix = _clock().ToUnixTimeSeconds();
            _exitedAtUnix = null;
            _exitCode = null;
            return new ClaudeLoginStart(true, false, null, SnapshotLocked());
        }
    }

    /// <summary>当前登录窗口的状态。exitedAtUnix 是本程序第一次观察到它退出的时间。</summary>
    public ClaudeLoginFlow Snapshot()
    {
        lock (_gate)
        {
            return SnapshotLocked();
        }
    }

    private ClaudeLoginFlow SnapshotLocked()
    {
        if (_process is null) return ClaudeLoginFlow.None;
        if (_exitedAtUnix is null)
        {
            bool exited;
            try
            {
                exited = _process.HasExited;
            }
            catch (Exception)
            {
                // 进程句柄查不了(极少见):当成已退出、退出码未知,允许用户再点一次。
                exited = true;
            }

            if (!exited) return new ClaudeLoginFlow("running", null, _startedAtUnix, null);
            try
            {
                _exitCode = _process.ExitCode;
            }
            catch (Exception)
            {
                _exitCode = null;
            }

            _exitedAtUnix = _clock().ToUnixTimeSeconds();
        }

        return new ClaudeLoginFlow("exited", _exitCode, _startedAtUnix, _exitedAtUnix);
    }

    private static IClaudeLoginProcess? LaunchSystemProcess(ProcessStartInfo startInfo)
    {
        Process? process = Process.Start(startInfo);
        return process is null ? null : new SystemProcess(process);
    }

    /// <summary>真实进程的薄包装。Dispose 只释放句柄,不终止进程。</summary>
    private sealed class SystemProcess(Process process) : IClaudeLoginProcess, IDisposable
    {
        public bool HasExited => process.HasExited;

        public int ExitCode => process.ExitCode;

        public void Dispose() => process.Dispose();
    }
}
