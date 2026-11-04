using AiResume.Core;
using AiResume.Core.Contracts;
using AiResume.Worker.Products;
using AiResume.Worker.Supervision;
using Xunit;

namespace AiResume.Tests;

/// <summary>
/// 「监视中」凭什么说得出口(审计 A4)。
///
/// 原缺陷:依据只有 <c>config.Armed</c> —— 一个用户点「开启续跑」时写下、
/// 此后不会因任何事情变回去的布尔值。把续跑 Worker 直接 kill 掉,
/// 面板顶部照旧绿灯写着「监视中」。
///
/// 这一句说错比面板上任何其它一句说错都严重:用户会真的去睡觉。
/// </summary>
public sealed class EngineLivenessTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 后台服务运行中要有常驻Worker的管道应答_同名的CLI进程不算()
    {
        // 有同名进程但管道不应答(notify test / install 这类 CLI 子命令,或别的 Windows 用户的 Worker):核验不出。
        Assert.Null(EngineLiveness.ResidentWorker(true, () => false));
        Assert.True(EngineLiveness.ResidentWorker(true, () => true));
        Assert.Null(EngineLiveness.ResidentWorker(true, () => throw new IOException("管道忙")));
        // 没有同名进程就是没在跑;枚举不了进程就是核验不出——都不去问管道。
        Assert.False(EngineLiveness.ResidentWorker(false, () => throw new InvalidOperationException("不该被调用")));
        Assert.Null(EngineLiveness.ResidentWorker(null, () => throw new InvalidOperationException("不该被调用")));
    }

    [Fact]
    public void 没开启续跑就是没开启续跑()
    {
        Assert.Equal(
            EngineVerdict.NotArmed,
            EngineLiveness.Evaluate(armed: false, engineRunning: false, null, Now, 15));
    }

    [Fact]
    public void 开启续跑了但引擎不在必须报出来()
    {
        Assert.Equal(
            EngineVerdict.NotRunning,
            EngineLiveness.Evaluate(armed: true, engineRunning: false, Now.AddMinutes(-1), Now, 15));
    }

    [Fact]
    public void 刚开启续跑还没探过不算卡住()
    {
        // 报红会让每次开启续跑后的头几分钟都在假警报,红灯很快就不值钱了。
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(armed: true, engineRunning: true, null, Now, 15));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(44)]    // 15 × 3 = 45,还在容忍内
    public void 探测在节奏内算正常(int ageMinutes)
    {
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(-ageMinutes), Now, 15));
    }

    [Fact]
    public void 超过三拍算卡住()
    {
        Assert.Equal(
            EngineVerdict.Stalled,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(-46), Now, 15));
    }

    [Fact]
    public void 正在续跑时久未探额度不算卡住()
    {
        // 项目执行本身可能持续数小时;静默时长不是失败证据。
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(
                true, true, Now.AddHours(-3), Now, 15, workInProgress: true));
    }

    [Fact]
    public void 正在续跑但引擎进程不在仍然要报错()
    {
        Assert.Equal(
            EngineVerdict.NotRunning,
            EngineLiveness.Evaluate(
                true, false, Now.AddHours(-3), Now, 15, workInProgress: true));
    }

    [Fact]
    public void 间隔配得极小时用五分钟地板()
    {
        // 间隔配成 1 分钟时,3 分钟就报卡住会一直误报。
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(-4), Now, 1));
        Assert.Equal(
            EngineVerdict.Stalled,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(-6), Now, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void 间隔非法时不因此误报(int interval)
    {
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(-4), Now, interval));
    }

    [Fact]
    public void 时钟回拨不冒充故障()
    {
        // 未来时间戳说明读数不可信,但它同样不能证明引擎坏了。
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(true, true, Now.AddMinutes(30), Now, 15));
    }

    [Fact]
    public void 没开启续跑时引擎死活都不改结论()
    {
        // 没开启续跑就不该有人在盯,这时候报「引擎没运行」是噪音。
        Assert.Equal(
            EngineVerdict.NotArmed,
            EngineLiveness.Evaluate(false, false, Now.AddDays(-9), Now, 15));
    }

    [Fact]
    public void 文案要把在等和没人盯分开()
    {
        Assert.Contains("没在运行", EngineLiveness.Describe(EngineVerdict.NotRunning));
        Assert.Contains("久未探测", EngineLiveness.Describe(EngineVerdict.Stalled));
        Assert.Contains("不存在", EngineLiveness.Describe(EngineVerdict.RunMissing));
        Assert.Contains("无法核验", EngineLiveness.Describe(EngineVerdict.RunUnverified));
        Assert.Contains("仍在运行", EngineLiveness.Describe(EngineVerdict.RunActive));
        Assert.Contains("无法核实", EngineLiveness.Describe(EngineVerdict.StateUnverified));
        Assert.Contains("仍在运行", EngineLiveness.Describe(EngineVerdict.CancelPending));
        Assert.DoesNotContain("没在运行", EngineLiveness.Describe(EngineVerdict.Alive));
    }

    [Fact]
    public void 进程探不出来时按在跑处理不误报()
    {
        // TryDetectEngineProcess 返回 null 表示"探不出来"。
        // 拿探不出来当"没在跑"会在权限受限的环境里一直红着。
        bool? unknown = null;
        Assert.Equal(
            EngineVerdict.Alive,
            EngineLiveness.Evaluate(true, unknown ?? true, Now.AddMinutes(-1), Now, 15));
    }

    [Fact]
    public void 只有指定RunId对应的登记进程能作为活动证据()
    {
        RunId requested = RunId.New();
        RunId other = RunId.New();
        var registry = new MemoryRegistry();
        registry.Add(Entry(other, childPid: 4321));
        var probe = new FixedProbe(new ProcessProbeResult(ProcessLiveness.Alive, Now, "cmd.exe"));

        Assert.False(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, probe));

        registry.Add(Entry(requested, childPid: 1234));
        Assert.True(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, probe));
    }

    [Fact]
    public void 跨登录会话读不到启动时间时_程序名对得上就算还在跑_对不上仍是未核实()
    {
        RunId requested = RunId.New();
        var registry = new MemoryRegistry();
        registry.Add(Entry(requested, childPid: 1234));

        // Worker 在 S4U 会话 0、控制面在交互会话:快照看得见进程,打不开句柄读启动时间
        Assert.True(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, new FixedProbe(new ProcessProbeResult(ProcessLiveness.Alive, null, "cmd.exe"))));
        // PID 被别的程序复用了:不能说还在跑
        Assert.Null(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, new FixedProbe(new ProcessProbeResult(ProcessLiveness.Alive, null, "notepad.exe"))));
        // 连程序名都拿不到:查询失败,仍是未核实
        Assert.Null(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, new FixedProbe(new ProcessProbeResult(ProcessLiveness.Unknown, null, null))));
    }

    [Fact]
    public void 指定RunId登记仍在但外层进程已消失_无Job句柄时返回未核实()
    {
        RunId requested = RunId.New();
        var registry = new MemoryRegistry();
        registry.Add(Entry(requested, childPid: 1234));
        var probe = new FixedProbe(new ProcessProbeResult(ProcessLiveness.Gone, null, null));

        Assert.Null(EngineLiveness.TryDetectActiveOwnedProcess(requested, registry, probe));
    }

    private static ProcessRegistryEntry Entry(RunId runId, int? childPid) => new(
        runId,
        Environment.ProcessId,
        childPid,
        "job-test",
        Now,
        ProcessSignature.Compute("cmd.exe"),
        Now);

    private sealed class FixedProbe : IProcessProbe
    {
        private readonly ProcessProbeResult _result;

        public FixedProbe(ProcessProbeResult result) => _result = result;

        public ProcessProbeResult Probe(int pid) => _result;

        public IReadOnlyList<ProcessSnapshotEntry> EnumerateAll() => Array.Empty<ProcessSnapshotEntry>();
    }

    private sealed class MemoryRegistry : IProcessRegistry
    {
        private readonly Dictionary<RunId, ProcessRegistryEntry> _entries = new();

        public void Add(ProcessRegistryEntry entry) => _entries[entry.RunId] = entry;

        public ProcessRegistryEntry? Get(RunId runId) =>
            _entries.TryGetValue(runId, out ProcessRegistryEntry? entry) ? entry : null;

        public IReadOnlyList<ProcessRegistryEntry> EnumerateAll() => _entries.Values.ToList();

        public void InsertPlaceholder(RunId runId, int parentPid, string jobId, string commandSignature) =>
            throw new NotSupportedException();

        public void Complete(RunId runId, int childPid, DateTimeOffset startedAt, string commandSignature) =>
            throw new NotSupportedException();

        public void Delete(RunId runId) => throw new NotSupportedException();
    }
}
