using System.Diagnostics;
using AiResume.Ipc;
using AiResume.Worker.Migration;
using Xunit;

namespace AiResume.Tests;

public sealed class InstallWorkerLauncherTests
{
    [Theory]
    [InlineData(42, 42, true)]
    [InlineData(41, 42, false)]
    public void MatchesWorkerIdentity_BindsPongToStartedProcess(
        int actualProcessId, int expectedProcessId, bool expected)
    {
        var ping = new WorkerPingInfo(PipeProtocol.Version, actualProcessId);

        Assert.Equal(expected, InstallCommand.MatchesWorkerIdentity(ping, expectedProcessId));
    }

    [Fact]
    public void MatchesWorkerIdentity_RejectsLegacyPongWithoutProcessIdWhenPidExpected()
    {
        var ping = new WorkerPingInfo(PipeProtocol.Version, null);

        Assert.False(InstallCommand.MatchesWorkerIdentity(ping, 42));
    }

    [Fact]
    public void StartInstalledWorker_UsesHiddenInstalledExecutable()
    {
        string root = TestTemp.NewDir("installed-worker");
        try
        {
            string worker = Path.Combine(root, "AiResume.Worker.exe");
            File.WriteAllBytes(worker, []);
            ProcessStartInfo? captured = null;

            bool ok = InstallCommand.StartInstalledWorker(worker, root, psi =>
            {
                captured = psi;
                return true;
            });

            Assert.True(ok);
            Assert.NotNull(captured);
            Assert.Equal(worker, captured.FileName);
            Assert.Equal(root, captured.WorkingDirectory);
            Assert.True(captured.UseShellExecute);
            Assert.Equal(ProcessWindowStyle.Hidden, captured.WindowStyle);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void StartInstalledWorker_任务路径走得通就不直接启动()
    {
        string root = TestTemp.NewDir("installed-worker-task");
        string worker = Path.Combine(root, "AiResume.Worker.exe");
        File.WriteAllBytes(worker, []);
        string? viaTask = null;
        bool direct = false;

        bool ok = InstallCommand.StartInstalledWorker(worker, root,
            startAndProbe: _ => { direct = true; return true; },
            startViaTask: exe => { viaTask = exe; return true; },
            startDetached: (_, _) => throw new InvalidOperationException("任务走通了就不该再试 WMI"));

        Assert.True(ok);
        Assert.Equal(worker, viaTask);
        Assert.False(direct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartInstalledWorker_任务走不通时脱离调用者启动_都不行才直接启动(bool throws)
    {
        string root = TestTemp.NewDir("installed-worker-fallback");
        string worker = Path.Combine(root, "AiResume.Worker.exe");
        File.WriteAllBytes(worker, []);
        var order = new List<string>();
        bool Fail(string step) { order.Add(step); return throws ? throw new InvalidOperationException(step + " 不可用") : false; }

        // 任务走不通:脱离调用者启动成功就到此为止
        Assert.True(InstallCommand.StartInstalledWorker(worker, root,
            startAndProbe: _ => { order.Add("direct"); return true; },
            startViaTask: _ => Fail("task"),
            startDetached: (exe, dir) => { order.Add("detached"); Assert.Equal(worker, exe); Assert.Equal(root, dir); return true; }));
        Assert.Equal(["task", "detached"], order);

        // 都不行才直接启动
        order.Clear();
        Assert.True(InstallCommand.StartInstalledWorker(worker, root,
            startAndProbe: _ => { order.Add("direct"); return true; },
            startViaTask: _ => Fail("task"),
            startDetached: (_, _) => Fail("detached")));
        Assert.Equal(["task", "detached", "direct"], order);
    }

    [Fact]
    public void MatchesStartedWorker_只认这次拉起的那一份()
    {
        DateTimeOffset requestedAt = new(2026, 11, 3, 16, 50, 0, TimeSpan.Zero);
        long justAfter = requestedAt.AddSeconds(1).ToUnixTimeMilliseconds();
        const string exe = @"C:\Users\u\AppData\Local\AI Resume\AiResume.Worker.exe";
        WorkerPingInfo Ping(string? path, long? started, string? version = null) =>
            new(version ?? PipeProtocol.Version, 42, path, started);

        // 路径一致(不分大小写)且启动时间不早于这次请求
        Assert.True(InstallCommand.MatchesStartedWorker(Ping(exe.ToUpperInvariant(), justAfter), exe, requestedAt));
        // 别的目录里的 Worker、这次请求之前就在跑的 Worker、协议版本不对、没有应答:都不算
        Assert.False(InstallCommand.MatchesStartedWorker(Ping(@"D:\dev\AiResume.Worker.exe", justAfter), exe, requestedAt));
        Assert.False(InstallCommand.MatchesStartedWorker(Ping(exe, requestedAt.AddMinutes(-5).ToUnixTimeMilliseconds()), exe, requestedAt));
        Assert.False(InstallCommand.MatchesStartedWorker(Ping(exe, justAfter, "old"), exe, requestedAt));
        Assert.False(InstallCommand.MatchesStartedWorker(null, exe, requestedAt));
        // 回滚拉起的旧版 Worker 不自报路径与时间:只能靠「拉起之前没有 Worker 应答」这条前提
        Assert.True(InstallCommand.MatchesStartedWorker(Ping(null, null), exe, requestedAt));
    }

    [Fact]
    public void WaitForWorkerReady_DoesNotAcceptProcessLivenessWithoutPipePong()
    {
        int pauses = 0;

        bool ready = InstallCommand.WaitForWorkerReady(
            hasExited: () => false,
            pipeReady: () => false,
            maxAttempts: 3,
            pause: () => pauses++);

        Assert.False(ready);
        Assert.Equal(3, pauses);
    }

    [Fact]
    public void WaitForWorkerReady_AcceptsDelayedPipePongWhileProcessLives()
    {
        int probes = 0;

        bool ready = InstallCommand.WaitForWorkerReady(
            hasExited: () => false,
            pipeReady: () => ++probes == 3,
            maxAttempts: 5);

        Assert.True(ready);
        Assert.Equal(3, probes);
    }

    [Fact]
    public void WaitForWorkerReady_FailsImmediatelyWhenProcessExits()
    {
        int pipeProbes = 0;

        bool ready = InstallCommand.WaitForWorkerReady(
            hasExited: () => true,
            pipeReady: () => { pipeProbes++; return true; },
            maxAttempts: 5);

        Assert.False(ready);
        Assert.Equal(0, pipeProbes);
    }

    [Fact]
    public void ActivateInstalledVersion_DoesNotTouchEntrypointsBeforeWorkerReady()
    {
        bool shortcutsTouched = false;
        bool hooksTouched = false;

        InstallCommand.ActivationResult result = InstallCommand.ActivateInstalledVersion(
            startWorker: () => false,
            installShortcuts: () => { shortcutsTouched = true; return 0; },
            reconcileHooks: () => { hooksTouched = true; return true; });

        Assert.False(result.WorkerReady);
        Assert.False(shortcutsTouched);
        Assert.False(hooksTouched);
    }

    [Fact]
    public void ActivateInstalledVersion_CommitsEntrypointsInReadinessOrder()
    {
        var calls = new List<string>();

        InstallCommand.ActivationResult result = InstallCommand.ActivateInstalledVersion(
            startWorker: () => { calls.Add("worker"); return true; },
            installShortcuts: () => { calls.Add("shortcuts"); return 0; },
            reconcileHooks: () => { calls.Add("hooks"); return true; });

        Assert.True(result.WorkerReady);
        Assert.True(result.HooksOk);
        Assert.Equal(["worker", "shortcuts", "hooks"], calls);
    }
}
