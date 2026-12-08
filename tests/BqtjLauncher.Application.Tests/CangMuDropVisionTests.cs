using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>匿名局部裁剪复用生产加载、采样和匹配；空白区域不代表真实整屏误报表现。</summary>
public sealed class CangMuDropVisionTests
{
    [Fact]
    public void RetainedNearbyBoxLeadsToAnUpperPlatformWhenTeammatesOverlap()
    {
        var (pixels, _) = Restore("cangmu-nearby-slope-boxes.png", 220, 82);
        var (minimap, _) = Restore("cangmu-nearby-slope-minimap.png", 809, 21);
        var map = CangMuLootNavigation.ReadMap(minimap);
        // 保留现场血条的相对位置，用合成色条代替角色画面。
        foreach (var (center, top) in new[] { (489, 71), (462, 107), (462, 190), (429, 196), (475, 202) })
            for (var y = top; y < top + 2; y++) for (var x = center - 12; x < center + 12; x++)
            {
                var at = (y * 950 + x) * 3;
                pixels.Bgr[at] = 30;
                pixels.Bgr[at + 1] = 220;
                pixels.Bgr[at + 2] = 20;
            }

        var catalog = SkyTopDropVision.Load("苍木道");
        Assert.Null(CangMuLootNavigation.FindHero(pixels, map));
        Assert.Equal(2, SkyTopDropVision.Find(pixels, null, null, catalog, 550).Count(drop => drop.Required));
        AssertPicksBox(new(catalog, 2m));

        // 已经在向右扫台面时，同一帧也应改为对齐箱子所在的拾取高度。
        var bounds = map.Platforms!.Value;
        var surface = Assert.Single(map.Surfaces, surface => surface.X == 854);
        var sweeping = new CangMuLootNavigation.Progress
        {
            UpperPlatform = surface with { X = surface.X - bounds.X, Y = surface.Y - bounds.Y },
            UpperAligned = true
        };
        AssertPicksBox(new(catalog, 2m, sweeping));

        void AssertPicksBox(CangMuLootNavigation route)
        {
            var step = route.Next(pixels, map);
            Assert.True(step.TargetMove, step.Stage);
            Assert.Equal('W', step.Key);
            Assert.True(route.LookingUp);

            // 抬高后箱子被短暂遮挡，也应继续向左扫箱子所在台面。
            var covered = route.Next(minimap, map with { Player = new(865, 21) });
            Assert.True(covered.TargetMove, covered.Stage);
            Assert.Equal('A', covered.Key);
            Assert.Null(route.Next(minimap, map with { Player = new(855, 21) }).Key);
            Assert.False(route.LookingUp);
        }
    }

    [Fact]
    public void LostViewOfASlopeBoxKeepsSweepingTowardsItsLastSeenArea()
    {
        var (minimap, _) = Restore("cangmu-slope-minimap.png", 809, 21);
        var map = CangMuLootNavigation.ReadMap(minimap) with { Friends = [], Player = new(896, 49) };
        var (pixels, area) = Restore("cangmu-rain-rain-box-01.png", 500, 290);
        var catalog = SkyTopDropVision.Load("苍木道");
        var box = SkyTopDropVision.Find(pixels, null, null, catalog, 550)
            .First(drop => drop.Required && SkyTopSceneVision.Intersects(drop.Bounds, area)).Bounds;
        var heroX = box.X + box.Width / 2 + 195;
        var heroY = box.Y + box.Height / 2 - 1;
        for (var y = heroY; y < heroY + 2; y++) for (var x = heroX - 12; x < heroX + 12; x++)
        {
            var at = (y * 950 + x) * 3;
            pixels.Bgr[at] = 30;
            pixels.Bgr[at + 1] = 220;
            pixels.Bgr[at + 2] = 20;
        }

        var route = new CangMuLootNavigation(catalog, 2m);
        var first = route.Next(pixels, map);
        Assert.True(first.TargetMove, first.Stage);
        Assert.Equal('A', first.Key);
        Assert.False(route.LookingUp);

        var covered = route.Next(minimap, map with { Player = new(886, 49) });
        Assert.True(covered.TargetMove, covered.Stage);
        Assert.Equal('A', covered.Key);
        Assert.False(route.LookingUp);
        Assert.Equal('A', route.Next(minimap, map with { Player = new(883, 49) }).Key);
        Assert.Null(route.Next(minimap, map with { Player = new(877, 49) }).Key);
    }

    [Fact]
    public void TerrainSweepCrossesThenDescendsAndCoversTheSlopeFootBeforeResuming()
    {
        var (pixels, _) = Restore("cangmu-slope-minimap.png", 809, 21);
        var map = CangMuLootNavigation.ReadMap(pixels);
        Assert.Contains(new CangMuLootNavigation.Point(864, 43), map.Ground);
        Assert.Contains(new CangMuLootNavigation.Point(879, 52), map.Ground);
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);

        // 坡顶前沿原路线向右，随后直接降到坡脚高度，最后再短距离向右。
        var entry = Check(858, 40, 'D', 150);
        route.InputWasNotSent(entry);
        Check(858, 40, 'D', 150);
        var descent = Check(870, 40, 'S', 113);
        route.InputWasNotSent(descent);
        Check(870, 40, 'S', 113);
        Check(870, 49, 'D', 50);
        Assert.DoesNotContain("坡", route.Next(pixels, map with { Player = new(874, 49) }).Stage);

        CangMuLootNavigation.Step Check(int x, int y, char key, int milliseconds)
        {
            var step = route.Next(pixels, map with { Player = new(x, y) });
            Assert.Equal(key, step.Key);
            Assert.Equal(milliseconds, step.Milliseconds);
            Assert.False(step.TargetMove);
            return step;
        }
    }

    [Fact]
    public void VisibleBoxInterruptsDownhillSweepAndGetsPriorityOverEmptyPlatformBudget()
    {
        var (terrain, _) = Restore("cangmu-slope-minimap.png", 809, 21);
        var map = CangMuLootNavigation.ReadMap(terrain) with { Friends = [] };
        var catalog = SkyTopDropVision.Load("苍木道");
        var progress = new CangMuLootNavigation.Progress();
        var route = new CangMuLootNavigation(catalog, 2m, progress);
        Assert.Equal(CangMuLootNavigation.DownhillPhase.Approached,
            route.Next(terrain, map with { Player = new(858, 40) }).NextDownhillPhase);

        var (pixels, area) = Restore("cangmu-rain-rain-box-01.png", 550, 270);
        var box = SkyTopDropVision.Find(pixels, null, null, catalog, 550)
            .First(drop => drop.Required && SkyTopSceneVision.Intersects(drop.Bounds, area)).Bounds;
        // 用唯一血条把可见箱子投影到小地图的上层木台，方向与原定的下坡相反。
        var heroX = box.X + box.Width / 2 - 225;
        var heroY = box.Y + box.Height / 2 + 74;
        for (var y = heroY; y < heroY + 2; y++) for (var x = heroX - 12; x < heroX + 12; x++)
        {
            var at = (y * 950 + x) * 3;
            pixels.Bgr[at] = 30;
            pixels.Bgr[at + 1] = 220;
            pixels.Bgr[at + 2] = 20;
        }

        var atSlope = map with { Player = new(870, 40) };
        var next = route.Next(pixels, atSlope);
        Assert.True(next.TargetMove);
        Assert.Equal('W', next.Key);
        Assert.Equal(CangMuLootNavigation.DownhillPhase.Finished, progress.Downhill);

        progress.UpperInput = 1500;
        Assert.True(route.Next(pixels, atSlope).TargetMove);
        Assert.DoesNotContain("坡", route.Next(terrain, map with { Player = new(885, 35) }).Stage);
    }

    [Fact]
    public void RetainedUpperPlatformFrameRecognizesThePartlyCoveredBox()
    {
        var (pixels, _) = Restore("cangmu-upper-occluded-box.png", 86, 86);
        var visibleBox = new ScriptRect(131, 99, 18, 30);
        var drops = SkyTopDropVision.Find(pixels, null, null, SkyTopDropVision.Load("苍木道"), 550);
        Assert.Contains(drops, drop => drop.Name == "稀零箱" && drop.Required
            && SkyTopSceneVision.Intersects(drop.Bounds, visibleBox));
    }

    [Fact]
    public void RetainedGroundFrameRecognizesBothBoxPiles()
    {
        var (pixels, _) = Restore("cangmu-ground-two-piles.png", 310, 455);
        var boxes = SkyTopDropVision.Find(pixels, null, null, SkyTopDropVision.Load("苍木道"), 550)
            .Where(drop => drop.Required).ToArray();
        Assert.Contains(boxes, box => box.Bounds.X is >= 310 and < 405);
        Assert.Contains(boxes, box => box.Bounds.X is >= 515 and < 575);
    }

    [Fact]
    public void OverlappingTeamStillSweepsTowardABoxClearlyToItsRight()
    {
        var (pixels, _) = Restore("cangmu-ground-two-piles.png", 310, 455);
        DrawBar(240, 442); DrawBar(302, 430); DrawBar(346, 236);
        var map = new CangMuLootNavigation.Map(new(881, 48), [new(882, 39), new(878, 48)], new(814, 24, 112, 28),
            [new(884, 38, 18, 1)], Enumerable.Range(814, 112).Select(x => new CangMuLootNavigation.Point(x, 51)).ToArray());
        Assert.Null(CangMuLootNavigation.FindHero(pixels, map));
        var step = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m).Next(pixels, map);
        Assert.Equal('D', step.Key);
        Assert.True(step.TargetMove);

        void DrawBar(int left, int top)
        {
            for (var y = top; y < top + 2; y++) for (var x = left; x < left + 24; x++)
            {
                var at = (y * 950 + x) * 3;
                pixels.Bgr[at] = 30; pixels.Bgr[at + 1] = 220; pixels.Bgr[at + 2] = 20;
            }
        }
    }

    public static IEnumerable<object[]> VisibleBoxes()
    {
        // 两组使用采集manifest原坐标；连续帧用于稳定性回归，不视作独立准确率样本。
        foreach (var frame in new[] { "01", "02", "03" })
        {
            yield return new object[] { $"cangmu-first-loot-strip-{frame}.png", 220, 365 };
            yield return new object[] { $"cangmu-first-boxes-overlap-{frame}.png", 310, 390 };
            yield return new object[] { $"cangmu-second-slope-and-ground-{frame}.png", 140, 315 };
            yield return new object[] { $"cangmu-second-stacked-boxes-{frame}.png", 280, 410 };
            yield return new object[] { $"cangmu-second-slope-boxes-{frame}.png", 175, 340 };
        }
        // 雨中采集未保存原坐标，只验证局部图案；明确放到无遮挡的战场位置。
        foreach (var frame in new[] { "01", "03" })
            yield return new object[] { $"cangmu-rain-rain-box-{frame}.png", 400, 380 };
    }

    [Theory]
    [MemberData(nameof(VisibleBoxes))]
    public void VisibleBoxIsLocatedByProductionMatcher(string file, int x, int y)
    {
        var (image, area) = Restore(file, x, y);
        // 大裁剪仍核对独立箱的位置，不能用旁边叠放箱的命中掩盖独立箱漏检。
        if (file.StartsWith("cangmu-first-loot-strip", StringComparison.Ordinal)) area = new(237, 365, 40, 65);
        if (file.StartsWith("cangmu-second-slope-and-ground", StringComparison.Ordinal)) area = new(402, 410, 43, 65);
        var drops = SkyTopDropVision.Find(image, null, null, SkyTopDropVision.Load("苍木道"), 550);
        Assert.Contains(drops, drop => drop.Name == "稀零箱" && drop.Required
            && SkyTopSceneVision.Intersects(drop.Bounds, area));
    }

    [Theory]
    [InlineData("cangmu-second-coupon-candidate-01.png", 535, 420)]
    [InlineData("cangmu-second-coupon-candidate-02.png", 535, 420)]
    [InlineData("cangmu-second-coupon-candidate-03.png", 535, 420)]
    [InlineData("cangmu-rain-rain-background-01.png", 400, 300)]
    [InlineData("cangmu-rain-rain-background-03.png", 400, 300)]
    public void ConfirmedNonVoucherAndRainBackgroundAreNotMaterials(string file, int x, int y)
    {
        var (image, _) = Restore(file, x, y);
        var drops = SkyTopDropVision.Find(image, null, null, SkyTopDropVision.Load("苍木道"), 550);
        Assert.DoesNotContain(drops, drop => drop.Name == "稀零箱" || drop.Kind == SkyTopDropVision.DropKind.Voucher);
    }

    [Theory]
    [InlineData("01")]
    [InlineData("02")]
    [InlineData("03")]
    public void MixedEquipmentEffectsWithASingleVoucherDoNotTriggerGroundPickup(string suffix)
    {
        // 旧装备反例右侧混有一张真实商券；它不能当稀零箱，也不足以触发券堆降高。
        var (image, _) = Restore($"cangmu-first-equipment-effects-{suffix}.png", 500, 365);
        var drops = SkyTopDropVision.Find(image, null, null, SkyTopDropVision.Load("苍木道"), 550);
        Assert.DoesNotContain(drops, drop => drop.Required);
        Assert.InRange(drops.Count(drop => drop.Kind == SkyTopDropVision.DropKind.Voucher), 0, 1);
    }

    [Fact]
    public void VoucherPileFromATreasureZombieIsRecognizedWithoutCountingAsMaterial()
    {
        // 下移镜头后的真实局部，两张清晰商券旁仍有重叠物品；共享模板不改变刷满目标。
        var (image, _) = Restore("cangmu-ground-vouchers.png", 765, 426);
        var drops = SkyTopDropVision.Find(image, null, null, SkyTopDropVision.Load("苍木道"), 550);
        var vouchers = drops.Where(drop => drop.Kind == SkyTopDropVision.DropKind.Voucher).ToArray();
        Assert.Contains(vouchers, drop => drop.Bounds.X is >= 773 and <= 780);
        Assert.Contains(vouchers, drop => drop.Bounds.X is >= 842 and <= 849);
        Assert.All(vouchers, drop => Assert.False(drop.Required));
    }

    [Theory]
    [InlineData("cangmu-ground-boxes.png", 320, 415)]
    [InlineData("cangmu-ground-vouchers.png", 765, 426)]
    public void TerrainRouteIsTheSameWithBoxesVouchersOrNoVisibleDrops(string file, int x, int y)
    {
        var (image, _) = Restore(file, x, y);
        var (map, area) = Restore("cangmu-ground-minimap.png", 809, 21);
        for (var row = area.Y; row < area.Y + area.Height; row++)
            Array.Copy(map.Bgr, (row * 950 + area.X) * 3, image.Bgr, (row * 950 + area.X) * 3, area.Width * 3);
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 1m);
        // 战后P1黄点仍在高处。人物重叠时，箱子和商券都不改变默认地形路线。
        var emptyStep = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 1m).Next(map);
        var step = route.Next(image);
        Assert.Equal(emptyStep, step);
        Assert.False(step.TargetMove);
    }

    [Fact]
    public void NearbyPlatformStillSweepsRightWhenTeammatesCoverP1()
    {
        var (pixels, _) = Restore("cangmu-visible-ground-pile.png", 405, 478);
        var map = new CangMuLootNavigation.Map(new(885, 50), [new(885, 47)], new(814, 25, 108, 29),
            [new(876, 39, 25, 1)], Enumerable.Range(814, 108).Select(x => new CangMuLootNavigation.Point(x, 53)).ToArray());
        var catalog = SkyTopDropVision.Load("苍木道");
        Assert.True(SkyTopDropVision.Find(pixels, null, null, catalog, 550).Count(item => item.Required) >= 3);
        var route = new CangMuLootNavigation(catalog, 2m);
        var empty = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        Assert.Null(route.Next(pixels, map).Key);
        Assert.True(route.LookingUp);
        Assert.Equal('W', route.Next(empty, map).Key);
        Assert.Equal('D', route.Next(empty, map with { Player = new(885, 36) }).Key);
        var end = map with { Player = new(900, 36) };
        Assert.Null(route.Next(empty, end).Key);
        Assert.False(route.LookingUp);
        Assert.Equal('S', route.Next(empty, end).Key);
        Assert.Equal('D', route.Next(empty, end with { Player = new(900, 50) }).Key);
    }

    [Fact]
    public void RealUpperPlatformIsSweptAtItsHeightEvenBeforeAnyBoxIsVisible()
    {
        var (pixels, _) = Restore("cangmu-upper-minimap.png", 809, 21);
        // 平台位于y=39，下方的实心地面在y=53。空台面抬高后从当前位置向右飞。
        var map = CangMuLootNavigation.ReadMap(pixels) with { Player = new(891, 45) };
        var platform = Assert.Single(map.Surfaces, surface => surface.Y == 39 && surface.X <= 891 && surface.X + surface.Width > 891);
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        Assert.Null(route.Next(pixels, map).Key);
        Assert.True(route.LookingUp);
        Assert.Equal('W', route.Next(pixels, map).Key);
        Assert.Equal('D', route.Next(pixels, map with { Player = new(891, 36) }).Key);
        Assert.Null(route.Next(pixels, map with { Player = new(platform.X + platform.Width - 1, 36) }).Key);
        Assert.False(route.LookingUp);
    }

    [Fact]
    public void SplitUpperRimInTheRealMiniMapStaysOneTraversablePlatform()
    {
        var (pixels, _) = Restore("cangmu-upper-minimap.png", 809, 21);
        var map = CangMuLootNavigation.ReadMap(pixels);
        Assert.Contains(map.Surfaces, surface => surface.Y == 25 && surface.X <= 832 && surface.X + surface.Width >= 866);
    }

    [Fact]
    public void UpperViewRevealsABoxThenFinishesThePlatformAndReturnsToGround()
    {
        var map = new CangMuLootNavigation.Map(new(842, 42), [], new(820, 24, 100, 34),
            [new(832, 26, 30, 1)], Enumerable.Range(820, 100).Select(x => new CangMuLootNavigation.Point(x, 55)).ToArray());
        var lower = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        var (upper, _) = Restore("cangmu-ground-boxes.png", 320, 200);
        // 上层视角复用实图箱体。游戏画面给出唯一人物后，走位必须优先向上够到箱子。
        for (var y = 364; y < 366; y++) for (var x = 395; x < 419; x++)
        {
            var at = (y * 950 + x) * 3;
            upper.Bgr[at] = 30; upper.Bgr[at + 1] = 220; upper.Bgr[at + 2] = 20;
        }
        var route = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 2m);
        Assert.Null(route.Next(lower, map).Key);
        Assert.True(route.LookingUp);
        Assert.Equal('W', route.Next(upper, map).Key);
        Assert.Equal('D', route.Next(lower, map with { Player = new(842, 23) }).Key);
        var afterPickup = map with { Player = new(861, 23) };
        Assert.Null(route.Next(lower, afterPickup).Key);
        Assert.False(route.LookingUp);
        Assert.Equal('S', route.Next(lower, afterPickup).Key);
        Assert.Equal('D', route.Next(lower, map with { Player = new(861, 52) }).Key);
    }

    [Fact]
    public void VisibleBoxAcrossTheScreenFirstAlignsToThePlatformHoldingIt()
    {
        var (pixels, area) = Restore("cangmu-rain-rain-box-01.png", 550, 270);
        DrawHero(pixels, 453);
        var map = new CangMuLootNavigation.Map(new(840, 44), [], new(818, 25, 100, 33),
            [new(851, 33, 46, 1)], Enumerable.Range(818, 100).Select(x => new CangMuLootNavigation.Point(x, 57)).ToArray());
        var catalog = SkyTopDropVision.Load("苍木道");
        Assert.NotNull(CangMuLootNavigation.FindHero(pixels, map));
        Assert.Contains(SkyTopDropVision.Find(pixels, null, null, catalog, 550),
            drop => drop.Required && SkyTopSceneVision.Intersects(drop.Bounds, area));
        var route = new CangMuLootNavigation(catalog, 2m);
        // 箱子在画面里的横向距离更大，仍先对齐台面高度，避免在台下追箱。
        Assert.Equal('W', route.Next(pixels, map).Key);
        Assert.True(route.LookingUp);
        var (aligned, _) = Restore("cangmu-rain-rain-box-01.png", 550, 270);
        DrawHero(aligned, 260);
        var move = route.Next(aligned, map with { Player = new(840, 30) });
        Assert.Equal('D', move.Key);
        Assert.True(move.TargetMove);

        static void DrawHero(ScriptPixels image, int top)
        {
            for (var y = top; y < top + 2; y++) for (var x = 235; x < 259; x++)
            {
                var at = (y * 950 + x) * 3;
                image.Bgr[at] = 30; image.Bgr[at + 1] = 220; image.Bgr[at + 2] = 20;
            }
        }
    }

    /// <summary>保留生产HUD与抽奖区排除规则，不把小图直接当整张战场输入。</summary>
    private static (ScriptPixels Image, ScriptRect Area) Restore(string file, int x, int y)
    {
        using var bitmap = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
        var data = bitmap.LockBits(new(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var image = new ScriptPixels(950, 600, new byte[950 * 600 * 3]);
        try
        {
            for (var row = 0; row < bitmap.Height; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, image.Bgr, ((row + y) * 950 + x) * 3, bitmap.Width * 3);
        }
        finally { bitmap.UnlockBits(data); }
        return (image, new(x, y, bitmap.Width, bitmap.Height));
    }
}
