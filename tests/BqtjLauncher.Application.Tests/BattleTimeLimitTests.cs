using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>共用战斗上限直接读取HUD，覆盖无波次的BOSS计时、30分钟边界与截图区域限制。</summary>
public sealed class BattleTimeLimitTests
{
    [Theory]
    [InlineData("1 100:05")]
    [InlineData("9 900:25")]
    public void BrokenWavePrefixIsNotAStandaloneClock(string value)
    {
        Assert.Null(BattleTimeLimit.ReadSeconds([new(value, new(830, 7, 80, 15), .98)]));
    }
    [Theory]
    [InlineData("29:59", 1799, false)]
    [InlineData("30:00", 1800, false)]
    [InlineData("30:01", 1801, true)]
    [InlineData("52:05", 3125, true)]
    [InlineData("100:00", 6000, true)]
    [InlineData("7/7 100:00", 6000, true)]
    [InlineData("7/705:32", 332, false)]
    public void OnlyTheDisplayedGameClockDeterminesTheLimit(string text, int seconds, bool expired)
    {
        ScriptText[] hud = [new(text, new(848, 7, 50, 15), .96)];
        Assert.Equal(seconds, BattleTimeLimit.ReadSeconds(hud)); Assert.Equal(expired, BattleTimeLimit.IsExpired(hud));
    }

    [Fact]
    public void MissingInvalidOrNonHudClocksCannotTriggerAnExit()
    {
        Assert.False(BattleTimeLimit.IsExpired([]));
        Assert.Null(BattleTimeLimit.ReadSeconds([new("52:05", new(300, 300, 50, 15), 1)]));
        Assert.Null(BattleTimeLimit.ReadSeconds([new("30:65", new(848, 7, 50, 15), 1)]));
        Assert.Null(BattleTimeLimit.ReadSeconds([new("52:05", new(848, 7, 50, 15), .5)]));
        Assert.Null(BattleTimeLimit.ReadSeconds([new("52:05 04:00", new(848, 7, 75, 15), 1)]));
    }
}
