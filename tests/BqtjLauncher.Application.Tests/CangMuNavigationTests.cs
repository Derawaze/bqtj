using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>有限横穿路线使用合成小地图，验证方向、结束条件与同轮恢复，不连接游戏。</summary>
public sealed class CangMuNavigationTests
{
    [Fact]
    public void MarkerOverlapGetsTwoIncreasingSeparationPulsesAtDoubleSpeed()
    {
        var pixels = Scene(907);
        var map = CangMuLootNavigation.ReadMap(pixels) with { Player = null, Friends = [new(905, 46)] };
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        var initial = route.Next(pixels, map);
        var retry = route.Next(pixels, map);
        Assert.Equal(((char?)'W', 60), (initial.Key, initial.Milliseconds));
        Assert.Equal(((char?)'W', 90), (retry.Key, retry.Milliseconds));
        Assert.Throws<InvalidOperationException>(() => route.Next(pixels, map));
    }

    [Fact]
    public void EmptyUpperPlatformContinuesRightFromTheCurrentPosition()
    {
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        var underPlatform = Scene(832, upperPlatforms: true);
        Assert.Null(route.Next(underPlatform).Key);
        Assert.Equal('W', route.Next(underPlatform).Key);
        // 对齐时人在台面中间，首帧和后续帧都没有箱，直接向右而非折回左端。
        Assert.Equal('D', route.Next(Scene(832, upperPlatforms: true, playerY: 20)).Key);
        var map = CangMuLootNavigation.ReadMap(underPlatform) with { Player = new(838, 24) };
        Assert.Equal('D', route.Next(underPlatform, map).Key);
    }

    [Fact]
    public void EmptyFirstViewStillAlignsToTheTerrainBeforeSweeping()
    {
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        // 右侧木台未入镜时，下层地面仍是默认扫描路线。
        Assert.Equal('S', route.Next(Scene(850, upperPlatforms: true, playerY: 37)).Key);
        Assert.Equal('D', route.Next(Scene(850, upperPlatforms: true, playerY: 49)).Key);
    }

    [Theory]
    [InlineData(830)]
    [InlineData(900)]
    public void SweepsRightFromEitherStartingSide(int playerX)
    {
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        Assert.Equal('D', route.Next(Scene(playerX)).Key);
    }

    [Fact]
    public void ReachingTheRightEdgeFinishesInsteadOfStartingAnotherPass()
    {
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        route.Next(Scene(830));
        route.Next(Scene(907));
        Assert.True(route.Next(Scene(907)).Finished);
    }

    [Fact]
    public void ChecksNearbyUpperPlatformOnceAndSkipsTheGapBetweenPlatforms()
    {
        var state = new CangMuLootNavigation.Progress();
        var catalog = SkyTopDropVision.Load("苍木道");
        var route = new CangMuLootNavigation(catalog, 2m, state);
        var platform = Scene(832, upperPlatforms: true);
        Assert.Null(route.Next(platform).Key);
        Assert.True(route.LookingUp);
        Assert.Empty(state.UpperViews);

        // 上方首帧为空也要飞到台面；恢复后从当前位置继续向右，同一平台只检查一次。
        route = new CangMuLootNavigation(catalog, 2m, state);
        Assert.Equal('W', route.Next(platform).Key);
        Assert.Equal('D', route.Next(Scene(832, upperPlatforms: true, playerY: 21)).Key);
        route = new CangMuLootNavigation(catalog, 2m, state);
        Assert.Equal('D', route.Next(Scene(834, upperPlatforms: true, playerY: 21)).Key);
        Assert.Null(route.Next(Scene(843, upperPlatforms: true, playerY: 21)).Key);
        Assert.False(route.LookingUp);
        Assert.Equal('D', route.Next(Scene(850, upperPlatforms: true)).Key);
        Assert.Single(state.UpperViews);
        Assert.Null(route.Next(Scene(873, upperPlatforms: true)).Key);
        Assert.True(route.LookingUp);
    }

    [Fact]
    public void ResumingRetainsInputBudgetWhileRejectedInputIsNotCounted()
    {
        var state = new CangMuLootNavigation.Progress();
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m, state);
        var first = route.Next(Scene(830));
        Assert.True(state.UsedInput > 0);
        route.InputWasNotSent(first);
        Assert.Equal(0, state.UsedInput);
        route.Next(Scene(830));
        var used = state.UsedInput;
        var resumed = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m, state);
        Assert.Equal('D', resumed.Next(Scene(900)).Key);
        Assert.True(state.UsedInput > used);
    }

    [Fact]
    public void StationaryOrScrollingMapCannotRestartTheTraversalBudget()
    {
        var state = new CangMuLootNavigation.Progress();
        var catalog = SkyTopDropVision.Load("苍木道");
        for (var attempt = 0; attempt < 100 && !state.Finished; attempt++)
            new CangMuLootNavigation(catalog, 2m, state).Next(Scene(attempt % 2 == 0 ? 830 : 880));
        Assert.True(state.Finished);
        Assert.InRange(state.UsedInput, 1, CangMuLootNavigation.MaximumInputAtOneSpeed);
        var after = new CangMuLootNavigation(catalog, 2m, state).Next(Scene(830));
        Assert.True(after.Finished);
        Assert.Null(after.Key);
    }

    [Fact]
    public void ActiveTimeBudgetSurvivesRecreatingTheRoute()
    {
        var state = new CangMuLootNavigation.Progress { ActiveTime = CangMuLootNavigation.MaximumActiveTime };
        Assert.True(new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m, state).Next(Scene(830)).Finished);
        Assert.Equal(0, state.UsedInput);
    }

    [Fact]
    public void VisibleTeamIsMatchedByHorizontalSpacingWithoutUsingVehicleHeight()
    {
        var pixels = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        Bar(238, 200); Bar(688, 320);
        var map = new CangMuLootNavigation.Map(new(830, 35), [new(860, 35)], new(820, 26, 90, 27), [], []);
        var player = CangMuLootNavigation.FindHero(pixels, map);
        Assert.NotNull(player);
        Assert.Equal(250, player.Value.X + player.Value.Width / 2);
        Assert.Null(CangMuLootNavigation.FindHero(pixels, map with { Friends = [new(832, 35)] }));
        Assert.Null(CangMuLootNavigation.FindHero(pixels, map with { Friends = [new(860, 35), new(890, 35)] }));

        void Bar(int x, int y)
        {
            for (var row = y; row < y + 2; row++) for (var col = x; col < x + 24; col++)
            {
                var at = (row * 950 + col) * 3;
                pixels.Bgr[at] = 30; pixels.Bgr[at + 1] = 220; pixels.Bgr[at + 2] = 20;
            }
        }
    }

    private static ScriptPixels Scene(int playerX, bool upperPlatforms = false, int playerY = 49)
    {
        var pixels = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        Fill(820, 26, 4, 2, 100, 100, 100);
        Fill(906, 26, 4, 2, 100, 100, 100);
        Fill(820, 52, 90, 12, 100, 100, 100);
        Fill(playerX, playerY - 1, 3, 3, 255, 255, 0);
        if (upperPlatforms)
        {
            Fill(820, 23, 25, 2, 100, 100, 100);
            Fill(875, 23, 25, 2, 100, 100, 100);
        }
        return pixels;

        void Fill(int x, int y, int width, int height, byte r, byte g, byte b)
        {
            for (var row = y; row < y + height; row++) for (var col = x; col < x + width; col++)
            {
                var at = (row * 950 + col) * 3;
                pixels.Bgr[at] = b; pixels.Bgr[at + 1] = g; pixels.Bgr[at + 2] = r;
            }
        }
    }
}
