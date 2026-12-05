using AiResume.Worker.Resume;
using Xunit;

namespace AiResume.Tests;

public sealed class ClaudeHostProviderTests
{
    [Theory]
    // 第一次真实续跑时续跑进程自己写出的就是这 2 个字节(2026-11-03 本机实测):没有组织设置,不能挡住后面的续跑
    [InlineData("{}", false)]
    [InlineData(" { } \r\n", false)]
    // 真有内容才算组织设置
    [InlineData("""{"permissions":{"deny":["Bash"]}}""", true)]
    // 不是对象、解析不了、空文件:核实不了,一律按有
    [InlineData("[]", true)]
    [InlineData("{", true)]
    [InlineData("", true)]
    public void 组织远程设置_空对象才算没有_核实不了的按有(string content, bool expected)
    {
        string path = TestTemp.NewFile("remote-settings", ".json");
        File.WriteAllText(path, content);

        Assert.Equal(expected, ClaudeHostProvider.HasRemoteSettings(path));
    }

    [Fact]
    public void 组织远程设置_文件不存在就是没有()
    {
        Assert.False(ClaudeHostProvider.HasRemoteSettings(TestTemp.NewPath("remote-settings-missing")));
    }

    [Fact]
    public void 组织远程设置_正被改写时也读得到不算读不出()
    {
        string path = TestTemp.NewFile("remote-settings-open", ".json");
        File.WriteAllText(path, "{}");
        using FileStream writer = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.False(ClaudeHostProvider.HasRemoteSettings(path));
    }
}
