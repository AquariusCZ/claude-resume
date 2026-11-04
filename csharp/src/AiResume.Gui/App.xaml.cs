using System.Windows;
using AiResume.Core;

namespace AiResume.Gui;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 开启续跑时的执行条件核验跑在本进程里,必须和后台 Worker 看同一份环境:从 Claude 会话里打开控制面时,
        // 丢掉那个会话注入的 CLAUDE* / ANTHROPIC_* / MCP_* 变量(见 SessionEnvironment)。
        SessionEnvironment.AlignToUserConfiguration();
        base.OnStartup(e);
    }
}
