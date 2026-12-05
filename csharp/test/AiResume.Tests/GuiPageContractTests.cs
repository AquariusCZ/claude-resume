using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AiResume.Tests;

/// <summary>
/// 控制面页面契约(v2.2 重排后)。两类断言：
/// <list type="bullet">
/// <item>静态纪律：不引外部脚本、[hidden] 不被作者样式盖掉、每条过渡写明缓动、常驻 will-change 只有一处、
///   减少动态时仍有反馈、点阵字前提(font-synthesis / font-smoothing)、宿主关闭浏览器加速键与缩放;</item>
/// <item>行为：把页面里的视图模型脚本(<c>script#vm</c>,纯函数)放进 Node 直接驱动，断言「无证据不绿」「承接读数琥珀」
///   「按模型满额不染红主窗口」「刷新失败不留旧绿」「隐藏的通知源仍启用必须提示」「每项目模型」等语义。</item>
/// </list>
/// 不对 DOM 文本逐字断言：排版会变，语义不能变。
/// </summary>
public sealed class GuiPageContractTests
{
    [Fact]
    public void 页面守住静态纪律()
    {
        string html = File.ReadAllText(RepositoryFile("csharp", "src", "AiResume.Gui", "wwwroot", "index.html"));

        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[hidden]{display:none !important}", html, StringComparison.Ordinal);
        Assert.Contains("font-synthesis:none", html, StringComparison.Ordinal);
        Assert.Contains("-webkit-font-smoothing:none", html, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion:reduce)", html, StringComparison.Ordinal);
        Assert.Contains("animation-name:low-motion-fade", html, StringComparison.Ordinal);
        Assert.Contains("<script id=\"vm\">", html, StringComparison.Ordinal);

        // 缓动必须显式写出来：漏写会回落到 CSS 默认的 ease,和面板其它动效手感不一致。
        foreach (Match declaration in Regex.Matches(html, @"transition:([^;}]+)"))
        {
            string body = declaration.Groups[1].Value;
            if (body.Contains("none", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string segment in body.Split(','))
            {
                Assert.True(Regex.IsMatch(segment, @"[0-9.]+s\s*(var\(--ease|cubic-bezier|linear|ease|steps)"),
                    $"过渡缺少显式缓动:{segment.Trim()}");
            }
        }

        // 常驻 will-change 只允许留在「一直在动」的未知百分比扫描条上。
        Assert.Single(Regex.Matches(html, "will-change"));
        Assert.Contains("animation:quota-unknown 2.4s linear infinite;will-change:transform", html, StringComparison.Ordinal);

        // 百分比已知才报 meter 的 aria-valuenow;未知时是 status,不冒充 0% 或 100%。
        Assert.Contains("role=\"meter\" aria-label=", html, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-label=", html, StringComparison.Ordinal);
        // 供应商目录刷新失败时旧条目一律降级为未核实，不保留旧绿。
        Assert.Contains("modelsVerified: false, quotaKnown: false", html, StringComparison.Ordinal);
        Assert.Contains("balance: null", html, StringComparison.Ordinal);
        // 开启续跑的请求逐项目带模型;刷新只读元数据，不调用推理。
        Assert.Contains("AR.armRequest(pickedRows(), providerId, continuousNext())", html, StringComparison.Ordinal);
        Assert.Contains("call('arm.set', request", html, StringComparison.Ordinal);
        // 开启续跑的请求带上本窗口看到的周期,另一个窗口刚开启过时后端拒绝而不是静默替换。
        Assert.Contains("const beforeCycle = (arm && arm.cycleId) || '';", html, StringComparison.Ordinal);
        Assert.Contains("expectCycleId: beforeCycle", html, StringComparison.Ordinal);
        // 对账时「已开启续跑」必须是本次请求建立的周期:周期号变了、队列正是这次提交的项目(另一个窗口开启的不算这边成功)。
        Assert.Contains("arm.cycleId !== beforeCycle && sameQueue()", html, StringComparison.Ordinal);
        // 请求超时只能说「结果未确认」,不能断言没有成功。
        Assert.Contains("{ timeout: true }", html, StringComparison.Ordinal);
        Assert.Contains("结果未确认", html, StringComparison.Ordinal);
        // 30 秒轮询读回同一份状态时不整块重建(下拉不被收起、焦点不丢)。
        Assert.Contains("if (sig === lastArmSig) { syncArm(); return; }", html, StringComparison.Ordinal);
        // 飞书设置对话框里没有 submit 按钮:Enter 不会变成「关闭」把刚填的凭据清掉。
        Assert.DoesNotContain("<button class=\"btn\" value=\"close\">关闭</button>\n    </div>\n    <div id=\"fsOut\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"fsClose\"", html, StringComparison.Ordinal);
        // 已保存的凭据与收件人给摘要(看得见保存了什么),不再只把遮蔽后的 App ID 塞进空输入框的占位符。
        Assert.Contains("id=\"fsCredSaved\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"fsRcptSaved\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("重新填写会替换", html, StringComparison.Ordinal);
        // 「布防」已全面改叫「开启续跑 / 停止续跑」(注释也是),不留旧说法。
        Assert.DoesNotContain("布防", html, StringComparison.Ordinal);
        Assert.Contains("hooks.json 并登记信任", html, StringComparison.Ordinal);
        Assert.DoesNotContain("claude.token", html, StringComparison.Ordinal);
        // 「重新登录」按钮:显隐与禁用都按视图模型,轮询只有一个定时器(重新安排前先清掉旧的)。
        Assert.Contains("id=\"loginBtn\" hidden>重新登录</button>", html, StringComparison.Ordinal);
        Assert.Contains("call('claude.login.open'", html, StringComparison.Ordinal);
        Assert.Contains("btn.hidden = m.action !== 'login';", html, StringComparison.Ordinal);
        Assert.Contains("function scheduleLoginPoll() {\n    stopLoginPoll();", html.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("feishu.status", html, StringComparison.Ordinal);
        Assert.DoesNotContain("agent.get", html, StringComparison.Ordinal);
    }

    [Fact]
    public void 宿主关闭浏览器加速键与缩放_换缓存键_截图只用合成数据()
    {
        string host = File.ReadAllText(RepositoryFile("csharp", "src", "AiResume.Gui", "MainWindow.xaml.cs"));

        Assert.Contains("core.Settings.AreBrowserAcceleratorKeysEnabled = false;", host, StringComparison.Ordinal);
        Assert.Contains("core.Settings.IsZoomControlEnabled = false;", host, StringComparison.Ordinal);
        Assert.Contains("File.GetLastWriteTimeUtc(indexPath).Ticks", host, StringComparison.Ordinal);
        Assert.Contains("index.html?v={cacheVersion}", host, StringComparison.Ordinal);
        Assert.Contains("demoMode: _screenshotMode", host, StringComparison.Ordinal);
        Assert.Contains("exception_type={ExceptionType}", host, StringComparison.Ordinal);
        string xaml = File.ReadAllText(RepositoryFile("csharp", "src", "AiResume.Gui", "MainWindow.xaml"));
        Assert.Contains("DefaultBackgroundColor=\"#DEDACB\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void 安装态默认关闭DevTools且只能由显式环境变量开启()
    {
        Assert.False(AiResume.Gui.MainWindow.ShouldEnableDevTools(_ => null));
        Assert.False(AiResume.Gui.MainWindow.ShouldEnableDevTools(_ => "0"));
        Assert.False(AiResume.Gui.MainWindow.ShouldEnableDevTools(_ => "false"));
        Assert.True(AiResume.Gui.MainWindow.ShouldEnableDevTools(_ => "1"));
        Assert.True(AiResume.Gui.MainWindow.ShouldEnableDevTools(_ => "true"));
    }

    [Fact]
    public void 额度磁贴无证据不绿_承接读数琥珀_按模型满额不染红主窗口()
        => RunViewModel("""
            const now = 1800000000;
            const w = (name, usedPercent, extra = {}) => ({ name, status: usedPercent >= 100 ? 'blocked' : 'allowed', usedPercent, resetAtUnix: now + 7200, ...extra });
            let t = AR.quotaTiles({ hasData: true, windows: [w('five_hour', 20), w('seven_day', 50), w('weekly_scoped:Fable', 100)] }, [], null, {}, now);
            assert.equal(t[0].state, 'ok'); assert.equal(t[1].state, 'ok');
            assert.equal(t[2].state, 'limit'); assert.equal(t[2].title, 'Claude · Fable'); assert.equal(t[2].unit, '已用尽');

            t = AR.quotaTiles({ hasData: true, windows: [w('five_hour', null), w('seven_day', 40, { carriedForward: true })] }, [], null, {}, now);
            assert.equal(t[0].state, 'unknown', '没有百分比就不能是绿色');
            assert.equal(t[0].percent, null);
            assert.equal(t[1].state, 'stale'); assert.equal(t[1].badge, '最近读数');
            assert.equal(t[2].state, 'empty'); assert.match(t[2].foot, /未返回按模型额度/);

            t = AR.quotaTiles({ hasData: true, windows: [w('five_hour', 12, { status: 'blocked' })] }, [], null, {}, now);
            assert.equal(t[0].state, 'limit', '明确 blocked 即使不到 100% 也是受限');

            t = AR.quotaTiles(null, null, null, {}, now);
            assert.ok(t.every(x => x.state === 'loading'));
            t = AR.quotaTiles({ error: '网络不可达' }, [], null, {}, now);
            assert.equal(t[0].state, 'empty'); assert.match(t[0].foot, /读取失败/);

            const armed = { armed: true, projects: [{ reason: 'quota:limited', detail: 'weekly_scoped:Fable:blocked' }, { reason: 'session-in-use' }] };
            t = AR.quotaTiles({ hasData: true, windows: [w('five_hour', 20), w('seven_day', 50), w('weekly_scoped:Fable', 100)] }, [], armed, {}, now);
            assert.equal(t[2].badge, '1 项在等');
            // 服务端给小写模型名时标题仍按模型名写法首字母大写，角标匹配不分大小写。
            t = AR.quotaTiles({ hasData: true, windows: [w('weekly_scoped:fable', 100)] }, [], armed, {}, now);
            assert.equal(t[2].title, 'Claude · Fable'); assert.equal(t[2].badge, '1 项在等');
            // 按模型取已用最高或已满的一条，其余进悬停说明。
            t = AR.quotaTiles({ hasData: true, windows: [w('weekly_scoped:Opus', 30), w('weekly_scoped:Fable', 80)] }, [], null, {}, now);
            assert.equal(t[2].title, 'Claude · Fable'); assert.match(t[2].more, /Opus 30%/);
            // 本次读取失败、显示的是承接读数:失败原因(令牌被拒、限流…)必须出现在磁贴说明里,不能只剩「最近读数」。
            t = AR.quotaTiles({ hasData: true, unavailableReason: 'Claude Code 登录被服务端拒绝', windows: [w('five_hour', 20, { carriedForward: true }), w('seven_day', 50, { carriedForward: true })] }, [], null, {}, now);
            assert.equal(t[0].state, 'stale'); assert.match(t[0].more, /本次读取失败:Claude Code 登录被服务端拒绝/);
            assert.match(t[2].more, /本次读取失败/);
            """);

    [Fact]
    public void DeepSeek余额只有真实证据才绿_刷新失败降级后不留旧绿_Codex按偏好显示()
        => RunViewModel("""
            const now = 1800000000;
            const ok = [{ id: 'deepseek', quotaKnown: true, balance: 11.27, currency: 'CNY', credentialSource: 'opencode-auth' }];
            let t = AR.quotaTiles({ hasData: true, windows: [] }, ok, null, {}, now);
            assert.equal(t[3].state, 'ok'); assert.equal(t[3].big, '¥11.27'); assert.equal(t[3].foot, '密钥来自 OpenCode');
            const degraded = [{ id: 'deepseek', quotaKnown: false, balance: null, problem: '数据刷新失败,请重试', modelsVerified: false }];
            t = AR.quotaTiles({ hasData: true, windows: [] }, degraded, null, {}, now);
            assert.notEqual(t[3].state, 'ok'); assert.equal(t[3].big, '未核实');
            t = AR.quotaTiles({ hasData: true, windows: [] }, [{ id: 'deepseek', quotaKnown: true, balance: 0, currency: 'CNY', limited: true }], null, {}, now);
            assert.equal(t[3].state, 'limit');
            t = AR.quotaTiles({ hasData: true, windows: [] }, [], null, {}, now);
            assert.equal(t[3].big, '未接入');
            const codex = [{ id: 'codex-official', windows: [{ name: 'primary · 7D', usedPercent: 12, windowSeconds: 604800, status: 'allowed' }] }];
            assert.equal(AR.quotaTiles({ hasData: true, windows: [] }, codex, null, {}, now).length, 4);
            t = AR.quotaTiles({ hasData: true, windows: [] }, codex, null, { showCodex: true }, now);
            assert.equal(t.length, 5); assert.equal(t[4].title, 'Codex · 7 天'); assert.equal(t[4].state, 'ok');
            // 主/次窗口未满但附加限额或消费上限命中:供应商判定受限,磁贴不能是绿的。
            t = AR.quotaTiles({ hasData: true, windows: [] }, [{ ...codex[0], limited: true }], null, { showCodex: true }, now);
            assert.equal(t[4].state, 'limit');
            // 目录请求本身失败(从没读成功过):不能说「未接入」或「未登录」。
            t = AR.quotaTiles({ hasData: true, windows: [] }, null, null, { showCodex: true }, now, '请求超时');
            assert.equal(t[3].big, '未核实'); assert.match(t[3].foot, /读取失败/); assert.match(t[4].foot, /读取失败/);
            // 服务端报告已达上限却没指明窗口:磁贴要说出来,不能只显示几个未满的窗口。
            t = AR.quotaTiles({ hasData: true, unattributedLimitReached: true, windows: [{ name: 'five_hour', usedPercent: 40, status: 'allowed' }] }, [], null, {}, now);
            assert.equal(t[2].state, 'limit'); assert.equal(t[2].unit, '窗口不明');
            """);

    [Fact]
    public void Claude登录到期琥珀_过期与未登录标红_账号未核实不绿()
        => RunViewModel("""
            const now = 1800000000;
            let m = AR.loginModel({ verdict: 'Ok', accessTokenExpiresAtUnix: now + 3600, loginExpiresAtUnix: now + 20 * 86400, accountVerified: true }, now);
            assert.equal(m.led, 'ok'); assert.equal(m.head, '有效');
            m = AR.loginModel({ verdict: 'Ok', loginExpiresAtUnix: now + 20 * 86400, accountVerified: false }, now);
            assert.equal(m.led, 'wait');
            m = AR.loginModel({ verdict: 'LoginExpiring', loginExpiresAtUnix: now + 86400 }, now);
            assert.equal(m.led, 'wait'); assert.ok(m.warnBeacon);
            // 主路径是「重新登录」按钮;终端 /login 的兜底说法留在悬停里。
            assert.equal(m.action, 'login'); assert.match(m.title, /\/login/);
            for (const verdict of ['LoginExpired', 'LoggedOut', 'StoreMoved']) {
              m = AR.loginModel({ verdict }, now);
              assert.equal(m.led, 'bad', verdict); assert.ok(m.badBeacon, verdict);
            }
            m = AR.loginModel({ verdict: 'TokenExpired' }, now);
            assert.equal(m.led, 'wait');
            assert.equal(AR.loginModel({ error: 'x' }, now).head, '未核实');
            assert.equal(AR.loginModel(null, now).head, '读取中…');
            // 登录文件在却读不出(多半正被改写):未核实，不能说「未登录」,也不能把状态灯染红。
            m = AR.loginModel({ verdict: 'Unverified', problem: 'Claude Code 登录文件无法读取' }, now);
            assert.equal(m.head, '未核实'); assert.equal(m.led, ''); assert.ok(!m.badBeacon);
            """);

    [Fact]
    public void 重新登录按钮只在要登录时出现_登录窗口退出不等于登录成功()
        => RunViewModel("""
            const now = 1800000000;
            // 要重新登录的四种情况才有按钮:服务端拒绝(Ok / 即将到期 / 令牌待续期之上)、即将到期、已过期、未登录。
            const need = [
              { verdict: 'Ok', serverRejected: true, accountVerified: true, loginExpiresAtUnix: now + 20 * 86400 },
              { verdict: 'TokenExpired', serverRejected: true },
              { verdict: 'LoginExpiring', serverRejected: true, loginExpiresAtUnix: now + 86400 },
              { verdict: 'LoginExpiring', loginExpiresAtUnix: now + 86400 },
              { verdict: 'LoginExpired', loginExpiresAtUnix: now - 60 },
              { verdict: 'LoggedOut' },
            ];
            for (const s of need) {
              const m = AR.loginModel(s, now);
              assert.equal(m.action, 'login', JSON.stringify(s));
              assert.match(m.note, /重新登录/, JSON.stringify(s));
              assert.match(m.title, /终端运行 claude 后执行 \/login/, JSON.stringify(s));
              assert.notEqual(m.led, 'ok', JSON.stringify(s));
              assert.ok(!m.actionBusy, JSON.stringify(s));
            }
            // 其余都没有按钮:有效、令牌待续期(打开 Claude Code 就会续)、凭据位置变化(重登也读不到)、未核实、读取失败、读取中。
            const none = [
              { verdict: 'Ok', accountVerified: true, loginExpiresAtUnix: now + 20 * 86400 },
              { verdict: 'Ok', accountVerified: false },
              { verdict: 'TokenExpired' },
              { verdict: 'StoreMoved', serverRejected: true },
              { verdict: 'Unverified' },
              { verdict: 'LoggedOut-but-unknown' },
              { error: 'x' },
              null,
            ];
            for (const s of none) assert.equal(AR.loginModel(s, now).action, undefined, JSON.stringify(s));
            // 读取中、读取失败、登录文件正被改写:判断不了,轮询不能据此当成已恢复。
            for (const s of [null, { error: 'x' }, { verdict: 'Unverified' }]) assert.ok(AR.loginModel(s, now).unsure, JSON.stringify(s));
            assert.ok(!AR.loginModel({ verdict: 'Ok', accountVerified: true }, now).unsure);

            // 本窗口拉起的登录窗口还开着:按钮转「登录中…」(禁用),说明行告诉用户去浏览器授权。
            const expired = { verdict: 'LoginExpired', loginExpiresAtUnix: now - 60 };
            let m = AR.loginModel({ ...expired, loginFlow: { state: 'running', startedAtUnix: now - 5 } }, now);
            assert.equal(m.action, 'login'); assert.equal(m.actionBusy, true); assert.equal(m.led, 'bad');
            assert.match(m.note, /登录窗口已打开/);
            // 窗口以非 0 退出(30 分钟内):说明行直接给终端兜底,退出码与完整说法进悬停。
            m = AR.loginModel({ ...expired, loginFlow: { state: 'exited', exitCode: 1, startedAtUnix: now - 60, exitedAtUnix: now - 5 } }, now);
            assert.equal(m.action, 'login'); assert.ok(!m.actionBusy); assert.ok(m.flowExited);
            assert.equal(m.led, 'bad');
            assert.match(m.note, /\/login/); assert.match(m.note, /再点/); assert.doesNotMatch(m.note, /退出码|\d/);
            assert.match(m.title, /退出码 1/); assert.match(m.title, /终端运行 claude 后执行 \/login/);
            m = AR.loginModel({ ...expired, loginFlow: { state: 'exited', exitCode: 1, startedAtUnix: now - 1900, exitedAtUnix: now - 29 * 60 } }, now);
            assert.ok(m.flowExited); assert.match(m.note, /\/login/);
            // 直接关掉控制台窗口(STATUS_CONTROL_C_EXIT,有符号/无符号两种读法):说「被关掉了」,说明行不出现那串数字。
            for (const code of [-1073741510, 3221225786]) {
              m = AR.loginModel({ ...expired, loginFlow: { state: 'exited', exitCode: code, startedAtUnix: now - 60, exitedAtUnix: now - 5 } }, now);
              assert.equal(m.action, 'login', String(code)); assert.ok(m.flowExited, String(code));
              assert.match(m.note, /关掉/, String(code));
              assert.ok(!m.note.includes(String(code)) && !m.note.includes('1073741510'), m.note);
              assert.doesNotMatch(m.note, /退出码/, String(code));
              assert.match(m.title, new RegExp(String(code)), String(code));
            }
            // 退出发生在 30 分钟之前(GUI 一直开着、几天后又要登录):当作没发生,和没有 loginFlow 时一模一样。
            const plain = AR.loginModel(expired, now);
            for (const flow of [
              { state: 'exited', exitCode: 1, startedAtUnix: now - 7300, exitedAtUnix: now - 7200 },
              { state: 'exited', exitCode: -1073741510, startedAtUnix: now - 7300, exitedAtUnix: now - 7200 },
              { state: 'exited', exitCode: 0, startedAtUnix: now - 7300, exitedAtUnix: now - 7200 },
              { state: 'exited', exitCode: 1, startedAtUnix: now - 3 * 86400, exitedAtUnix: now - 3 * 86400 + 60 },
            ]) {
              m = AR.loginModel({ ...expired, loginFlow: flow }, now);
              assert.equal(m.note, plain.note, JSON.stringify(flow)); assert.equal(m.title, plain.title, JSON.stringify(flow));
              assert.ok(!m.flowExited, JSON.stringify(flow)); assert.equal(m.action, 'login');
            }
            // 窗口以 0 退出、但登录文件仍判为过期/即将到期:不是有效,也不是绿的。
            for (const s of [expired, { verdict: 'LoginExpiring', loginExpiresAtUnix: now + 86400 }, { verdict: 'Ok', serverRejected: true, accountVerified: true }]) {
              m = AR.loginModel({ ...s, loginFlow: { state: 'exited', exitCode: 0, startedAtUnix: now - 60, exitedAtUnix: now - 5 } }, now);
              assert.notEqual(m.led, 'ok', s.verdict); assert.notEqual(m.head, '有效', s.verdict);
              assert.equal(m.action, 'login', s.verdict); assert.match(m.note, /还没生效/, s.verdict);
              assert.doesNotMatch(m.note, /退出码/, s.verdict);
            }
            // 只有登录文件判定恢复才变绿:窗口退出码是几都不影响。
            m = AR.loginModel({ verdict: 'Ok', accountVerified: true, loginExpiresAtUnix: now + 30 * 86400, loginFlow: { state: 'exited', exitCode: 0 } }, now);
            assert.equal(m.led, 'ok'); assert.equal(m.action, undefined); assert.doesNotMatch(m.note, /登录窗口/);
            m = AR.loginModel({ verdict: 'Ok', accountVerified: true, loginExpiresAtUnix: now + 30 * 86400, loginFlow: { state: 'running' } }, now);
            assert.equal(m.led, 'ok'); assert.ok(!m.actionBusy);
            // 打不开窗口(找不到 claude.exe 等):30 分钟内原因显示在说明行,悬停仍有终端兜底。
            const problem = '找不到 Claude Code(claude.exe):请在终端运行 claude 后执行 /login';
            m = AR.loginModel(expired, now, { openProblem: problem, openProblemAtUnix: now - 5 });
            assert.match(m.note, /找不到 Claude Code/); assert.equal(m.action, 'login'); assert.match(m.title, /找不到 Claude Code/);
            m = AR.loginModel(expired, now, { openProblem: problem, openProblemAtUnix: now - 29 * 60 });
            assert.match(m.note, /找不到 Claude Code/);
            // 2 小时前的旧原因不再显示;没带时间的原因证明不了是这次的,同样不显示。
            for (const ui of [{ openProblem: problem, openProblemAtUnix: now - 7200 }, { openProblem: problem }]) {
              m = AR.loginModel(expired, now, ui);
              assert.equal(m.note, plain.note, JSON.stringify(ui)); assert.equal(m.title, plain.title, JSON.stringify(ui));
            }
            // 没有要登录的事时,打不开窗口的旧原因不出现。
            assert.doesNotMatch(AR.loginModel({ verdict: 'Ok', accountVerified: true }, now, { openProblem: '找不到', openProblemAtUnix: now }).note, /找不到/);
            """);

    [Fact]
    public void 通知行可证伪_隐藏的通知源仍启用必须在主界面提示_机器人行只认真实投递()
        => RunViewModel("""
            const now = 1800000000;
            const list = { items: [
              { kind: 'ClaudeCode', displayName: 'Claude Code', isInstalled: true, isEnabled: true, hookBroken: false, detail: '已安装' },
              { kind: 'OpenCode', displayName: 'OpenCode', isInstalled: true, isEnabled: true, hookBroken: false, detail: '已写入插件,等 OpenCode 下次加载后核实' },
              { kind: 'Codex', displayName: 'Codex', isInstalled: true, isEnabled: true, hookBroken: false, detail: '' },
              { kind: 'Cline', displayName: 'Cline', isInstalled: false, isEnabled: false, hookBroken: false, detail: '' },
            ] };
            let m = AR.notifyModel(list, null, {}, now);
            assert.deepEqual(m.rows.map(r => r.kind), ['ClaudeCode', 'OpenCode']);
            assert.equal(m.rows[0].led, 'ok'); assert.equal(m.rows[0].text, 'hook 正常'); assert.equal(m.rows[1].text, '待核实');
            assert.match(m.extraHint, /Codex/); assert.match(m.extraHint, /仍开启/);
            m = AR.notifyModel(list, null, { showExtraNotify: true }, now);
            assert.equal(m.extraHint, ''); assert.equal(m.rows.length, 4);
            const broken = { items: [{ kind: 'Qoder', displayName: 'Qoder', isInstalled: true, isEnabled: true, hookBroken: true }] };
            assert.match(AR.notifyModel(broken, null, {}, now).extraHint, /Qoder 的通知 hook 失效/);
            // OpenCode 是插件:「已加载」只来自它自己的日志(detail 不含「核实」);失效同样按插件说。
            const plugin = (extra) => AR.notifyModel({ items: [{ kind: 'OpenCode', displayName: 'OpenCode', isInstalled: true, isEnabled: true, hookBroken: false, detail: '已安装,OpenCode 已加载(日志 11-02 10:00)', ...extra }] }, null, {}, now).rows[0];
            assert.equal(plugin().text, '插件已加载'); assert.equal(plugin().led, 'ok');
            assert.equal(plugin({ hookBroken: true, detail: 'OpenCode 拒绝加载 AI Resume 通知插件' }).text, '插件失效');
            const claudeBroken = AR.notifyModel({ items: [{ kind: 'ClaudeCode', displayName: 'Claude Code', isInstalled: true, isEnabled: true, hookBroken: true, detail: 'x' }] }, null, {}, now).rows[0];
            assert.equal(claudeBroken.text, 'hook 失效'); assert.equal(claudeBroken.led, 'bad');
            // 探测本身失败(配置正被改写、被占用):不能说「已关闭」或「未检测到」,开关保持可点。
            const unreadable = { items: [{ kind: 'ClaudeCode', displayName: 'Claude Code', isInstalled: true, isEnabled: false, hookBroken: false, unverified: true, detail: '配置读取失败: busy' }] };
            const u = AR.notifyModel(unreadable, null, {}, now).rows[0];
            assert.equal(u.text, '未核实'); assert.ok(u.installed); assert.match(u.title, /配置读取失败/);
            assert.equal(u.on, null, '开没开不知道:开关既不画开也不画关');
            // 收进菜单的通知源读不出配置:主界面同样要留一句。
            const hiddenUnknown = { items: [{ kind: 'Codex', displayName: 'Codex', isInstalled: false, isEnabled: false, unverified: true, detail: 'busy' }] };
            assert.match(AR.notifyModel(hiddenUnknown, null, {}, now).extraHint, /Codex 通知源状态未核实/);

            const base = { larkCliFound: true, recipientSet: true, recipientMasked: 'ou_0123…cdef', appIdMasked: 'cli_a1…7f', credentialSource: 'env' };
            const healthy = { ...base, health: { state: 'healthy', lastSuccessAtUnix: now - 60 } };
            m = AR.notifyModel(list, { ...healthy, settingsVerified: true }, {}, now, true);
            assert.equal(m.robot.text, '可送达'); assert.equal(m.robot.led, 'ok');
            assert.equal(m.note, '发给 ou_0123…cdef'); assert.match(m.robot.title, /应用 cli_a1…7f/);
            // 认不出名字时如实写遮蔽后的 open_id,悬停说清没认出来;认出了就写名字,open_id 进悬停
            assert.match(m.noteTitle, /暂未认出/);
            m = AR.notifyModel(list, { ...healthy, settingsVerified: true, recipientName: '张三' }, {}, now, true);
            assert.equal(m.note, '发给 张三'); assert.equal(m.noteTitle, '张三 · open_id ou_0123…cdef');
            // 超长名字截短,窄右栏一行放得下
            assert.equal(AR.notifyModel(list, { ...healthy, recipientName: '一二三四五六七八九十甲乙丙丁' }, {}, now, true).note, '发给 一二三四五六七八九十甲…');
            // 对话框状态行用的原因不带应用标识(应用与收件人在对话框里各有一行)
            assert.doesNotMatch(m.dialogWhy, /cli_a1/);
            // 通知由后台 Worker 投递:它不在时历史上的成功记录也不能让这一行显示「可送达」。
            const down = AR.notifyModel(list, healthy, {}, now, false).robot;
            assert.equal(down.led, 'bad'); assert.equal(down.text, '后台服务未运行');
            assert.equal(AR.notifyModel(list, healthy, {}, now, null).robot.text, '未核实', '核验不出 Worker 是否在跑就不能说可送达');
            assert.notEqual(AR.notifyModel(list, healthy, {}, now, undefined).robot.text, '可送达', 'arm.get 还没读到(或读失败)时同样不能说可送达');
            assert.notEqual(AR.notifyModel(list, healthy, {}, now).robot.led, 'ok');
            // 成功指纹比不出来(settingsVerified 为 null):核对不上就不能说可送达。
            assert.equal(AR.notifyModel(list, { ...healthy, settingsVerified: null }, {}, now, true).robot.text, '待核实');
            // 最近一次投递失败(条目级)或成功之后改过设置:历史成功不再让这一行显示绿色。
            const failedLast = AR.notifyModel(list, { ...healthy, health: { ...healthy.health, lastAttemptOk: false, lastErrorClass: 'permission_or_recipient' } }, {}, now, true).robot;
            assert.equal(failedLast.led, 'wait'); assert.equal(failedLast.text, '最近投递失败');
            const changed = AR.notifyModel(list, { ...healthy, settingsVerified: false }, {}, now, true).robot;
            assert.equal(changed.text, '设置已变更');
            assert.equal(AR.notifyModel(list, { ...healthy, settingsVerified: true }, {}, now, true).robot.text, '可送达');
            // 读不到通知源状态:主通知源留「未核实」占位行,开关禁用,不能整块消失。
            m = AR.notifyModel({ items: [], error: '请求超时' }, healthy, {}, now, true);
            assert.deepEqual(m.rows.map(r => r.text), ['未核实', '未核实']); assert.ok(m.rows.every(r => !r.installed));
            const blocked = AR.notifyModel(list, { ...base, health: { state: 'blocked', reason: 'keychain_unavailable', lastErrorCode: 1 } }, {}, now).robot;
            assert.equal(blocked.led, 'bad'); assert.equal(blocked.text, AR.DELIVERY_REASON.keychain_unavailable);
            // 换令牌路径(ADR-0007)的熔断原因都要有自己的文案与说明，不能落成笼统的「投递受阻」。
            for (const reason of ['credential_unreadable', 'token_unexpected', 'cli_contract', 'auth_config', 'network', 'network_timeout', 'rate_limit']) {
                const r = AR.notifyModel(list, { ...base, health: { state: 'blocked', reason } }, {}, now).robot;
                assert.ok(AR.DELIVERY_REASON[reason], reason); assert.equal(r.text, AR.DELIVERY_REASON[reason]);
                assert.ok(AR.DELIVERY_DETAIL[reason], reason); assert.ok(r.title.includes(AR.DELIVERY_DETAIL[reason]), reason);
            }
            // 换令牌这一步失败与 lark-cli 失败同名类别:悬停标出是哪一段、细类是什么。
            const tokenBlocked = AR.notifyModel(list, { ...base, health: { state: 'blocked', reason: 'network', lastErrorType: 'tenant_token', lastErrorSubtype: 'server_error:http_502@direct' } }, {}, now).robot;
            assert.match(tokenBlocked.title, /换取令牌时失败/); assert.match(tokenBlocked.title, /server_error:http_502@direct/);
            assert.doesNotMatch(AR.notifyModel(list, { ...base, health: { state: 'blocked', reason: 'network', lastErrorType: 'network' } }, {}, now).robot.title, /换取令牌时/);
            // 副本在却读不出:投递会拒发、不改用钥匙串——显红，压过历史成功;也不能说成「lark-cli 默认应用」。
            const copyUnreadable = AR.notifyModel(list, { ...healthy, appIdMasked: null, credentialUnreadable: true, settingsVerified: true }, {}, now, true);
            assert.equal(copyUnreadable.robot.led, 'bad'); assert.equal(copyUnreadable.robot.text, AR.DELIVERY_REASON.credential_unreadable);
            assert.equal(copyUnreadable.app, ''); assert.doesNotMatch(copyUnreadable.robot.title, /默认应用/);
            assert.equal(AR.notifyModel(list, { ...base, appIdMasked: null, credentialSource: 'keychain', health: null }, {}, now, true).app, 'lark-cli 默认应用');
            assert.equal(AR.notifyModel(list, { ...base, health: null }, {}, now, true).robot.text, '待核实');
            const keychainOnly = AR.notifyModel(list, { ...base, credentialSource: 'keychain', health: null }, {}, now, true).robot;
            assert.equal(keychainOnly.led, 'wait'); assert.equal(keychainOnly.text, '未存凭据副本'); assert.match(keychainOnly.title, /后台服务/);
            assert.equal(AR.notifyModel(list, { ...base, health: null }, {}, now).robot.text, '核验中…');
            assert.equal(AR.notifyModel(list, { ...base, recipientSet: false }, {}, now).robot.led, 'bad');
            assert.equal(AR.notifyModel(list, { ...base, larkCliFound: false }, {}, now).robot.led, 'bad');
            assert.match(AR.notifyModel(list, { ...base, health: { state: 'healthy', lastSuccessAtUnix: now, overdue: 2, dead: 1 } }, {}, now).note, /待发 2\s· 未送达 1/);
            // 正常的短暂等待(Worker 报 overdue 0)不提示:这一行不出现「待发」,悬停也不提;健康文件还没有这个字段时同样不提示。
            for (const health of [{ state: 'healthy', lastSuccessAtUnix: now, overdue: 0 }, { state: 'healthy', lastSuccessAtUnix: now }]) {
                m = AR.notifyModel(list, { ...base, health }, {}, now);
                assert.equal(m.note, '发给 ou_0123…cdef'); assert.doesNotMatch(m.noteTitle, /发出去/);
            }

            assert.equal(AR.workerModel({ workerRunning: true }).cls, 'ok');
            assert.equal(AR.workerModel({ workerRunning: false }).cls, 'bad');
            assert.equal(AR.workerModel({ workerRunning: null }).text, '后台服务未核实');
            assert.equal(AR.workerModel(null).text, '');
            """);

    [Fact]
    public void 待发只看卡住的条数_从健康状态到界面一路对得上()
    {
        // 走真实投影:字段名或映射对不上时界面会静默不显示,只测视图模型发现不了。队列里共 5 条,卡住的 2 条。
        string channel = JsonSerializer.Serialize(AiResume.Gui.ControlPlaneBridge.ChannelPayload(new AiResume.Worker.Notifications.NotifyChannelStatus(
            LarkCliFound: true, CredentialSource: "env", AppIdMasked: "cli_a1…7f", LegacyCredentialAvailable: false,
            RecipientSet: true, RecipientMasked: "ou_0123…cdef",
            Health: new AiResume.Worker.Notifications.DeliveryHealth { State = "healthy", Backlog = 5, Overdue = 2 },
            RecipientName: "张三")));

        RunViewModel($$"""
            const now = Math.floor(Date.now() / 1000);
            const m = AR.notifyModel({ items: [] }, {{channel}}, {}, now, true);
            assert.equal(m.note, '发给 张三 · 待发 2');
            assert.equal(m.noteTitle, '张三 · open_id ou_0123…cdef · 2 条通知等了 2 分钟以上还没发出去');
            """);
    }

    [Fact]
    public async Task 截图演示态的飞书机器人行显示可送达()
    {
        // 首页截图拍的就是演示态:把合成应答原样交给视图模型，与真实窗口走同一条判定(worker 取 arm.get 的 workerRunning)。
        var bridge = new AiResume.Gui.ControlPlaneBridge(demoMode: true);
        string list = await DemoPayloadJson(bridge, "notifications.list");
        string channel = await DemoPayloadJson(bridge, "notify.channel");
        string arm = await DemoPayloadJson(bridge, "arm.get");

        RunViewModel($$"""
            const now = Math.floor(Date.now() / 1000);
            const robot = AR.notifyModel({{list}}, {{channel}}, {}, now, ({{arm}}).workerRunning).robot;
            assert.equal(robot.text, '可送达'); assert.equal(robot.led, 'ok');
            """);
    }

    [Fact]
    public void 队列每项目模型_沿用会话或手选_读不出就不能开启续跑_开启后固定()
        => RunViewModel("""
            const now = 1800000000;
            const models = [{ id: 'claude-opus-5-5', name: 'Claude Opus 5.5' }, { id: 'claude-fable-5-1', name: 'Claude Fable 5.1' }];
            const base = { now, armed: false, models, catalogVerified: true, chosen: '' };
            const item = { name: 'ledger-api', path: 'C:\\demo\\ledger-api', lastUsed: '8/7 23:05' };
            let r = AR.rowModel(item, { ...base, preview: { sessionModel: 'claude-opus-5-5', evidence: 'interrupted', interruptedAtUnix: now - 600, session: 'idle' } });
            assert.equal(r.options[0].label, '沿用会话:Opus 5.5'); assert.ok(r.armable); assert.equal(r.effectiveModel, 'claude-opus-5-5');
            assert.equal(r.status.cls, 'wait'); assert.match(r.status.text, /被限额打断/);

            r = AR.rowModel(item, { ...base, preview: { sessionModel: 'claude-retired-4', evidence: 'clear', session: 'idle' } });
            assert.ok(r.needsChoice); assert.ok(!r.armable);
            r = AR.rowModel(item, { ...base, chosen: 'claude-fable-5-1', preview: { sessionModel: 'claude-retired-4', evidence: 'clear', session: 'idle' } });
            assert.ok(r.armable); assert.equal(r.effectiveModel, 'claude-fable-5-1');

            r = AR.rowModel(item, { ...base, preview: { problem: '没有可核实的 claudecode 会话', evidence: 'none', session: 'n/a' } });
            assert.ok(!r.armable); assert.equal(r.status.cls, 'bad');
            r = AR.rowModel(item, { ...base, catalogVerified: false, preview: { sessionModel: 'claude-opus-5-5', evidence: 'clear', session: 'idle' } });
            assert.ok(!r.armable);
            // 目录没读出来(令牌过期、限流)时 models 是空的:手选不能被判成「已下线」,也不能丢,显示成待核实占位项。
            r = AR.rowModel(item, { ...base, models: [], catalogVerified: false, chosen: 'claude-fable-5-1', preview: { sessionModel: 'claude-opus-5-5', evidence: 'clear', session: 'idle' } });
            assert.equal(r.value, 'claude-fable-5-1'); assert.ok(!r.armable);
            assert.ok(!r.options.some(o => o.value === '__gone'));
            assert.ok(r.options.some(o => o.value === 'claude-fable-5-1' && /待核实/.test(o.label)));
            assert.equal(r.status.text, '模型目录未核实');
            r = AR.rowModel(item, { ...base });
            assert.ok(!r.armable, '会话事实还没读到就不能开启续跑');
            r = AR.rowModel(item, { ...base, picked: false, preview: { sessionModel: 'claude-opus-5-5', evidence: 'clear', session: 'idle' } });
            assert.equal(r.mode, 'idle', '没勾选的行不出模型下拉'); assert.ok(!r.armable); assert.match(r.status.text, /最近会话/);
            r = AR.rowModel(item, { ...base, preview: { sessionModel: 'claude-opus-5-5', evidence: 'interrupted', interruptedAtUnix: now - 600, session: 'in-use' } });
            assert.equal(r.status.text, '被打断 · 会话开着'); assert.match(r.status.title, /关闭后才会自动续跑/);

            r = AR.rowModel(item, { ...base, armed: true, armProject: { modelId: 'claude-fable-5-1', modelName: 'Claude Fable 5.1', modelSource: 'session',
              category: 'waiting', reasonText: '等额度', hint: 'Fable 周额度已用尽', resetAtUnix: now + 3600 } });
            assert.equal(r.mode, 'fixed'); assert.equal(r.modelLabel, 'Fable 5.1'); assert.match(r.modelTitle, /^模型 ID claude-fable-5-1 · 跟随会话 · 本轮固定$/);
            assert.match(r.status.text, /^等额度 · \d/); assert.equal(r.status.cls, 'wait');
            assert.match(r.status.title, /Fable 周额度已用尽;预计 .* 起续跑/);
            r = AR.rowModel(item, { ...base, armed: true, armProject: { modelId: 'claude-fable-5-1', category: 'waiting', reasonText: '等额度', resetAtUnix: now - 60 } });
            assert.equal(r.status.text, '等额度', '已过的重置时间不再当预计时间显示');
            // 手选的模型已不在实时目录:当作没选,要求重选,不得提交旧 ID。
            r = AR.rowModel(item, { ...base, chosen: 'claude-retired-4', preview: { sessionModel: 'claude-opus-5-5', evidence: 'clear', session: 'idle' } });
            assert.ok(r.needsChoice); assert.equal(r.value, '__gone'); assert.equal(r.options[0].value, '__gone'); assert.match(r.status.text, /已下线/);
            assert.ok(!r.armable, '手选的模型下线了必须重选,不能悄悄改用会话模型开启续跑'); assert.equal(r.effectiveModel, '');
            assert.equal(AR.rowModel(item, { ...base, armed: true, armProject: null }).mode, 'none');
            // 在续跑队列里却没有逐项目数据(状态库读不出):不能肯定地说「未加入本轮续跑」。
            r = AR.rowModel(item, { ...base, armed: true, armProject: null, inCycle: true });
            assert.equal(r.status.text, '状态未核实'); assert.equal(r.status.cls, 'wait');
            assert.equal(AR.rowModel(item, { ...base, armed: true, armProject: null, inCycle: false }).status.text, '未加入本轮续跑');

            const req = AR.armRequest([
              { path: 'C:\\a', chosen: '', effectiveModel: 'claude-opus-5-5' },
              { path: 'C:\\b', chosen: 'claude-fable-5-1', effectiveModel: 'claude-fable-5-1' },
            ], 'claude-subscription', true);
            assert.equal(req.projectModels['C:\\a'], ''); assert.equal(req.projectModels['C:\\b'], 'claude-fable-5-1');
            assert.equal(req.resumeModel, 'claude-opus-5-5'); assert.ok(req.continuous); assert.deepEqual(req.paths, ['C:\\a', 'C:\\b']);
            assert.equal(AR.pickSummary([{ effectiveModel: 'claude-opus-5-5' }, { effectiveModel: 'claude-opus-5-5' }, { effectiveModel: 'claude-fable-5-1' }], models),
              '已选 3 个 · Opus 5.5 ×2 · Fable 5.1 ×1');

            // 供应商下拉:Codex 跟随「显示 Codex」偏好;已开启续跑时只剩续跑目标。
            const catalog = [{ id: 'claude-subscription', agent: 'claudecode', resumable: true }, { id: 'codex-official', agent: 'codex', resumable: true },
              { id: 'deepseek', agent: 'opencode', resumable: false }];
            assert.deepEqual(AR.providerOptions(catalog, {}, null).map(p => p.id), ['claude-subscription']);
            assert.deepEqual(AR.providerOptions(catalog, { showCodex: true }, null).map(p => p.id), ['claude-subscription', 'codex-official']);
            assert.deepEqual(AR.providerOptions(catalog, {}, { armed: true, resumeTarget: { providerId: 'codex-official' } }).map(p => p.id), ['codex-official']);
            """);

    [Fact]
    public void 临时工作区显示会话名_没有就写临时会话_其余项目照旧用目录名()
    {
        // 页面接线:队列行、续跑预览都经视图模型取名字,行的第二行与读屏文本也从它来;状态灯直接用续跑项自带的名字。
        string html = File.ReadAllText(RepositoryFile("csharp", "src", "AiResume.Gui", "wwwroot", "index.html"));
        Assert.Contains("const label = AR.rowLabel(it, ctx);", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"nm\" title=\"${esc(label.title)}\">${esc(label.text)}", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"pa\" title=\"${esc(label.subTitle)}\">${esc(label.sub)}</span>", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"选择 ${esc(label.aria)}\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"从队列移除 ${esc(label.aria)}\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"${esc(label.aria)} 的续跑模型\"", html, StringComparison.Ordinal);
        Assert.Contains("label: AR.projectLabel(p, 20)", html, StringComparison.Ordinal);
        Assert.Contains("label: AR.rowLabel(it, ctx, 20)", html, StringComparison.Ordinal);
        Assert.Contains("<td title=\"${esc(r.label.title)}\">${esc(r.label.text)}</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("esc(it.name)", html, StringComparison.Ordinal);

        RunViewModel("""
            const scratchPath = 'C:\\Users\\u\\AppData\\Local\\Claude-Data\\claude_x\\scratch-workspaces\\g1\\g2\\scratch-2026-10-28-f22194';
            const named = { name: 'scratch-2026-10-28-f22194', path: scratchPath, scratch: true, sessionName: '整理发布说明' };
            let l = AR.projectLabel(named);
            assert.equal(l.text, '整理发布说明');
            assert.match(l.title, /「整理发布说明」/); assert.match(l.title, /临时工作区 scratch-2026-10-28-f22194$/);
            // 第二行写「临时工作区 <目录名>」(完整路径太长,窄列里能区分两行的目录名会被省略号截掉),完整路径进悬停;读屏文本也带目录名。
            assert.equal(l.sub, '临时工作区 scratch-2026-10-28-f22194'); assert.equal(l.subTitle, scratchPath);
            assert.equal(l.aria, '整理发布说明(临时工作区 scratch-2026-10-28-f22194)');
            // 没有会话名(读不到、会话没起名、只有空白):写「临时会话」,不露目录名;悬停、第二行与读屏文本说明它是哪个目录。
            for (const sessionName of [undefined, null, '', '   ', 42]) {
              l = AR.projectLabel({ ...named, sessionName });
              assert.equal(l.text, '临时会话'); assert.match(l.title, /临时工作区 scratch-2026-10-28-f22194$/); assert.doesNotMatch(l.title, /「/);
              assert.equal(l.aria, '临时会话(临时工作区 scratch-2026-10-28-f22194)');
            }
            const other = AR.projectLabel({ name: 'scratch-2026-10-29-03a48e', path: scratchPath.replace('10-28-f22194', '10-29-03a48e'), scratch: true });
            assert.notEqual(other.aria, AR.projectLabel({ ...named, sessionName: null }).aria, '两行都叫「临时会话」时读屏文本仍能区分');
            assert.notEqual(other.sub, AR.projectLabel({ ...named, sessionName: null }).sub);
            // 判据在后端(ProjectNames):没有 scratch 标记的一律用目录名,哪怕目录名长得像临时工作区、或带着会话名。
            assert.equal(AR.projectLabel({ name: 'scratch-2026-10-29-03a48e', path: 'C:\\Users\\u\\scratch-2026-10-29-03a48e', sessionName: '不该用它' }).text, 'scratch-2026-10-29-03a48e');
            l = AR.projectLabel({ name: 'ledger-api', path: 'C:\\demo\\ledger-api', scratch: false });
            assert.deepEqual([l.text, l.title, l.sub, l.subTitle, l.aria], ['ledger-api', 'ledger-api', 'C:\\demo\\ledger-api', 'C:\\demo\\ledger-api', 'ledger-api'],
              '普通项目与改动前逐字一致:名字与悬停是目录名,第二行是完整路径');
            assert.equal(AR.projectLabel({ name: 'ledger-api', path: 'C:\\demo\\ledger-api' }, 4).text, 'ledger-api', '目录名不截断');
            assert.equal(AR.projectLabel({ name: '', path: 'D:\\' }).text, 'D:\\', '目录名为空(盘符根)时退回路径');
            // 一行还要放下原因的地方按字截断会话名:超过 20 个留 19 个加「…」,不切断表情(与飞书通知同一算法);队列行不截,样式省略、悬停看全。
            const long = '一个非常非常长的会话名字超过了二十个字的上限';
            assert.equal(AR.projectLabel({ ...named, sessionName: long }, 20).text, '一个非常非常长的会话名字超过了二十个字…');
            assert.equal(AR.projectLabel({ ...named, sessionName: long }).text, long);
            assert.match(AR.projectLabel({ ...named, sessionName: long }, 20).title, new RegExp('「' + long + '」'));
            assert.equal(AR.projectLabel({ ...named, sessionName: '恰好二十个字的会话名字一二三四五六七八九' }, 20).text, '恰好二十个字的会话名字一二三四五六七八九');
            const family = '\u{1F468}\u200D\u{1F469}\u200D\u{1F467}\u200D\u{1F466}';
            assert.equal(AR.projectLabel({ ...named, sessionName: family.repeat(21) }, 20).text, family.repeat(19) + '…');

            // 队列行用哪个会话的名字:这一行说的是哪个会话就用哪个。已开启续跑时用开启时绑定的会话(arm.get 按会话 ID 读的),
            // 读不到就写「临时会话」,不拿目录里最新会话(可能是开启续跑后 fork 出来的)的名字顶替;未开启时用目录里最近的会话。
            const queueRow = { ...named, sessionName: '整理发布说明 (fork)' };
            const boundItem = { path: scratchPath, name: 'scratch-2026-10-28-f22194', scratch: true, sessionName: '整理发布说明' };
            assert.equal(AR.rowLabel(queueRow, { armed: false, armProject: null }).text, '整理发布说明 (fork)');
            assert.equal(AR.rowLabel(queueRow, { armed: true, armProject: boundItem }).text, '整理发布说明');
            assert.equal(AR.rowLabel(queueRow, { armed: true, armProject: { ...boundItem, sessionName: undefined } }).text, '临时会话');
            assert.equal(AR.rowLabel(queueRow, { armed: true, armProject: null }).text, '整理发布说明 (fork)', '未加入本轮续跑的行照旧');
            assert.equal(AR.rowLabel(queueRow, { armed: true, armProject: boundItem }, 4).text, '整理发…');
            const plain = { name: 'ledger-api', path: 'C:\\demo\\ledger-api', scratch: false };
            assert.equal(AR.rowLabel(plain, { armed: true, armProject: { path: plain.path, name: 'ledger-api', scratch: false } }).text, 'ledger-api');

            // 状态灯点名项目时用续跑项自带的名字(开启续跑时绑定的那个会话,截到 20 字);不是临时工作区的照旧用目录名。
            const now = 1800000000;
            const target = { providerId: 'claude-subscription', agent: 'claudecode', modelId: 'claude-opus-5-5' };
            const waiting = { armed: true, selected: [scratchPath], resumeTarget: target, phase: 'waiting', engine: 'Alive',
              projects: [{ ...boundItem, sessionName: long, status: 'limited', reason: 'session-in-use', reasonText: '会话开着 · 关掉才续跑' }] };
            assert.equal(AR.beaconModel(waiting, null, now).sub, '一个非常非常长的会话名字超过了二十个字… 会话开着 · 关掉才续跑');
            const unnamed = { ...waiting, projects: [{ ...waiting.projects[0], sessionName: undefined }] };
            assert.equal(AR.beaconModel(unnamed, null, now).sub, '临时会话 会话开着 · 关掉才续跑');
            const unmarked = { ...waiting, projects: [{ ...waiting.projects[0], scratch: undefined }] };
            assert.equal(AR.beaconModel(unmarked, null, now).sub, 'scratch-2026-10-28-f22194 会话开着 · 关掉才续跑', '没有临时工作区标记就照旧用目录名');
            const running = { ...waiting, phase: 'resuming', projects: [{ ...waiting.projects[0], status: 'running', modelId: 'claude-opus-5-5' }] };
            assert.equal(AR.beaconModel(running, null, now).sub, '一个非常非常长的会话名字超过了二十个字… · Opus 5.5');
            const rearm = { ...waiting, projects: [{ ...waiting.projects[0], category: 'failure', reason: 'quota:provider-changed', reasonText: '账号已变化 · 重新开启' }] };
            assert.equal(AR.beaconModel(rearm, null, now).sub, '一个非常非常长的会话名字超过了二十个字… 账号已变化 · 重新开启');
            const unsettled = { ...waiting, projects: [{ ...waiting.projects[0], status: null, category: 'waiting', reasonText: '会话记录未核实' }] };
            assert.equal(AR.beaconModel(unsettled, null, now).sub, '一个非常非常长的会话名字超过了二十个字… 会话记录未核实');
            """);
    }

    [Fact]
    public void 状态灯_引擎与进程门禁压过一切_登录过期标红_等待原因逐项目说清()
        => RunViewModel("""
            const now = 1800000000;
            const target = { providerId: 'claude-subscription', agent: 'claudecode', modelId: 'claude-opus-5-5' };
            const armed = (extra) => ({ armed: true, selected: ['C:\\a', 'C:\\b'], resumeTarget: target, phase: 'waiting', projects: [], ...extra });
            assert.equal(AR.beaconModel(null, null, now).head, '正在读取状态');
            assert.equal(AR.beaconModel(armed({ engine: 'NotRunning' }), null, now).cls, 'bad');
            assert.equal(AR.beaconModel(armed({ engine: 'CancelPending' }), null, now).cls, 'bad');
            assert.equal(AR.beaconModel(armed({ engine: 'RunActive' }), null, now).cls, 'wait');
            assert.equal(AR.beaconModel(armed({ engine: 'StateUnverified' }), null, now).head, '续跑状态未核实');
            assert.equal(AR.beaconModel({ armed: false }, null, now).head, '未开启续跑');
            assert.equal(AR.beaconModel(armed({ resumeTarget: null }), null, now).cls, 'bad');

            const expired = AR.loginModel({ verdict: 'LoginExpired' }, now);
            assert.equal(AR.beaconModel(armed({ engine: 'Healthy' }), expired, now).cls, 'bad');
            // Codex 周期的额度来自 ChatGPT 账号:Claude 没登录不能把它的状态灯盖成「Claude 登录已过期」。
            const codexTarget = { providerId: 'codex-official', agent: 'codex', modelId: 'gpt-5.5' };
            assert.notEqual(AR.beaconModel(armed({ engine: 'Healthy', resumeTarget: codexTarget }), expired, now).head.indexOf('Claude 登录'), 0);
            // 服务端拒绝过本机令牌:本地时间戳再新也不能是绿色「有效」。
            const rejected = AR.loginModel({ verdict: 'Ok', serverRejected: true, accountVerified: true }, now);
            assert.equal(rejected.led, 'bad');
            assert.equal(rejected.head, '被服务端拒绝');
            assert.equal(AR.beaconModel(armed({ engine: 'Healthy' }), rejected, now).cls, 'bad');

            let b = AR.beaconModel(armed({ engine: 'Healthy', projects: [
              { name: 'a', status: 'limited', reason: 'quota:limited', reasonText: '等额度', resetAtUnix: now + 7200 },
              { name: 'b', status: 'limited', reason: 'quota:limited', reasonText: '等额度', resetAtUnix: now + 3600 }] }), null, now);
            assert.equal(b.cls, 'wait'); assert.equal(b.head, '等待额度恢复'); assert.match(b.sub, /最早/);
            b = AR.beaconModel(armed({ engine: 'Healthy', projects: [
              { name: 'a', status: 'limited', reason: 'quota:limited', reasonText: '等额度' },
              { name: 'b', status: 'limited', reason: 'session-in-use', reasonText: '会话开着 · 关掉才续跑' }] }), null, now);
            assert.equal(b.head, '等待续跑'); assert.equal(b.sub, 'b 会话开着 · 关掉才续跑 · 共 2 个在等');
            const expiring = AR.loginModel({ verdict: 'LoginExpiring', loginExpiresAtUnix: now + 86400 }, now);
            b = AR.beaconModel(armed({ engine: 'Healthy', projects: [{ name: 'a', status: '', category: 'idle' }] }), expiring, now);
            assert.equal(b.cls, 'wait'); assert.match(b.sub, /^Claude 登录 .+ 到期$/);
            b = AR.beaconModel(armed({ engine: 'Healthy', phase: 'resuming', projects: [{ name: 'a', status: 'running', modelId: 'claude-opus-5-5' }] }), null, now);
            assert.equal(b.cls, 'on'); assert.equal(b.head, '正在续跑'); assert.match(b.sub, /Opus 5.5/);
            b = AR.beaconModel(armed({ engine: 'Healthy', projects: [{ name: 'a', status: 'exit-null', category: 'failure' }] }), null, now);
            assert.equal(b.cls, 'bad'); assert.match(b.head, /未确认完成/);
            b = AR.beaconModel(armed({ engine: 'Healthy', projects: [{ name: 'a', status: '', category: 'idle' }] }), null, now);
            assert.equal(b.head, '监视中');
            // 未启动(找不到程序或目录,下一轮自动重试)不是「不会再自动续跑」的执行后失败。
            b = AR.beaconModel(armed({ engine: 'Alive', projects: [{ name: 'a', status: 'limited', category: 'failure', reason: 'not-started:no-claude', reasonText: '找不到程序或目录' }] }), null, now);
            assert.equal(b.cls, 'wait'); assert.match(b.sub, /找不到程序或目录/);
            b = AR.beaconModel(armed({ engine: 'Alive', projects: [{ name: 'a', status: 'limited', category: 'failure', reason: 'quota:provider-changed', reasonText: '账号已变化 · 重新开启' }] }), null, now);
            assert.equal(b.cls, 'bad'); assert.equal(b.head, '需要重新开启续跑');
            // 还在核对 / 会话记录未核实:后台服务不会放行,不得说「尚未被限额打断」。
            b = AR.beaconModel(armed({ engine: 'Alive', projects: [{ name: 'a', status: null, category: 'waiting', reason: 'evidence-unverified', reasonText: '会话记录未核实' }] }), null, now);
            assert.equal(b.cls, 'wait'); assert.equal(b.head, '等待核对');
            // 后台服务还没接手新一轮:不能说「监视中」。
            b = AR.beaconModel(armed({ engine: 'Alive', phase: '', projects: [{ name: 'a', category: 'idle' }] }), null, now);
            assert.equal(b.head, '待初始化'); assert.match(b.sub, /后台服务还没接手这一轮/);
            b = AR.beaconModel(armed({ engine: 'Alive', phase: 'blocked', projects: [] }), null, now);
            assert.equal(b.head, '本轮不再续跑'); assert.match(b.sub, /停止续跑.*重新开启/);
            b = AR.beaconModel(armed({ engine: 'Stalled', probeAgeSeconds: 1800 }), null, now);
            assert.equal(b.head, '续跑监视卡住', '后台服务进程还在(页脚绿),卡住的是续跑监视'); assert.equal(b.sub, '已 30 分钟未核验额度');
            // 有同名进程但常驻 Worker 不应答:不说监视中，也不报红。
            b = AR.beaconModel(armed({ engine: 'WorkerUnverified', projects: [{ name: 'a', category: 'idle' }] }), null, now);
            assert.equal(b.cls, 'wait'); assert.equal(b.head, '监视状态未核实');
            // Claude Code 走 API 凭据的周期注入的是 API Key:订阅登录过期不能把它的状态灯染红。
            const apiTarget = { providerId: 'claude-api', agent: 'claudecode', modelId: 'deepseek-v4' };
            b = AR.beaconModel(armed({ engine: 'Alive', resumeTarget: apiTarget, projects: [{ name: 'a', status: '', category: 'idle' }] }), expired, now);
            assert.equal(b.head, '监视中');
            // 认不出模型族(额度永远无法核实):不会自己好，要重新开启续跑。
            b = AR.beaconModel(armed({ engine: 'Alive', projects: [{ name: 'a', status: 'limited', category: 'failure', reason: 'quota:unknown', detail: 'model-invalid', reasonText: '模型额度无法核实 · 重新开启' }] }), null, now);
            assert.equal(b.cls, 'bad'); assert.equal(b.head, '需要重新开启续跑');
            """);

    [Fact]
    public void 飞书设置_已保存的先给摘要不给空输入框_名字只认当前收件人_诊断项说中文并分组()
        => RunViewModel("""
            // 已保存的凭据:摘要里看得见遮蔽后的 App ID,App Secret 只说已加密保存(读不回)
            let d = AR.feishuDialogModel({ larkCliFound: true, credentialSource: 'env', appIdMasked: 'cli_a1…7f', recipientSet: true, recipientMasked: 'ou_0123…cdef', recipientName: '张三' });
            assert.equal(d.cred.mode, 'saved'); assert.equal(d.cred.app, 'cli_a1…7f'); assert.match(d.cred.secret, /已加密保存/);
            assert.equal(d.rcpt.mode, 'saved'); assert.equal(d.rcpt.text, '张三 · ou_0123…cdef');
            // 认不出名字:如实说名字未识别,不猜
            d = AR.feishuDialogModel({ credentialSource: 'env', appIdMasked: 'cli_a1…7f', recipientSet: true, recipientMasked: 'ou_0123…cdef' });
            assert.equal(d.rcpt.text, 'ou_0123…cdef · 名字未识别'); assert.match(d.rcpt.title, /不影响投递/);
            // 副本读不出:摘要标红并直接给输入框;只有钥匙串:直接给输入框并说清为什么建议保存一份
            d = AR.feishuDialogModel({ credentialSource: 'env', appIdMasked: null, credentialUnreadable: true, recipientSet: false });
            assert.equal(d.cred.mode, 'broken'); assert.equal(d.cred.cls, 'bad'); assert.equal(d.rcpt.mode, 'empty');
            d = AR.feishuDialogModel({ credentialSource: 'keychain', larkCliFound: true, appIdMasked: null, recipientSet: false });
            assert.equal(d.cred.mode, 'empty'); assert.match(d.cred.hint, /后台服务可能读不到/);
            // 没有副本只说明没保存:lark-cli 也不在时不能说投递在用它
            assert.match(AR.feishuDialogModel({ credentialSource: 'keychain', larkCliFound: false, recipientSet: false }).cred.hint, /先运行 npm i -g/);
            // 还没读到、读失败:不假装已保存
            assert.equal(AR.feishuDialogModel(null).cred.mode, 'loading');
            assert.equal(AR.feishuDialogModel({ error: '超时' }).cred.mode, 'empty');
            assert.match(AR.feishuDialogModel({ error: '超时' }).rcpt.hint, /读不出当前设置/);
            // 各种组合下摘要、更换、表单、取消谁显示:任何组合都不能什么都不显示,也不能既给「更换」又给表单
            const saved = { credentialSource: 'env', appIdMasked: 'cli_a1…7f', larkCliFound: true, recipientSet: true, recipientMasked: 'ou_0123…cdef' };
            const show = (ch, editing) => { const v = AR.feishuDialogModel(ch, editing); return [v.cred.show, v.rcpt.show]; };
            let [c0, r0] = show(saved, {});
            assert.deepEqual(c0, { summary: true, edit: true, form: false, cancel: false, clear: true, legacyImport: false });
            assert.deepEqual(r0, { summary: true, edit: true, form: false, cancel: false });
            [c0, r0] = show(saved, { cred: true, rcpt: true });
            assert.deepEqual(c0, { summary: true, edit: false, form: true, cancel: true, clear: true, legacyImport: false });
            assert.deepEqual(r0, { summary: true, edit: false, form: true, cancel: true });
            // 副本读不出:摘要与表单同时给(摘要标红说原因),没有可取消的,清除仍可达
            [c0] = show({ ...saved, appIdMasked: null, credentialUnreadable: true }, {});
            assert.deepEqual(c0, { summary: true, edit: false, form: true, cancel: false, clear: true, legacyImport: false });
            // 没保存:只给表单;有旧版凭据时给导入
            [c0, r0] = show({ credentialSource: 'keychain', larkCliFound: true, legacyCredentialAvailable: true, recipientSet: false }, {});
            assert.deepEqual(c0, { summary: false, edit: false, form: true, cancel: false, clear: false, legacyImport: true });
            assert.deepEqual(r0, { summary: false, edit: false, form: true, cancel: false });
            // 还没读到:只说读取中,不给可能把已保存内容覆盖掉的表单
            [c0, r0] = show(null, { cred: true, rcpt: true });
            assert.deepEqual(c0, { summary: true, edit: false, form: false, cancel: false, clear: false, legacyImport: false });
            assert.deepEqual(r0, { summary: true, edit: false, form: false, cancel: false });
            // 对话框状态行不让人「在设置里」做事:人已经在设置里了
            const inDialog = AR.notifyModel(null, { larkCliFound: true, recipientSet: true, recipientMasked: 'x', credentialSource: 'keychain', health: { state: 'blocked', reason: 'keychain_unavailable' } }, {}, 1793640000, true);
            assert.doesNotMatch(inDialog.dialogWhy, /在「设置…」里/); assert.match(inDialog.dialogWhy, /在下面/);
            // 诊断:AI Resume 自己的核验与 lark-cli 自检分组;标签说中文、原名进悬停;认不出的照原名
            const c = AR.checkModel({ botReady: true, credentialSource: 'env', checks: [
              { name: 'tenant_token', status: 'pass', message: '飞书已发放 tenant_access_token' },
              { name: 'bot_api', status: 'pass', message: 'ok' },
              { name: 'cli_version', status: 'pass', message: '1.0.81' },
              { name: 'cli_update', status: 'warn', message: '1.0.81 → 1.0.98 available' },
              { name: 'brand_new_check', status: 'skip', message: 'x' },
            ] });
            assert.deepEqual(c.own.map(r => r.label), ['换取令牌', '机器人接口']);
            assert.deepEqual(c.cli.map(r => r.label), ['lark-cli 版本', 'lark-cli 新版本', 'brand_new_check']);
            assert.equal(c.cli[0].name, 'cli_version');
            assert.equal(c.cli[1].text, '有新版 1.0.98(当前 1.0.81),在终端运行 npm i -g @larksuite/cli@1.0.98 升级');
            assert.equal(c.cli[1].led, 'wait'); assert.equal(c.cli[2].led, '');
            assert.equal(c.summary, '机器人身份就绪 · 凭据来源 AI Resume 机器范围副本');
            // 有副本时 lark-cli 自检只是参考;没有副本时就绪就由它决定,不能写「仅供参考」
            assert.match(c.cliTitle, /仅供参考.*不是 Claude/);
            assert.match(AR.checkModel({ botReady: true, credentialSource: 'keychain', checks: [] }).cliTitle, /决定机器人是否就绪.*不是 Claude/);
            assert.equal(AR.checkModel({ botReady: false, checks: [] }).summary, '机器人身份未就绪 · 凭据来源 无');
            """);

    /// <summary>演示模式下一种请求的应答 payload(JSON 原文),可直接嵌进断言脚本。</summary>
    private static async Task<string> DemoPayloadJson(AiResume.Gui.ControlPlaneBridge bridge, string type)
    {
        string response = await bridge.HandleAsync($$"""{"id":"demo","type":"{{type}}"}""", CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("payload").GetRawText();
    }

    /// <summary>把 script#vm 放进 Node 的隔离上下文，再执行断言脚本;任何断言失败都让进程以非 0 退出。</summary>
    [Fact]
    public void 子代理预检_生效只认后端心跳判定_设置刚更新不催人_旧版要重开单独说_卡片不露术语与版本串()
        => RunViewModel("""
            const now = 1793640000;
            assert.equal(AR.budgetModel(null, now).side.head, '读取中…');
            let m = AR.budgetModel({ error: '读不到心跳目录' }, now);
            assert.equal(m.side.head, '未核实'); assert.equal(m.side.led, ''); assert.equal(m.side.value, '');
            const base = { mode: 'shadow', configVersion: 3, reasons: [], issue: '', behind: {}, readings: [], prices: [], decisions: [], counts: {}, coverage: { total: 0 }, avoided: {}, pending: [] };
            // 卡片上任何一句都不出现内部术语、版本串或模式原名(悬停与详情里才有)
            const plain = s => { for (const t of [s.head, s.value, s.note]) assert.doesNotMatch(t, /mod|影子|shadow|enforce|observe|v\d|\d+\.\d+/, t); };
            // 一行左边模式、右边状态(带颜色),和「完成通知」各行同一个排法;「试运行」不用解释,悬停里说清只记录、不拦截
            m = AR.budgetModel({ ...base, status: 'effective', freshSessions: 2 }, now);
            assert.equal(m.side.led, 'ok'); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '生效中'); assert.equal(m.side.valueCls, 'ok');
            assert.match(m.side.title, /只记录、不拦截/); assert.match(m.side.title, /活跃会话 2 个/);
            // 正常生效时说明行(灰色)放判断次数,带单位;没有判断记录如实说「没有记录」,不说「没派发过」
            assert.equal(m.side.note, '近 7 天没有判断记录'); assert.equal(m.side.noteCls, '');
            assert.match(m.side.title, /最近 7 天没有子代理派发记录/); plain(m.side);
            // 详情对话框:左边模式、右边状态(带颜色)
            assert.deepEqual(m.dlg, { led: 'ok', head: '试运行', value: '生效中', cls: 'ok' });
            // 只装好、没有会话加载:不能说生效,并说清要新开会话(灰色,不是故障)
            m = AR.budgetModel({ ...base, status: 'waiting', reasons: ['最近 3 分钟没有会话在跑预检'] }, now);
            assert.equal(m.side.led, 'wait'); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '等新会话'); assert.equal(m.side.valueCls, 'wait');
            assert.match(m.side.note, /新开的 Claude Code 会话/); assert.equal(m.side.noteCls, ''); plain(m.side);
            // 设置刚更新、心跳还没轮到:「切换中」琥珀灯但不催人(说明行灰色,约 1 分钟内跟上),绝不点绿
            m = AR.budgetModel({ ...base, status: 'switching', behind: { settling: 2 }, reasons: ['2 个会话还没轮到重读刚更新的设置,约 1 分钟内跟上'] }, now);
            assert.equal(m.side.led, 'wait'); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '切换中');
            assert.match(m.side.note, /约 1 分钟内跟上/); assert.equal(m.side.noteCls, ''); plain(m.side);
            // 跑旧版的会话要重开才换:琥珀说明行直接说做什么;次数与版本串只在悬停里
            const oldMod = ['4 个会话跑的是旧版 mod 0.2.0(已装 0.3.0):会话只在启动时加载 mod,重开这些会话后生效'];
            m = AR.budgetModel({ ...base, status: 'partial', behind: { modMismatch: 4, modAllOlder: true }, reasons: oldMod, counts: { allow: 7 } }, now);
            assert.equal(m.side.led, 'wait'); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '部分生效'); assert.equal(m.side.valueCls, 'wait');
            assert.equal(m.side.note, '4 个会话还在用旧版,重开后生效'); assert.equal(m.side.noteCls, 'warn'); plain(m.side);
            assert.match(m.side.title, /mod 0\.2\.0/); assert.match(m.side.title, /最近 7 天判断了 7 次子代理派发,其中 0 次会被拦/);
            // 一个都没跟上是「未跟上」;旧版与没跟上设置是两件事,分开说;认不出是不是更旧时不说「旧版」
            m = AR.budgetModel({ ...base, status: 'stale', behind: { modMismatch: 1, modAllOlder: false, stuck: 2 }, reasons: ['…'] }, now);
            assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '未跟上'); assert.equal(m.side.led, 'wait');
            assert.equal(m.side.note, '1 个会话版本不同,重开后生效\n2 个会话没跟上新设置,重开试试'); plain(m.side);
            assert.equal(m.statusText, '未跟上');
            // 后端没给分类时不把原因原文(含版本串)搬上卡片
            m = AR.budgetModel({ ...base, status: 'partial', behind: undefined, reasons: ['4 个会话跑的是旧版 mod 0.2.0'] }, now);
            assert.match(m.side.note, /见「详情与模式…」/); plain(m.side);
            // 说明行每一句都短到最窄右栏一行放得下(约 16 个汉字宽;半角字符按半个算)
            const width = s => [...s].reduce((w, c) => w + (c.charCodeAt(0) < 0x2000 ? 0.5 : 1), 0);
            const notes = [
              ...AR.budgetModel({ ...base, status: 'stale', behind: { modMismatch: 12, modAllOlder: false, stuck: 10 } }, now).side.note.split('\n'),
              ...AR.budgetModel({ ...base, status: 'partial', behind: { modMismatch: 12, modAllOlder: true } }, now).side.note.split('\n'),
              AR.budgetModel({ ...base, status: 'partial', behind: undefined }, now).side.note,
              AR.budgetModel({ ...base, mode: 'off', status: 'disabled', issue: 'x-new' }, now).side.note,
            ];
            for (const st of ['broken', 'unverified']) for (const issue of ['policy-blocked', 'policy-unknown', 'unregistered', 'wrong-path', 'mod-files', 'mod-version', 'config', 'config-mismatch', 'settings-unreadable', 'x-new']) {
              notes.push(AR.budgetModel({ ...base, status: st, issue, reasons: ['x'] }, now).side.note);
            }
            for (const st of ['waiting', 'switching']) notes.push(AR.budgetModel({ ...base, status: st }, now).side.note);
            // 正常生效时的次数短句(近万次判断、截断日志、两种判断模式)同样一行放得下
            for (const mode of ['shadow', 'enforce']) for (const truncated of [false, true]) {
              notes.push(AR.budgetModel({ ...base, mode, truncated, status: 'effective', counts: { allow: 9000, deferred: 500, 'would-defer': 499 } }, now).side.note);
            }
            notes.push(AR.budgetModel({ ...base, mode: 'off', status: 'disabled', issue: 'still-registered' }, now).side.note);
            for (const n of notes) { assert.ok(n, '说明行不该是空的'); assert.ok(width(n) <= 16, n); plain({ head: '', value: '', note: n }); }
            // 未生效标红,说清怎么修;问题码认不出时退回原因原文
            m = AR.budgetModel({ ...base, status: 'broken', issue: 'unregistered', reasons: ['settings.json:未登记'] }, now);
            assert.equal(m.side.led, 'bad'); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '未生效'); assert.equal(m.side.valueCls, 'bad');
            assert.equal(m.side.noteCls, 'bad');
            assert.match(m.side.note, /重新安装可修复/); assert.match(m.side.title, /settings\.json:未登记/); plain(m.side);
            assert.match(AR.budgetModel({ ...base, status: 'broken', issue: 'policy-blocked', reasons: ['组织策略禁止旁加载 mod'] }, now).side.note, /组织策略禁止加载.*「已关闭」/);
            // 认不出的问题码:卡片退回通用短句,原因原文(可能带 mod、路径)只进悬停与详情
            m = AR.budgetModel({ ...base, status: 'broken', issue: 'x-new', reasons: ['mod 文件不全:缺 hooks/register.ts'] }, now);
            assert.equal(m.side.note, '没能生效,原因见「详情与模式…」'); assert.match(m.side.title, /hooks\/register\.ts/);
            // 读不出 settings.json:未核实,不点灯
            m = AR.budgetModel({ ...base, status: 'unverified', issue: 'settings-unreadable', reasons: ['settings.json 读取失败:被占用'] }, now);
            assert.equal(m.side.led, ''); assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '未核实'); assert.equal(m.side.valueCls, '');
            assert.match(m.side.note, /settings\.json/);
            // 认不出的状态一律未核实
            m = AR.budgetModel({ ...base, status: '???' }, now);
            assert.equal(m.side.head, '试运行'); assert.equal(m.side.value, '未核实'); assert.equal(m.side.led, ''); assert.equal(m.dlg.value, '未核实');
            // 关闭模式有心跳也不点绿、不写状态与次数;仍登记着时琥珀说明怎么撤
            m = AR.budgetModel({ ...base, mode: 'off', status: 'effective', counts: { allow: 3 } }, now);
            assert.equal(m.side.led, ''); assert.equal(m.side.head, '已关闭'); assert.equal(m.side.value, ''); assert.equal(m.side.note, '');
            assert.deepEqual(m.dlg, { led: '', head: '已关闭', value: '', cls: '' });
            m = AR.budgetModel({ ...base, mode: 'off', status: 'disabled', issue: 'still-registered', reasons: ['已关闭,但 settings.json 里还登记着'] }, now);
            assert.equal(m.side.led, ''); assert.equal(m.side.head, '已关闭'); assert.equal(m.side.value, '');
            assert.match(m.side.note, /再选一次「已关闭」/); assert.equal(m.side.noteCls, 'warn');
            // 切换之后的页脚按回包说话:登记没撤掉、被组织策略挡住时不能报「已关闭 / 已切换」了事,和卡片说同一件事并标红
            assert.equal(m.switchedText, '子代理预检已关闭,但登记没撤掉,再选一次「已关闭」'); assert.equal(m.switchedBad, true);
            m = AR.budgetModel({ ...base, mode: 'enforce', status: 'broken', issue: 'policy-blocked', reasons: ['组织策略禁止旁加载 mod'] }, now);
            assert.equal(m.switchedText, '子代理预检已切换为「拦截」,但组织策略禁止加载,可选「已关闭」'); assert.equal(m.switchedBad, true);
            m = AR.budgetModel({ ...base, mode: 'off', status: 'disabled' }, now);
            assert.match(m.switchedText, /^子代理预检已关闭:新开的会话不再加载/); assert.equal(m.switchedBad, false);
            assert.equal(AR.budgetModel({ ...base, status: 'switching', behind: { settling: 1 } }, now).switchedBad, false);
            // 只记用量模式不做判断:没有判断记录不能说成「没派发过」,也不放次数
            m = AR.budgetModel({ ...base, mode: 'observe', status: 'effective', avoided: { shadowWouldAvoid: 2 } }, now);
            assert.equal(m.side.head, '只记用量'); assert.equal(m.side.value, '生效中'); assert.equal(m.side.note, '');
            assert.doesNotMatch(m.side.title, /派发/); assert.equal(m.avoidedText, '');
            // 日志太多只汇总了一部分时,「最近 7 天」的次数要说明不全
            m = AR.budgetModel({ ...base, status: 'effective', truncated: true, counts: { allow: 3 } }, now);
            assert.match(m.side.title, /只统计了最近的一部分/);
            // 卡片上的短句也不能再说「7 天」
            assert.equal(m.side.note, '近期判断 3 次,0 次会拦');
            // mod 自己的报错与日志截断如实带出,不影响状态灯
            m = AR.budgetModel({ ...base, status: 'effective', lastErrors: ['beat: EACCES'], truncated: true, coverage: { total: 0 } }, now);
            assert.equal(m.side.led, 'ok'); assert.match(m.errorsText, /beat: EACCES/); assert.match(m.side.title, /beat: EACCES/);
            assert.match(m.coverageText, /只汇总了最近的一部分/);
            assert.equal(AR.budgetModel({ ...base, status: 'effective' }, now).errorsText, '');
            // 试运行里的拦截只是「会拦」,拦截模式下才是「拦下」
            const decisions = [
              { atUnix: now - 60, kind: 'would-defer', rule: 'over-budget', model: 'opus-5-5', runId: 'wf_abc', agentIndex: 3, binding: 'five_hour', need: 8.3, margin: 4.1, deferUntilUnix: now + 3600 },
              { atUnix: now - 61, kind: 'allow', rule: 'fits', model: 'opus-5-5' },
              { atUnix: now - 62, kind: 'deferred', rule: 'prefix-closure', model: 'opus-5-5', runId: 'wf_abc', agentIndex: 4 },
            ];
            m = AR.budgetModel({ ...base, status: 'effective', decisions, counts: { allow: 1, 'would-defer': 1, deferred: 1 } }, now);
            assert.deepEqual(m.decisionRows.map(d => d.verdict), ['会拦', '放行', '拦下']);
            assert.equal(m.decisionRows[0].rule, '额度不够'); assert.match(m.decisionRows[0].room, /需 8\.3 点 \/ 余 4\.1 点/);
            assert.match(m.decisionRows[0].title, /拦截模式下会推迟到/);
            assert.equal(m.decisionRows[2].rule, '同批后缀');
            // 次数 = 判断过的派发;试运行的「会拦」连同拦截期真拦下的一起算,拦截模式只算真拦下的(试运行期的「会拦」当时照常派出去了)
            assert.equal(m.side.note, '近 7 天判断 3 次,2 次会拦'); assert.match(m.side.title, /最近 7 天判断了 3 次子代理派发,其中 2 次会被拦/);
            m = AR.budgetModel({ ...base, mode: 'enforce', status: 'effective', counts: { allow: 5, deferred: 2, 'would-defer': 3 } }, now);
            assert.equal(m.side.head, '拦截'); assert.equal(m.side.value, '生效中'); assert.equal(m.side.note, '近 7 天判断 10 次,拦下 2 次');
            assert.match(m.side.title, /最近 7 天判断了 10 次子代理派发,拦下其中 2 次/);
            m = AR.budgetModel({ ...base, status: 'effective', decisions, counts: { allow: 1, 'would-defer': 1, deferred: 1 } }, now);
            // 模式按钮、切换后的页脚提示用同一套叫法
            assert.deepEqual(m.modeButtons.map(b => b.label), ['已关闭', '只记用量', '试运行', '拦截']);
            assert.ok(m.modeButtons.every(b => b.title));
            assert.match(m.switchedText, /已切换为「试运行」.*约 1 分钟内跟上/);
            assert.match(AR.budgetModel({ ...base, mode: 'off', status: 'disabled' }, now).switchedText, /已关闭.*新开的会话不再加载/);
            // 对表:差超过 2 点或重置时刻对不上 → 琥珀;一边没有读数如实写「未读到」
            m = AR.budgetModel({ ...base, status: 'effective', readings: [
              { kind: 'five_hour', modPercent: 63, oauthPercent: 60, delta: 3, resetMatches: true },
              { kind: 'seven_day', modPercent: 41, oauthPercent: 41, delta: 0, resetMatches: false },
              { kind: 'five_hour', oauthPercent: 40 },
            ] }, now);
            assert.deepEqual(m.readingRows.map(r => r.cls), ['wait', 'wait', '']);
            assert.equal(m.readingRows[2].mod, '未读到');
            // p80 覆盖率:样本 ≥ 10 且落在 75–85% 才绿
            assert.equal(AR.budgetModel({ ...base, status: 'effective', coverage: { total: 20, covered: 16, ratio: 0.8 } }, now).coverageCls, 'ok');
            assert.equal(AR.budgetModel({ ...base, status: 'effective', coverage: { total: 20, covered: 19, ratio: 0.95 } }, now).coverageCls, 'wait');
            assert.equal(AR.budgetModel({ ...base, status: 'effective', coverage: { total: 4, covered: 4, ratio: 1 } }, now).coverageCls, '');
            // 价格置信:实测 ≥ 4 段且离散 ≤ 0.5 才算高;先验永远不冒充实测
            m = AR.budgetModel({ ...base, status: 'effective', prices: [
              { window: 'five_hour', model: 'opus-5-5', period: 'peak', k: 2.9, source: 'measured', samples: 6, spread: 0.3 },
              { window: 'five_hour', model: 'haiku-5-5', period: 'offpeak', k: 0.44, source: 'family', samples: 0 },
            ] }, now);
            assert.deepEqual(m.priceRows.map(p => p.confidence), ['高', '先验']); assert.match(m.priceRows[0].source, /高峰/);
            // 打开拦截需要用户确认;待补派与避免的中断按模式说
            assert.equal(m.modeButtons.find(b => b.mode === 'enforce').needsConfirm, true);
            m = AR.budgetModel({ ...base, mode: 'enforce', status: 'effective', avoided: { enforceAvoided: 2, landingsApplied: 1 },
              pending: [{ runId: 'wf_abc', agentIndex: 3, type: 'workflow-subagent', model: 'opus-5-5', deferUntilUnix: now + 60, applied: true }] }, now);
            assert.equal(m.pendingRows[0].tag, '待补派'); assert.match(m.avoidedText, /避免中断 2 次/);
            assert.match(AR.budgetModel({ ...base, status: 'effective', avoided: { shadowWouldAvoid: 1 } }, now).avoidedText, /试运行:本可避免中断 1 次/);
            """);

    /// <summary>
    /// 通知源状态在窗口开着时也会变(OpenCode 重新加载插件、hook 指向的程序被删):手动与自动刷新、30 秒一拍都要重读。
    /// 这几处接线碰 DOM 与定时器,按关键语句断言;读数与开关的时序见下一个用例(真的驱动页面里那段代码)。
    /// </summary>
    [Fact]
    public void 完成通知_手动与自动刷新和30秒一拍都重读通知源()
    {
        string html = File.ReadAllText(RepositoryFile("csharp", "src", "AiResume.Gui", "wwwroot", "index.html"));

        // refreshAll 是手动刷新(按钮、F5、菜单)与定时自动刷新共用的那一轮:通知源在这一轮里读,别处不再无条件重复读。
        Assert.Contains("await Promise.all([afterQuota, loadLogin(), loadChannel(), loadNotify()]);", html, StringComparison.Ordinal);
        Assert.Contains("if (s <= 0 && !quotaBusy) { refreshAll(true); return; }", html, StringComparison.Ordinal);
        Assert.DoesNotContain("readAndApplyArm().catch(applyArmReadFailure); loadNotify();", html, StringComparison.Ordinal);
        // 一轮刷新还没完时按 F5,refreshAll 直接返回:通知源单独补读。
        Assert.Matches(@"if \(quotaBusy\) loadNotify\(\);\s+refreshAll\(true\);", html);
        // 30 秒一拍里限频重读(OpenCode 的探测要读日志尾),上一轮没回来或开关操作中不读。
        Assert.Contains("if (!notifyBusy && !notifyReading && Date.now() - notifyReadAt >= NOTIFY_POLL_MS) loadNotify();", html, StringComparison.Ordinal);
        Match poll = Regex.Match(html, @"const NOTIFY_POLL_MS = (\d+);");
        Assert.True(poll.Success);
        Assert.InRange(int.Parse(poll.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 60000, 180000);
        // 内容没变不重建开关行,焦点放回原来的开关。
        Assert.Contains("if (html !== lastNotifySig) {", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// 原样截取页面里「完成通知」那一段(读数、渲染与开关点击),配上可控的 call() 驱动时序:
    /// 只采用最新发出的读数;开关操作之前或进行中发出、操作之后才回来的读数作废;失败重读;超时只说结果未确认、过几秒再读;
    /// 读数失败计数归零(30 秒一拍不会卡死)并显示未核实。
    /// </summary>
    [Fact]
    public void 完成通知_开关操作期间的旧读数作废_失败与超时后重读()
        => RunNotifyBlock("""
            (async () => {
              const tick = () => new Promise(r => setImmediate(r));
              const list = on => ({ items: [{ kind: 'ClaudeCode', displayName: 'Claude Code', isInstalled: true, isEnabled: on, detail: '', hookBroken: false }] });
              const shown = () => { const l = page.list(); return l && l.error ? 'error' : l && l.items[0] ? (l.items[0].isEnabled ? 'on' : 'off') : 'none'; };
              const sw = on => { const cls = new Set(['sw', ...(on ? ['on'] : [])]);
                const el = { disabled: false, dataset: { kind: 'ClaudeCode' }, classList: { contains: c => cls.has(c), add: c => cls.add(c), remove: c => cls.delete(c) } };
                el.closest = () => el; return el; };

              // 两次读数交错:新的先回、旧的后回 → 旧的作废
              page.loadNotify(); page.loadNotify(); await tick();
              const [older, newer] = calls.splice(0);
              newer.resolve(list(false)); await tick();
              older.resolve(list(true)); await tick();
              assert.equal(shown(), 'off'); assert.equal(page.state().notifyReading, 0);

              // 开关操作进行中发出的读数比操作结果晚回来 → 作废,开关不被拨回去
              let p = page.click(sw(false)); await tick();
              const set = calls.shift();
              assert.equal(set.type, 'notifications.setEnabled'); assert.deepEqual(set.extra, { kind: 'ClaudeCode', enabled: true }); assert.ok(set.timeoutMs >= 60000);
              page.loadNotify(); await tick();
              const during = calls.shift();
              set.resolve(list(true)); await p; await tick();
              during.resolve(list(false)); await tick();
              assert.equal(shown(), 'on');
              // 操作之前发出、操作之后才回来的读数同样作废;操作之后发出的照常采用
              page.loadNotify(); await tick();
              const before = calls.shift();
              p = page.click(sw(true)); await tick();
              calls.shift().resolve(list(false)); await p; await tick();
              before.resolve(list(true)); await tick();
              assert.equal(shown(), 'off');
              page.loadNotify(); await tick(); calls.shift().resolve(list(true)); await tick();
              assert.equal(shown(), 'on');

              // 宿主明确回了错误:说失败,随即重读一次,让开关跟上现状
              p = page.click(sw(true)); await tick();
              calls.shift().reject(new Error('写不进 settings.json')); await p; await tick();
              assert.ok(said.some(s => s.bad && /切换失败/.test(s.text)));
              const reread = calls.shift(); assert.equal(reread && reread.type, 'notifications.list');
              reread.resolve(list(false)); await tick();
              assert.equal(shown(), 'off');

              // 等回包超时:不说失败只说结果未确认;不立刻重读(宿主可能还在写),过几秒再读,并让 30 秒一拍下一次也重读
              said.length = 0;
              p = page.click(sw(false)); await tick();
              calls.shift().reject(Object.assign(new Error('请求超时'), { timeout: true })); await p; await tick();
              assert.ok(said.some(s => s.bad && /结果未确认/.test(s.text)) && !said.some(s => /切换失败/.test(s.text)));
              assert.equal(calls.length, 0);
              const later = timers.pop(); assert.ok(later && later.ms >= 1000);
              later.fn(); await tick();
              calls.shift().resolve(list(true)); await tick(); await tick();
              assert.equal(shown(), 'on'); assert.equal(page.state().notifyReadAt, 0);

              // 读数失败(含超时):计数归零,30 秒一拍不会卡死;显示未核实,不保留旧状态
              page.loadNotify(); await tick();
              calls.shift().reject(Object.assign(new Error('请求超时'), { timeout: true })); await tick();
              assert.equal(page.state().notifyReading, 0); assert.equal(shown(), 'error');
              assert.match(page.rows(), /未核实/);
              globalThis.done = true;
            })();
            """);

    /// <summary>
    /// 把视图模型与「完成通知」那一段原样放进 Node 的隔离上下文:DOM、call()、say() 与 setTimeout 换成可控的替身。
    /// 断言脚本可用 page(loadNotify / click / list / rows / state)、calls(挂起的请求)、said(页脚提示)、timers(登记的定时器)。
    /// </summary>
    private static void RunNotifyBlock(string assertions)
    {
        string html = RepositoryFile("csharp", "src", "AiResume.Gui", "wwwroot", "index.html");
        string dir = TestTemp.NewDir("gui-notify");
        string assertionsPath = Path.Combine(dir, "assertions.js");
        File.WriteAllText(assertionsPath, assertions);
        string script = Path.Combine(dir, "verify.cjs");
        File.WriteAllText(script, """
            const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict');
            const source = fs.readFileSync(process.argv[2], 'utf8');
            const vmStart = source.indexOf('<script id="vm">'), vmEnd = source.indexOf('</script>', vmStart);
            const from = source.indexOf('  const NOTIFY_POLL_MS'), to = source.indexOf('  // 「发送测试」');
            if (vmStart < 0 || vmEnd < 0 || from < 0 || to < from) throw new Error('页面里找不到视图模型或「完成通知」那一段');
            const calls = [], said = [], timers = [];
            const els = {};
            const $ = id => els[id] || (els[id] = { id, className: '', textContent: '', title: '', hidden: false, innerHTML: '', handlers: {},
              addEventListener(type, fn) { this.handlers[type] = fn; }, querySelector() { return null; } });
            const context = vm.createContext({
              assert, console, setImmediate, Date, calls, said, timers, $,
              call: (type, extra, timeoutMs) => new Promise((resolve, reject) => calls.push({ type, extra, timeoutMs, resolve, reject })),
              say: (text, bad) => said.push({ text, bad: !!bad }),
              setTimeout: (fn, ms) => timers.push({ fn, ms }),
              document: { activeElement: null }, CSS: { escape: s => s }, esc: s => String(s ?? ''),
              prefs: { showExtraNotify: false }, nowUnix: () => 1793640000,
            });
            vm.runInContext(source.slice(vmStart + '<script id="vm">'.length, vmEnd) + '\n;globalThis.AR = AR;', context);
            vm.runInContext('let notifyList = null, channel = null, arm = null, notifyBusy = false, lastNotifySig = null;\n' + source.slice(from, to) +
              '\n;globalThis.page = { loadNotify, list: () => notifyList, rows: () => $("notifyRows").innerHTML,' +
              ' click: el => $("notifyRows").handlers.click({ target: el }),' +
              ' state: () => ({ notifyBusy, notifyReading, notifyReadAt, notifyReadApplied, notifyReadIssued }) };', context);
            process.on('unhandledRejection', e => { console.error(e); process.exit(1); });
            // 某个 await 一直等不到时事件循环会空掉、进程照样以 0 退出:没跑到最后一行就算失败。
            process.on('beforeExit', () => { if (context.done !== true) { console.error('断言脚本没有跑完'); process.exit(1); } });
            vm.runInContext(fs.readFileSync(process.argv[3], 'utf8'), context);
            """);
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(html);
        start.ArgumentList.Add(assertionsPath);
        using Process process = Process.Start(start)!;
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(20_000), "完成通知时序验证超时");
        Assert.True(process.ExitCode == 0, stderr);
    }

    private static void RunViewModel(string assertions)
    {
        string html = RepositoryFile("csharp", "src", "AiResume.Gui", "wwwroot", "index.html");
        string dir = TestTemp.NewDir("gui-vm");
        string assertionsPath = Path.Combine(dir, "assertions.js");
        File.WriteAllText(assertionsPath, assertions);
        string script = Path.Combine(dir, "verify.cjs");
        File.WriteAllText(script, """
            const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict');
            const source = fs.readFileSync(process.argv[2], 'utf8');
            const start = source.indexOf('<script id="vm">');
            const end = source.indexOf('</script>', start);
            if (start < 0 || end < 0) throw new Error('页面里找不到 script#vm');
            const code = source.slice(start + '<script id="vm">'.length, end);
            const context = vm.createContext({ assert, console });
            vm.runInContext(code + '\n;globalThis.AR = AR;', context);
            vm.runInContext(fs.readFileSync(process.argv[3], 'utf8'), context);
            """);
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(html);
        start.ArgumentList.Add(assertionsPath);
        using Process process = Process.Start(start)!;
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(20_000), "视图模型验证超时");
        Assert.True(process.ExitCode == 0, stderr);
    }

    private static string RepositoryFile(params string[] parts)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CLAUDE.md")))
        {
            current = current.Parent;
        }

        Assert.NotNull(current);
        return Path.Combine(new[] { current!.FullName }.Concat(parts).ToArray());
    }
}
