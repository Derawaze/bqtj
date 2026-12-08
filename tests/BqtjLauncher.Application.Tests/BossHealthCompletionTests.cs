using System.Diagnostics;
using System.IO;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>回放实际颜色和几何，使用虚拟截图时间验证连续消失与中断。</summary>
public sealed class BossHealthCompletionTests
{
    [Theory]
    [InlineData("red-numbers")]
    [InlineData("magenta")]
    [InlineData("purple")]
    [InlineData("gold")]
    [InlineData("low-red")]
    public void RealBossColorsAreRecognizedWithoutReadingTheText(string sample)
    {
        var pixels = ReadBar(sample);
        // 把覆盖百分比和数值的整块区域换成任意像素，血条仍应通过。
        for (var y = 30; y < 42; y++)
            Array.Fill(pixels.Bgr, (byte)255, (y * 950 + 312) * 3, 329 * 3);
        Assert.True(BossHealthVision.IsVisible(pixels));
    }

    [Fact]
    public void AThinRemainingFillIsRecognizedButAnEmptyOutlineOrSceneStripeIsNot()
    {
        var pixels = ReadBar("low-red");
        for (var y = 27; y <= 44; y++)
            Array.Clear(pixels.Bgr, (y * 950 + 315) * 3, (640 - 315) * 3);
        Assert.True(BossHealthVision.IsVisible(pixels));
        for (var y = 27; y <= 44; y++)
            Array.Clear(pixels.Bgr, (y * 950 + 312) * 3, 3 * 3);
        Assert.False(BossHealthVision.IsVisible(pixels));

        pixels = ReadBar("gold");
        Array.Fill(pixels.Bgr, (byte)120, (26 * 950 + 312) * 3, 329 * 3);
        Assert.False(BossHealthVision.IsVisible(pixels));
    }

    [Fact]
    public void OnlyEightSecondsOfFreshFramesAfterSeeingABossCanComplete()
    {
        var monitor = new BossHealthCompletion();
        for (var second = 0; second <= 10; second++)
            Assert.False(Observe(monitor, second));
        Assert.False(Observe(monitor, 11, bossVisible: true));
        for (var second = 12; second < 20; second++)
            Assert.False(Observe(monitor, second));
        Assert.False(Observe(monitor, 20, snapshot: 20)); // 与19秒共用截图编号。
        Assert.True(Observe(monitor, 20));
    }

    [Theory]
    [InlineData("遮挡")]
    [InlineData("后续波次")]
    [InlineData("短暂停")]
    [InlineData("目标暂不可用")]
    [InlineData("血条重现")]
    [InlineData("长时间没有截图")]
    public void ADiscontinuityRestartsTheFullAbsenceInterval(string interruption)
    {
        var monitor = new BossHealthCompletion();
        Assert.False(Observe(monitor, 0, bossVisible: true));
        for (var second = 1; second <= 7; second++)
            Assert.False(Observe(monitor, second));
        var continuity = interruption switch
        {
            "短暂停" => (1L, TimeSpan.Zero),
            "目标暂不可用" => (0L, TimeSpan.FromMilliseconds(500)),
            _ => default
        };
        if (interruption != "长时间没有截图")
            Assert.False(Observe(monitor, 8, bossVisible: interruption == "血条重现",
                battleVisible: interruption != "遮挡", unfinishedWaves: interruption == "后续波次", continuity: continuity));
        var resumedAt = interruption switch
        {
            "长时间没有截图" => 12,
            "短暂停" or "目标暂不可用" => 8,
            _ => 9
        };
        if (resumedAt > 8) Assert.False(Observe(monitor, resumedAt, continuity: continuity));
        for (var second = resumedAt + 1; second < resumedAt + 8; second++)
            Assert.False(Observe(monitor, second, continuity: continuity));
        Assert.True(Observe(monitor, resumedAt + 8, continuity: continuity));
    }

    private static bool Observe(BossHealthCompletion monitor, int seconds, bool bossVisible = false,
        bool battleVisible = true, bool unfinishedWaves = false, long? snapshot = null, (long, TimeSpan) continuity = default)
        => monitor.Observe(new(snapshot ?? seconds + 1, seconds * Stopwatch.Frequency, []),
            bossVisible, battleVisible, unfinishedWaves, continuity);

    internal static ScriptPixels ReadBar(string sample)
    {
        using var image = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"shura-boss-bar-{sample}.png"));
        var bytes = new byte[950 * 600 * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var pixel = image.GetPixel(x, y);
            var at = ((24 + y) * 950 + 310 + x) * 3;
            bytes[at] = pixel.B; bytes[at + 1] = pixel.G; bytes[at + 2] = pixel.R;
        }
        return new(950, 600, bytes);
    }
}
