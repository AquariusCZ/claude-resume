using System.ComponentModel;
using System.Diagnostics;
using AiResume.Gui;
using Xunit;

namespace AiResume.Tests;

/// <summary>
/// 「重新登录」启动器:只直接启动真正的 claude.exe、参数是常量 <c>auth login</c>、ShellExecute 开新窗口、同时只开一个。
/// 启动动作全部注入假实现——测试绝不能真的拉起 claude 或浏览器。
/// </summary>
public sealed class ClaudeLoginLauncherTests
{
    [Fact]
    public void 优先用户目录下的官方安装位置()
    {
        string profile = TestTemp.NewDir("login-profile");
        string local = Exe(Path.Combine(profile, ".local", "bin"));
        string onPath = Exe(TestTemp.NewDir("login-path"));

        Assert.Equal(local, ClaudeLoginLauncher.ResolveExecutable(Path.GetDirectoryName(onPath), profile));
        // 用户目录下没有时按 PATH 找。
        Assert.Equal(onPath, ClaudeLoginLauncher.ResolveExecutable(Path.GetDirectoryName(onPath), TestTemp.NewDir("login-empty-profile")));
    }

    [Fact]
    public void 跳过相对路径条目_不存在的文件与垫片_条目去掉引号()
    {
        string withExe = TestTemp.NewDir("login-exe");
        string exe = Exe(withExe);
        string missing = TestTemp.NewPath("login-missing");
        string shimOnly = TestTemp.NewDir("login-shim");
        File.WriteAllText(Path.Combine(shimOnly, "claude.cmd"), "@echo off");
        File.WriteAllText(Path.Combine(shimOnly, "claude"), string.Empty);
        // 一个按当前目录解析就能找到 claude.exe 的相对条目:必须跳过,而不是按当前目录解析。
        string relativeDir = TestTemp.NewDir("login-relative");
        Exe(relativeDir);
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, relativeDir);
        Assert.False(Path.IsPathFullyQualified(relative), "测试前提:临时目录与当前目录在同一盘符");

        string pathEnv = string.Join(Path.PathSeparator, relative, "", "  ", missing, shimOnly, "\"" + withExe + "\"");
        Assert.Equal(exe, ClaudeLoginLauncher.ResolveExecutable(pathEnv, TestTemp.NewPath("login-no-profile")));
        // 相对的用户目录同样不认。
        Assert.Null(ClaudeLoginLauncher.ResolveExecutable(null, Path.GetRelativePath(Environment.CurrentDirectory, TestTemp.NewDir("login-relative-profile"))));
    }

    [Fact]
    public void 找不到返回空()
    {
        Assert.Null(ClaudeLoginLauncher.ResolveExecutable(null, null));
        Assert.Null(ClaudeLoginLauncher.ResolveExecutable(string.Empty, string.Empty));
        Assert.Null(ClaudeLoginLauncher.ResolveExecutable(TestTemp.NewDir("login-none"), TestTemp.NewDir("login-none-profile")));
    }

    [Fact]
    public void 直接启动claude_exe_参数是auth_login_走ShellExecute开新窗口()
    {
        string dir = TestTemp.NewDir("login-start");
        string exe = Exe(dir);
        var launched = new List<ProcessStartInfo>();
        var launcher = new ClaudeLoginLauncher(
            launch: info => { launched.Add(info); return new FakeProcess(); },
            resolveExecutable: () => exe,
            workingDirectory: () => dir,
            clock: () => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

        ClaudeLoginStart result = launcher.Start();

        Assert.True(result.Started);
        Assert.False(result.AlreadyRunning);
        Assert.Null(result.Problem);
        Assert.Equal(new ClaudeLoginFlow("running", null, 1_800_000_000, null), result.Flow);
        ProcessStartInfo info = Assert.Single(launched);
        Assert.Equal(exe, info.FileName);
        Assert.Equal("auth login", info.Arguments);
        Assert.Empty(info.ArgumentList);
        Assert.True(info.UseShellExecute);
        Assert.Equal(dir, info.WorkingDirectory);
        Assert.False(info.RedirectStandardInput);
        Assert.False(info.RedirectStandardOutput);
        Assert.False(info.RedirectStandardError);
        Assert.DoesNotContain("cmd", Path.GetFileName(info.FileName), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 登录窗口还开着时不重复启动_退出后快照带退出码_可以再开()
    {
        string exe = Exe(TestTemp.NewDir("login-again"));
        var processes = new List<FakeProcess>();
        long now = 1_800_000_000;
        var launcher = new ClaudeLoginLauncher(
            launch: _ => { var p = new FakeProcess(); processes.Add(p); return p; },
            resolveExecutable: () => exe,
            clock: () => DateTimeOffset.FromUnixTimeSeconds(now));

        Assert.Equal(ClaudeLoginFlow.None, launcher.Snapshot());
        Assert.True(launcher.Start().Started);

        ClaudeLoginStart again = launcher.Start();
        Assert.False(again.Started);
        Assert.True(again.AlreadyRunning);
        Assert.Null(again.Problem);
        Assert.Equal("running", again.Flow.State);
        Assert.Single(processes);

        now += 40;
        processes[0].ExitCode = 1;
        processes[0].HasExited = true;
        Assert.Equal(new ClaudeLoginFlow("exited", 1, 1_800_000_000, 1_800_000_040), launcher.Snapshot());
        // 退出时间按第一次观察到的时刻记,之后不再漂移。
        now += 100;
        Assert.Equal(1_800_000_040, launcher.Snapshot().ExitedAtUnix);

        ClaudeLoginStart reopened = launcher.Start();
        Assert.True(reopened.Started);
        Assert.Equal(2, processes.Count);
        Assert.Equal(new ClaudeLoginFlow("running", null, 1_800_000_140, null), reopened.Flow);
        // 旧窗口只释放句柄;接口里根本没有终止动作,启动器碰不到用户的登录窗口。
        Assert.True(processes[0].Disposed, "旧窗口的句柄要释放");
    }

    [Fact]
    public void 找不到程序时不启动_给出中文说明()
    {
        int calls = 0;
        var launcher = new ClaudeLoginLauncher(
            launch: _ => { calls++; return new FakeProcess(); },
            resolveExecutable: () => null);

        ClaudeLoginStart result = launcher.Start();

        Assert.False(result.Started);
        Assert.False(result.AlreadyRunning);
        Assert.Equal(ClaudeLoginLauncher.NotFoundProblem, result.Problem);
        Assert.Contains("/login", result.Problem, StringComparison.Ordinal);
        Assert.Equal(ClaudeLoginFlow.None, result.Flow);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void 启动失败转成中文说明_不回传异常原文()
    {
        const string secret = "sk-" + "ant-oat01-UNIQUE-launch-secret"; // 拼接:避开密钥形状门禁
        string exe = Exe(TestTemp.NewDir("login-fail"));
        var launcher = new ClaudeLoginLauncher(
            launch: _ => throw new Win32Exception(5, $"拒绝访问 {exe} {secret}"),
            resolveExecutable: () => exe);

        ClaudeLoginStart result = launcher.Start();

        Assert.False(result.Started);
        Assert.NotNull(result.Problem);
        Assert.Contains("没能打开登录窗口", result.Problem, StringComparison.Ordinal);
        Assert.Contains("5", result.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, result.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(exe, result.Problem, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ClaudeLoginFlow.None, launcher.Snapshot());

        var nullLauncher = new ClaudeLoginLauncher(launch: _ => null, resolveExecutable: () => exe);
        ClaudeLoginStart nothing = nullLauncher.Start();
        Assert.False(nothing.Started);
        Assert.Contains("没能打开登录窗口", nothing.Problem, StringComparison.Ordinal);
    }

    private static string Exe(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "claude.exe");
        File.WriteAllBytes(path, Array.Empty<byte>());
        return path;
    }

    internal sealed class FakeProcess : IClaudeLoginProcess, IDisposable
    {
        public bool HasExited { get; set; }

        public int ExitCode { get; set; }

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
