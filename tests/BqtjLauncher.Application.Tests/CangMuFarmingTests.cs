using System.IO;
using BqtjLauncher.Domain;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>苍木道每轮拾取后检查所选难度限额，覆盖未满、读数未知和超时。</summary>
public sealed class CangMuFarmingTests
{
    [Theory]
    [InlineData("简单", 2)]
    [InlineData("普通", 3)]
    [InlineData("困难", 4)]
    [InlineData("超难", 5)]
    [InlineData("神难", 6)]
    [InlineData("炼狱", 7)]
    [InlineData("地狱", 8)]
    [InlineData("地狱二", 9)]
    [InlineData("地狱三", 10)]
    public async Task EveryDifficultyChecksAfterTheFirstPickup(string difficulty, int limit)
    {
        var options = DailyMaterialFarmOptions.Parse("苍木道", difficulty, "刷满");
        Assert.Equal(limit, options.DailyPickupLimit);
        var battle = new Battle(DailyMaterialRoundResult.QuotaFull);
        Assert.Equal(1, await new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal([true], battle.Checks);
    }

    [Fact]
    public async Task MissingPickupAndUnreadableQuotaCheckAgainAfterEachRound()
    {
        var battle = new Battle(DailyMaterialRoundResult.Collected, DailyMaterialRoundResult.UnconfirmedEmpty, DailyMaterialRoundResult.QuotaFull);
        Assert.Equal(3, await new DailyMaterialFarming(battle).RunAsync(new("苍木道", "炼狱", null), _ => { }, default));
        Assert.Equal([true, true, true], battle.Checks);
    }

    [Fact]
    public async Task TimeoutDoesNotCountAsSuccessfulBattleAndFixedRunsDoNotQuery()
    {
        var battle = new Battle(DailyMaterialRoundResult.TimedOut, DailyMaterialRoundResult.Collected);
        Assert.Equal(1, await new DailyMaterialFarming(battle).RunAsync(new("苍木道", "地狱三", 1), _ => { }, default));
        Assert.Equal([false, false], battle.Checks); Assert.Equal(2, battle.Entries);
    }

    [Theory]
    [InlineData(3, 3, true, 3, true, true)]
    [InlineData(3, 3, true, 10, false, false)]
    [InlineData(3, 10, false, 3, false, false)]
    [InlineData(10, 10, true, 3, false, true)]
    [InlineData(2, 3, false, 3, true, false)]
    [InlineData(7, 7, true, 7, true, true)]
    public void AFullLowerDifficultyNeverSkipsAHigherSelectedDifficulty(int collected, int limit, bool green,
        int selected, bool validInBattle, bool skipOnMap)
    {
        var quota = new MaterialQuota(collected, limit, green);
        Assert.Equal(validInBattle, OfficialScriptExecutor.ValidateCangMuQuota(quota, selected) is not null);
        Assert.Equal(skipOnMap, OfficialScriptExecutor.IsCangMuMapQuotaFull(quota, selected));
    }

    [Fact]
    public void HighestDifficultyAndSingleMaterialCountersAreValidated()
    {
        Assert.Throws<InvalidDataException>(() => DailyMaterialFarmOptions.Parse("苍木道", "地狱四", "刷满"));
        Assert.False(MaterialQuota.Parse([new("稀零箱 9/10", true)], "稀零箱")!.IsFull);
        Assert.False(MaterialQuota.Parse([new("稀零箱 10/10", false)], "稀零箱")!.IsFull);
        Assert.True(MaterialQuota.Parse([new("稀零箱 10/10", true)], "稀零箱")!.IsFull);
        Assert.Equal(0, MaterialQuota.Parse([new("稀零箱（0/10）[总上限190/500]", false)], "稀零箱")!.Collected);
        Assert.True(MaterialQuota.Parse([new("稀零箱（10/10）[总上限200/500]", true)], "稀零箱")!.IsFull);
        Assert.Null(MaterialQuota.Parse([new("其他材料 10/10", true)], "稀零箱"));
        Assert.Null(MaterialQuota.Parse([new("稀零箱 9/10", false), new("稀零箱 10/10", true)], "稀零箱"));
    }

    [Fact]
    public void MiniMapSeparatesPlayerAndStackedFriendsFromTheGroundBelowPlatforms()
    {
        var pixels = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        Fill(820, 26, 90, 2, 100, 100, 100);
        Fill(820, 52, 90, 12, 100, 100, 100);
        Fill(860, 6, 3, 3, 255, 255, 0);
        Fill(860, 23, 7, 3, 0, 255, 0);
        var map = CangMuLootNavigation.ReadMap(pixels);
        Assert.Equal(new CangMuLootNavigation.Point(861, 7), map.Player);
        Assert.Single(map.Friends);
        Assert.Equal(52, map.Platforms!.Value.Y + map.Platforms.Value.Height - 1);
        Assert.Equal('S', new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m).Next(pixels).Key);
        Fill(860, 6, 3, 3, 0, 0, 0); Fill(860, 70, 3, 3, 255, 255, 0);
        Assert.Equal('W', new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m).Next(pixels).Key);
        Fill(860, 70, 3, 3, 0, 0, 0); Fill(860, 19, 3, 3, 255, 255, 0);
        Assert.Equal(50, new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 1m).Next(pixels).Milliseconds);
        Assert.Equal(25, new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m).Next(pixels).Milliseconds);
        // 绿点盖住黄点一角仍可读；完全覆盖只做两次短按分离，不能无限向上找人。
        Fill(860, 21, 1, 1, 0, 255, 0);
        Assert.NotNull(CangMuLootNavigation.ReadMap(pixels).Player);
        Fill(860, 19, 3, 3, 0, 255, 0);
        var covered = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        Assert.Equal('W', covered.Next(pixels).Key); Assert.Equal('W', covered.Next(pixels).Key);
        Assert.Throws<InvalidOperationException>(() => covered.Next(pixels));

        void Fill(int x, int y, int width, int height, byte red, byte green, byte blue)
        {
            for (var row = y; row < y + height; row++) for (var col = x; col < x + width; col++)
            {
                var offset = (row * 950 + col) * 3;
                pixels.Bgr[offset] = blue; pixels.Bgr[offset + 1] = green; pixels.Bgr[offset + 2] = red;
            }
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    public void DailyGreenCounterIsIndependentOfTheLifetimeCounterColor(int limit)
    {
        var pixels = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        var lines = new[] { new ScriptText($"稀零箱（{limit}/{limit}）[总上限200/500]", new(321, 297, 181, 17), .99) };
        Color(365, 300, 35, 8, 20, 210, 30); Color(450, 300, 35, 8, 20, 150, 230);
        Assert.True(SkyTopSceneVision.ReadPickupQuota(pixels, lines, "稀零箱")!.IsFull);
        Color(365, 300, 35, 8, 20, 150, 230); Color(450, 300, 35, 8, 20, 210, 30);
        Assert.False(SkyTopSceneVision.ReadPickupQuota(pixels, lines, "稀零箱")!.IsFull);

        void Color(int x, int y, int width, int height, byte red, byte green, byte blue)
        {
            for (var row = y; row < y + height; row++) for (var col = x; col < x + width; col++)
            {
                var at = (row * 950 + col) * 3;
                pixels.Bgr[at] = blue; pixels.Bgr[at + 1] = green; pixels.Bgr[at + 2] = red;
            }
        }
    }

    [Fact]
    public void MapResourcesDoNotLoadSkyTopMaterials()
    {
        var catalog = SkyTopDropVision.Load("苍木道");
        Assert.Contains(catalog.Patterns, pattern => pattern.Name == "稀零箱");
        Assert.DoesNotContain(catalog.Patterns, pattern => pattern.Kind is SkyTopDropVision.DropKind.ColdGem
            or SkyTopDropVision.DropKind.GuardGem or SkyTopDropVision.DropKind.HadesCodex);
    }

    private sealed class Battle(params DailyMaterialRoundResult[] results) : IDailyMaterialBattle
    {
        public List<bool> Checks { get; } = [];
        public int Entries { get; private set; }
        public Task EnterAsync(string map, string difficulty, CancellationToken token) { Entries++; return Task.CompletedTask; }
        public Task<DailyMaterialRoundResult> FightAndCollectAsync(bool checkQuotaWhenEmpty, CancellationToken token)
        {
            var result = results[Checks.Count]; Checks.Add(checkQuotaWhenEmpty);
            return Task.FromResult(result);
        }
        public Task ReplayAsync(CancellationToken token) => Task.CompletedTask;
        public Task ExitAsync(CancellationToken token) => Task.CompletedTask;
    }
}
