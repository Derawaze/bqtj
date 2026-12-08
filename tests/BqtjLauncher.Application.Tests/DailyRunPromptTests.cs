using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>日常弹窗的匿名实机文字框，保证同色分段可拼接且不能混用其他行或其他脚本。</summary>
public sealed class DailyRunPromptTests
{
    [Theory]
    [InlineData("日常操作？", 196, true)]
    [InlineData("日常操作复制？", 196, false)]
    [InlineData("日常操？", 196, false)]
    [InlineData("日常操作？", 220, false)]
    public void SplitPromptRequiresTheCompleteNameOnTheSameRow(string name, int y, bool expected)
    {
        ScriptText[] lines = [new("是否开始运行", new(391, 195, 85, 16), 0.99), new(name, new(470, y, 84, 15), 0.91),
            new("请认真查看命令代码功能，避免误操作。", new(349, 215, 243, 14), 0.98)];
        Assert.Equal(expected, DailyRunPrompt.FindExpected(lines, "日常操作") is not null);
    }

    [Fact]
    public void CompleteQuotedPromptStillMatches()
        => Assert.NotNull(DailyRunPrompt.FindExpected([new("是否开始运行《日常操作复制》？", new(290, 180, 380, 40), 0.99)], "日常操作复制"));

    [Fact]
    public void TwoPromptsDoNotProduceAUniqueConfirmation()
        => Assert.Null(DailyRunPrompt.FindExpected([
            new("是否开始运行日常操作？", new(390, 180, 180, 17), 0.99),
            new("是否开始运行日常操作？", new(390, 220, 180, 17), 0.99)], "日常操作"));
}
