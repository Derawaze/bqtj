using System.IO;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>修罗周记录和按钮状态回归；只用虚构记录及匿名难度弹窗裁剪。</summary>
public sealed class ShuraSceneVisionTests
{
    [Fact]
    public void AClippedGoldShapeWithoutTheExitOutlineDoesNotBecomeAnArrow()
    {
        var pixels = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        for (var y = 80; y < 102; y++) for (var x = 51; x < 73 - Math.Abs(y - 91); x++)
        {
            var at = (y * pixels.Width + x) * 3;
            pixels.Bgr[at + 1] = 170;
            pixels.Bgr[at + 2] = 235;
        }
        Assert.Null(SkyTopSceneVision.FindBattleExitArrow(pixels));
    }
    [Theory]
    [InlineData("领修罗宝箱0/3", 0, 3)]
    [InlineData("领修罗宝箱8/8", 8, 8)]
    [InlineData("0 / 0", 0, 0)]
    public void TreasureProgressUsesTheTopRightClaimCounter(string value, int claimed, int total)
    {
        var progress = ShuraSceneVision.ReadTreasureProgress([new(value, new(746, 46, 90, 18), .99)]);
        Assert.Equal(new ShuraSceneVision.TreasureProgress(claimed, total), progress);
        Assert.Null(ShuraSceneVision.ReadTreasureProgress([new(value, new(400, 300, 90, 18), .99)]));
    }

    [Fact]
    public void MissingOrInvalidTreasureCountersCannotBeConsideredClaimed()
    {
        Assert.Null(ShuraSceneVision.ReadTreasureProgress([]));
        Assert.Null(ShuraSceneVision.ReadTreasureProgress([new("4/3", new(746, 46, 90, 18), .99)]));
        Assert.Null(ShuraSceneVision.ReadTreasureProgress([new("8/8", new(746, 46, 90, 18), .5)]));
    }

    [Theory]
    [InlineData("九", "00:05", 9)]
    [InlineData("三", "02:14", 3)]
    [InlineData("9", "00:05", 9)]
    [InlineData("一", "00:00", 0)]
    [InlineData("", "00:00", 0)]
    public void WeeklyRecordNeedsTheClearedDifficultyAndTime(string level, string time, int expected)
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        ScriptText[] lines = [new(level, new(370, 95, 15, 14), 1), new(time, new(390, 95, 40, 14), 1)];
        Assert.Equal(expected, ShuraSceneVision.ReadRecord(lines, stage)!.Difficulty);
    }

    [Theory]
    [InlineData("00:05")]
    [InlineData("10:05")]
    [InlineData("九")]
    [InlineData("九00:65")]
    public void MissingOrAmbiguousEvidenceCannotBecomeACompletedWeeklyRecord(string text)
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        Assert.Null(ShuraSceneVision.ReadRecord([new(text, new(370, 95, 60, 14), 1)], stage));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("口")]
    public void UncompletedZeroNeedsTheRealClockInsteadOfMissingCompletedTime(string zero)
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        ScriptText[] text = [new(zero, new(403, 98, 7, 8), .98)];
        using var image = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shura-uncompleted.png"));
        var bytes = new byte[950 * 600 * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var color = image.GetPixel(x, y); var at = ((y + 87) * 950 + x + 357) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        Assert.Equal(0, ShuraSceneVision.ReadRecord(text, stage, new(950, 600, bytes))!.Difficulty);
        Assert.Null(ShuraSceneVision.ReadRecord(text, stage));
        Assert.Null(ShuraSceneVision.ReadRecord(text, stage, new(950, 600, new byte[bytes.Length])));
    }

    [Fact]
    public void RealMenuHasNineEnabledDifficultiesAndAGrayTenthButton()
    {
        var pixels = ReadDifficultyPixels();
        Assert.All(Enumerable.Range(1, 9), level => Assert.True(ShuraSceneVision.IsDifficultyEnabled(pixels, level)));
        Assert.False(ShuraSceneVision.IsDifficultyEnabled(pixels, 10));
    }

    [Fact]
    public void ShuraResourcesDoNotEnableAnySharedChestOrSkyTopMaterial()
    {
        var catalog = SkyTopDropVision.Load("修罗地图", "battle-only");
        Assert.Empty(catalog.Patterns); Assert.False(catalog.DetectCold); Assert.False(catalog.PickupCold);
        Assert.Equal(20, ShuraSceneVision.LoadStages().Length);
    }

    [Fact]
    public void CompletedEightNeedsItsIconWhenOcrOnlySeesTheTime()
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        ScriptText[] time = [new("00:33", new(390, 97, 34, 12), .95)];
        var eight = ReadRecordPixels("shura-completed-eight.png");
        Assert.Equal(8, ShuraSceneVision.ReadRecord(time, stage, eight)!.Difficulty);
        Assert.Null(ShuraSceneVision.ReadRecord(time, stage));
        Assert.Null(ShuraSceneVision.ReadRecord(time, stage, ReadRecordPixels("shura-uncompleted.png")));
        var unreadableTime = ShuraSceneVision.ReadRecord([new("口", new(403, 98, 7, 8), .98)], stage, eight);
        Assert.Equal(8, unreadableTime!.Difficulty); Assert.Null(unreadableTime.Seconds);
    }

    [Fact]
    public void CompletedEightWithUnreadable0101TimeStillConfirmsItsWeeklyDifficulty()
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        var pixels = ReadRecordPixels("shura-completed-eight-0101.png");
        var record = ShuraSceneVision.ReadRecord([], stage, pixels);
        Assert.NotNull(record);
        Assert.Equal(8, record.Difficulty); Assert.Null(record.Seconds);
        Assert.Null(ShuraSceneVision.ReadRecord([], stage));
        Assert.Null(ShuraSceneVision.ReadRecord([], stage, ReadRecordPixels("shura-uncompleted.png")));
    }

    [Fact]
    public void SlightlyOffsetEightStillConfirmsTheLowerWeeklyDifficulty()
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        ScriptText[] time = [new("00:29", new(390, 97, 34, 12), .98)];
        var record = ShuraSceneVision.ReadRecord(time, stage, ReadRecordPixels("shura-completed-eight-offset.png"));
        Assert.NotNull(record);
        Assert.Equal(8, record.Difficulty); Assert.Equal(29, record.Seconds);
    }

    [Fact]
    public void NineIconConfirmsNineInsteadOfEightWhenOcrLosesItsDifficulty()
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        var pixels = ReadRecordPixels("shura-completed-nine.png");
        Assert.Equal(9, ShuraSceneVision.ReadRecord([new("00:12", new(390, 97, 34, 12), .98)], stage, pixels)!.Difficulty);
        Assert.Equal(9, ShuraSceneVision.ReadRecord([new("九00:12", new(370, 97, 54, 12), .98)], stage, pixels)!.Difficulty);
    }

    [Theory]
    [InlineData("two", 2)]
    [InlineData("three", 3)]
    [InlineData("four", 4)]
    [InlineData("five", 5)]
    [InlineData("six", 6)]
    [InlineData("seven", 7)]
    [InlineData("nine", 9)]
    public void CalibratedIconsConfirmEachDifficultyWithoutOcr(string name, int expected)
    {
        var stage = new ShuraSceneVision.Stage("虚构关卡", 451, 104);
        var record = ShuraSceneVision.ReadRecord([], stage, ReadRecordPixels("shura-completed-" + name + ".png"));
        Assert.NotNull(record); Assert.Equal(expected, record.Difficulty); Assert.Null(record.Seconds);
    }

    [Theory]
    [InlineData("获得修罗水晶×8", true)]
    [InlineData("获得修罗宝箱", false)]
    [InlineData("通关抽奖获得", false)]
    [InlineData("返回修罗", false)]
    [InlineData("修罗水晶", false)]
    public void CrystalNotificationIsRecognizedWithoutAConfirmButton(string text, bool expected)
    {
        Assert.Equal(expected, ShuraSceneVision.HasCrystalReward(new(1, 1, [new(text, new(365, 220, 180, 20), .99)])));
        Assert.False(ShuraSceneVision.HasCrystalReward(new(1, 1, [new(text, new(100, 20, 180, 20), .99)])));
    }
    /// <summary>匿名记录裁剪放回原坐标，保持实机数字、时钟和难度图案的相对位置。</summary>
    private static ScriptPixels ReadRecordPixels(string file)
    {
        using var image = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
        var bytes = new byte[950 * 600 * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var color = image.GetPixel(x, y); var at = ((y + 87) * 950 + x + 357) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        return new(950, 600, bytes);
    }
    internal static ScriptPixels ReadDifficultyPixels()
    {
        using var image = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shura-difficulty.png"));
        var bytes = new byte[950 * 600 * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var color = image.GetPixel(x, y); var at = ((y + 110) * 950 + x + 255) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        return new(950, 600, bytes);
    }
}
