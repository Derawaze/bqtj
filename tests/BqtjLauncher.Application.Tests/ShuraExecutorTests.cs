using System.Diagnostics;
using System.IO;
using BqtjLauncher.Domain;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>用合成周记录、菜单和战斗验证真实执行器；任何拾取或额外输入都会让夹具失败。</summary>
public sealed class ShuraExecutorTests
{
    private static readonly string[] SkipActions = ["关闭难度", "关闭列表", "城镇系统", "保存存档", "关闭系统"];
    private static readonly string[] HigherStages = ["沃土镇", "西峰"];
    private static readonly int[] HigherDifficulties = [9, 9];
    [Fact]
    public void AShuraWordInTheSceneIsNotAResultReturnButton()
    {
        Assert.False(ShuraSceneVision.HasResult(new(1, Stopwatch.GetTimestamp(), [new("修罗战士", new(365, 445, 80, 20), .99)])));
        Assert.True(ShuraSceneVision.HasResult(new(1, Stopwatch.GetTimestamp(), [new("返回修罗地图", new(365, 445, 80, 20), .99)])));
    }
    [Fact]
    public async Task PartialWaveInTheNumericCropCannotLowerAFiveSecondBattle()
    {
        var vision = new ShuraVision { ShortClockWithWavePrefix = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal<int>([8], vision.EnteredDifficulties);
        Assert.Equal(0, vision.CancelledRevives); Assert.Equal(8, vision.Records[0]);
    }

    [Fact]
    public async Task OneLongClockFrameMustBeConfirmedBeforeExitingOrLowering()
    {
        var vision = new ShuraVision { OneFrameLongClock = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal<int>([8], vision.EnteredDifficulties);
        Assert.Equal(8, vision.Records[0]);
    }
    [Fact]
    public void XiaShaTitleCalibrationDoesNotMergeOtherStageNames()
    {
        Assert.Equal("下沙[辅助]", ShuraSceneVision.NormalizeStageText("下秒[辅助]"));
        Assert.Equal("西池[团战]", ShuraSceneVision.NormalizeStageText("西池[团战]"));
        Assert.Equal("西峰[团战]", ShuraSceneVision.NormalizeStageText("西峰[团战]"));
    }
    [Fact]
    public async Task CurrentListNameReplacesOldResourceNameWithoutChangingTheEntry()
    {
        var vision = new ShuraVision { CurrentStageName = "水升村" }; vision.Records[0] = 0;
        await RunAsync(vision, new(9));
        Assert.Single(vision.EnteredDifficulties); Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task UnreadableListNameComesFromTheCurrentDifficultyTitle()
    {
        var vision = new ShuraVision { HideStageName = true, CurrentStageName = "水升村" }; vision.Records[0] = 0;
        var stages = new List<string>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await RunAsync(vision, new(9), (stage, _) => stages.Add(stage), deadline.Token);
        Assert.Contains("水升村：进入修罗九", stages);
        Assert.Single(vision.EnteredDifficulties); Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task CollapsesTheOfficialSidebarBeforePlanningTheCurrentRightColumn()
    {
        var vision = new ShuraVision { OfficialSidebarOpen = true, RightThirdStageName = "青纱镇" };
        vision.Records[12] = 0;
        var stages = new List<string>();
        await RunAsync(vision, new(9), (stage, _) => stages.Add(stage));
        Assert.Equal("收起官方侧栏", vision.Actions[0]);
        Assert.Contains("青纱镇：进入修罗九", stages);
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.DoesNotContain(stages, stage => stage.Contains("毒窟", StringComparison.Ordinal));
        Assert.Single(vision.RecordSnapshots);
    }

    [Fact]
    public async Task EmptySlotIsNotAddedToTheCurrentPlan()
    {
        var vision = new ShuraVision { MissingStageIndex = 12 };
        await RunAsync(vision, new(9));
        Assert.Empty(vision.EnteredStages);
        Assert.Equal(19, vision.ReadRecords.Count);
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task AVisibleStageWithUnreadableTextIsRecheckedInsteadOfSkipped()
    {
        var vision = new ShuraVision { FadingStageIndex = 12 };
        vision.Records[12] = 0;
        await RunAsync(vision, new(9));
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal(9, vision.Records[12]);
    }

    [Fact]
    public async Task AnUnexpectedInventoryPanelIsClosedBeforeReadingTheList()
    {
        var vision = new ShuraVision { InventoryOverList = true };
        await RunAsync(vision, new(9));
        Assert.Equal("关闭背包", vision.Actions[0]);
        Assert.Equal(20, vision.ReadRecords.Count);
        Assert.Empty(vision.EnteredStages);
    }

    [Fact]
    public async Task UnexpectedBattleSettingsAreClosedAndTheSameBattleContinues()
    {
        var vision = new ShuraVision { OpenSettingsOnFirstBattle = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(9));
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal(9, vision.Records[0]);
        Assert.Single(vision.Actions, action => action == "关闭意外战斗设置");
        Assert.Single(vision.Actions, action => action == "退出关卡");
    }
    [Fact]
    public async Task FixedDifficultyWaitsForButtonPositionsToSettle()
    {
        var vision = new ShuraVision { AnimateTitle = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(9));
        Assert.Single(vision.EnteredDifficulties); Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData("方舟顶层[冷门]")]
    [InlineData("方舟顶层[冷门")]
    [InlineData("方舟顶层［冷门")]
    public void StageNameDoesNotDependOnTheModeSuffixClosingBracket(string text)
    {
        // 实机整页OCR漏右括号，文字位置和关卡名均已稳定；模式备注不参与选关身份核对。
        var frame = new ScriptVisionFrame(1, Stopwatch.GetTimestamp(), [new(text, new(420, 124, 108, 14), .897483)]);
        Assert.Equal("方舟顶层", ShuraSceneVision.ReadDifficultyStageName(frame));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MissingModeBracketOrWholeMenuTitleDoesNotBlockFixedDifficultyClick(bool missingMenuTitle, bool missingListName)
    {
        var vision = new ShuraVision
        {
            CurrentStageName = "方舟顶层",
            MissingModeClosingBracket = true,
            MissingMenuTitle = missingMenuTitle,
            HideStageName = missingListName
        };
        vision.Records[0] = 0;
        var stages = new List<string>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(9), (stage, _) => stages.Add(stage), deadline.Token);
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal("town", vision.State);
        Assert.Equal(0, vision.NarrowTitleReads);
        Assert.Contains(missingMenuTitle && missingListName ? "左列第1项：进入修罗九" : "方舟顶层：进入修罗九", stages);
    }

    [Fact]
    public async Task DamagedModeSuffixStillRejectsAnotherStage()
    {
        var vision = new ShuraVision { MissingModeClosingBracket = true, WrongStageTitle = true };
        vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(vision, new(9), token: deadline.Token));
        Assert.Empty(vision.EnteredDifficulties);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(20, false)]
    public void FixedDifficultyChecksTheButtonsInsteadOfRequiringATitle(int offsetY, bool expected)
    {
        var frame = new ScriptVisionFrame(1, Stopwatch.GetTimestamp(),
            [new("修罗一", new(340, 172 + offsetY, 51, 21), .99), new("修罗二", new(557, 174 + offsetY, 48, 19), .99)]);
        Assert.Equal(expected, ShuraSceneVision.IsDifficultyLayoutReady(frame));
    }

    [Fact]
    public async Task StableWrongStageTitleNeverStartsBattle()
    {
        var vision = new ShuraVision { WrongStageTitle = true }; vision.Records[0] = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(vision, new(9)));
        Assert.Empty(vision.EnteredDifficulties);
    }
    [Fact]
    public async Task AllWeeklyNineRecordsSkipWithoutEnteringAnyBattleAndReturnTown()
    {
        var vision = new ShuraVision { State = "difficulty" };
        await RunAsync(vision, new(Difficulty: null));
        Assert.Equal("town", vision.State);
        Assert.Equal(SkipActions, vision.Actions);
        Assert.Equal(20, vision.ReadRecords.Count);
    }

    [Fact]
    public async Task HigherRequestedDifficultyRunsOnlyLowerOrUnclearedStagesAndReturnsThroughShuraResult()
    {
        var vision = new ShuraVision { DelayCrystalReward = true };
        vision.Records[0] = 3; vision.Records[10] = 0;
        await RunAsync(vision, new(9));
        Assert.Equal(HigherStages, vision.EnteredStages);
        Assert.Equal(HigherDifficulties, vision.EnteredDifficulties);
        Assert.Equal(2, vision.Actions.Count(action => action == "返回修罗"));
        Assert.Equal(1, vision.AiToggles);
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task HighestAvailableDoesNotReplayWhenTheRecordAlreadyReachesThatLevel()
    {
        var vision = new ShuraVision { HighestEnabled = 4 };
        vision.Records[0] = 4;
        await RunAsync(vision, new(Difficulty: null));
        Assert.Empty(vision.EnteredDifficulties);
        Assert.Contains("关闭难度", vision.Actions);
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task RequestedEightSkipsEightAndNineAndNeverSelectsTheAvailableNinthLevel()
    {
        var vision = new ShuraVision();
        vision.Records[0] = 8; vision.Records[1] = 7; vision.Records[2] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal(2, vision.EnteredDifficulties.Count);
        Assert.All(vision.EnteredDifficulties, level => Assert.Equal(8, level));
        Assert.DoesNotContain("沃土镇", vision.EnteredStages);
        Assert.Equal("town", vision.State);
    }


    [Fact]
    public async Task OneListSnapshotPlansEveryStageBeforeAnyBattleInput()
    {
        var vision = new ShuraVision(); vision.Records[0] = 0; vision.Records[10] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal(20, vision.RecordsReadBeforeFirstStage);
        Assert.Single(vision.RecordSnapshots);
        Assert.Equal(20, vision.ReadRecords.Count);
        Assert.Equal(HigherStages, vision.EnteredStages);
        Assert.All(vision.EnteredDifficulties, level => Assert.Equal(8, level));
    }

    [Fact]
    public async Task EmptyTimeOcrWithAConfirmedEightIconDoesNotInterruptTheSingleSnapshotPlan()
    {
        var vision = new ShuraVision { EmptyEightRecordIndex = 13 }; vision.Records[13] = 8;
        await RunAsync(vision, new(8));
        Assert.Equal(20, vision.ReadRecords.Count); Assert.Single(vision.RecordSnapshots);
        Assert.Empty(vision.EnteredStages); Assert.Equal("town", vision.State);
        Assert.Contains("关闭列表", vision.Actions); Assert.Contains("保存存档", vision.Actions);
    }
    [Fact]
    public async Task ConfirmedEightWithUnreadableTimeStillRunsWhenTheRequestedDifficultyIsNine()
    {
        var vision = new ShuraVision { EmptyEightRecordIndex = 13 }; vision.Records[13] = 8;
        await RunAsync(vision, new(9));
        Assert.Equal("宝伦镇", Assert.Single(vision.EnteredStages));
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Single(vision.RecordSnapshots); Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public async Task OffsetEightRecordPlansTheStageWithoutPausing(int requested)
    {
        var vision = new ShuraVision { EmptyEightRecordIndex = 14, EightRecordFixture = "shura-completed-eight-offset.png" };
        vision.Records[14] = 8;
        await RunAsync(vision, new(requested));
        Assert.Equal(20, vision.ReadRecords.Count); Assert.Single(vision.RecordSnapshots);
        if (requested == 8) Assert.Empty(vision.EnteredStages);
        else
        {
            Assert.Equal("霸王坡", Assert.Single(vision.EnteredStages));
            Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        }
        Assert.Equal("town", vision.State);
    }
    [Fact]
    public async Task UnreadableRecordKeepsTheListWithoutOpeningAnyStage()
    {
        var vision = new ShuraVision(); vision.Records[0] = -1;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(vision, new(9)));
        Assert.Contains("本周通关记录", error.Message);
        Assert.Empty(vision.EnteredStages); Assert.Empty(vision.Actions);
        Assert.Equal("list", vision.State);
    }

    [Fact]
    public async Task UnavailableSpecifiedDifficultyDoesNotFallBackOrEnterTheBattle()
    {
        var vision = new ShuraVision { HighestEnabled = 4 }; vision.Records[0] = 3;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(vision, new(9)));
        Assert.Empty(vision.EnteredDifficulties); Assert.Equal("difficulty", vision.State);
    }

    [Fact]
    public async Task CancellationAtClearDoesNotSendExitOrNextStageInputs()
    {
        using var stop = new CancellationTokenSource();
        var vision = new ShuraVision(); vision.Records[0] = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(9),
            (stage, _) => { if (stage.StartsWith("已确认修罗通关", StringComparison.Ordinal)) stop.Cancel(); }, stop.Token));
        Assert.Equal("battle", vision.State); Assert.DoesNotContain("关卡系统", vision.Actions);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("difficulty")]
    [InlineData("result")]
    [InlineData("battle")]
    [InlineData("revive")]
    public async Task TakeoverRecognizesShuraAndNormalizesItBeforeExitingSave(string state)
    {
        var vision = new ShuraVision { State = state };
        await WithSessionAsync(async (executor, session, token) =>
        {
            Assert.True(await executor.IsInSaveAsync(session, token));
            await executor.ExitSaveAsync(session, (_, _) => { }, token);
        }, vision);
        Assert.Equal("home", vision.State);
        if (state == "revive") Assert.Equal(1, vision.CancelledRevives); else Assert.Contains("关闭列表", vision.Actions);
    }

    [Fact]
    public async Task TakeoverRecognizesBossClockWithoutWaveNumbers()
    {
        var vision = new ShuraVision { State = "battle", TimeoutFirstAttempt = true };
        await WithSessionAsync(async (executor, session, token) =>
        {
            Assert.True(await executor.IsInSaveAsync(session, token));
            await executor.ExitSaveAsync(session, (_, _) => { }, token);
        }, vision);
        Assert.Equal("home", vision.State);
        Assert.Contains("退出关卡", vision.Actions);
    }
    [Fact]
    public async Task FailedBattleCancelsReviveAndRetriesTheSameEighthDifficulty()
    {
        var vision = new ShuraVision { FailuresBeforeSuccess = 1 }; vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await RunAsync(vision, new(8), token: deadline.Token);
        Assert.Equal(1, vision.CancelledRevives);
        Assert.Equal(2, vision.EnteredDifficulties.Count);
        Assert.All(vision.EnteredDifficulties, level => Assert.Equal(8, level));
        Assert.Equal(8, vision.Records[0]); Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData("town-map", false)]
    [InlineData("town-map", true)]
    [InlineData("ordinary-defeat", false)]
    [InlineData("list", false)]
    public async Task CancelReviveReturnsToTheMapAndReopensShura(string destination, bool ignoreFirstEntryClick)
    {
        var vision = new ShuraVision { FailuresBeforeSuccess = 1, ReviveDestination = destination, IgnoreFirstMapEntryClick = ignoreFirstEntryClick };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await RunAsync(vision, new(8), token: stop.Token);
        Assert.Equal(1, vision.CancelledRevives);
        Assert.Equal<int>([8, 8], vision.EnteredDifficulties);
        Assert.Equal(destination == "list" ? 0 : ignoreFirstEntryClick ? 2 : 1, vision.MapEntryClicks);
        Assert.Equal(destination == "ordinary-defeat", vision.Actions.Contains("关闭普通评价"));
        Assert.Equal(8, vision.Records[0]);
        Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLastBattleFrameAfterCancellingReviveDoesNotReopenBattleSettings(bool startAtRevive)
    {
        var vision = new ShuraVision
        {
            State = startAtRevive ? "revive" : "list",
            FailuresBeforeSuccess = startAtRevive ? 0 : 1,
            ReviveDestination = "town-map",
            FadeBattleAfterRevive = true
        };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(8), token: stop.Token);
        Assert.Equal(1, vision.CancelledRevives);
        Assert.Equal(1, vision.MapEntryClicks);
        Assert.Equal(startAtRevive ? 1 : 2, vision.EnteredDifficulties.Count);
        Assert.All(vision.EnteredDifficulties, level => Assert.Equal(8, level));
        Assert.Equal(8, vision.Records[0]);
    }

    [Fact]
    public async Task AnExitArrowCannotBypassTheFollowingReviveAndRetry()
    {
        var vision = new ShuraVision { ReviveAfterFirstBattleFrame = true, HideWaveNumbers = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal(1, vision.CancelledRevives);
        Assert.Equal<int>([8, 8], vision.EnteredDifficulties);
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task RewardBannerAloneConfirmsShuraEvenWithStaleWaveAndBossReadings()
    {
        var vision = new ShuraVision
        {
            ShowRewardBanner = true,
            HideExitArrow = true,
            HideCrystalReward = true,
            PendingWaves = true,
            PersistentBoss = true
        };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await RunAsync(vision, new(8), token: stop.Token);
        Assert.Equal(8, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal(8, vision.Records[0]);
        Assert.Equal(0, vision.AiToggles);
    }

    [Fact]
    public async Task ReviveWhileOpeningExitCountsAsFailureAndRetriesBeforeLowering()
    {
        var vision = new ShuraVision { TimeoutFirstAttempt = true, ReviveWhenOpeningSettings = true };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await RunAsync(vision, new(8), token: stop.Token);
        Assert.Equal(1, vision.CancelledRevives);
        Assert.Equal<int>([8, 8, 7], vision.EnteredDifficulties);
        Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LastWaveWithoutAnArrowOrReturnButtonAloneCannotConfirmSuccess(bool resultPage)
    {
        var vision = new ShuraVision { HideCrystalReward = true, HideExitArrow = true, AutomaticBattleResult = resultPage, ResultWithoutVictory = true }; vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(8), token: stop.Token));
        Assert.DoesNotContain("关卡系统", vision.Actions);
        Assert.DoesNotContain("返回修罗", vision.Actions);
        Assert.DoesNotContain("保存存档", vision.Actions);
    }

    [Fact]
    public async Task CompletedWavesAndExitArrowDoNotNeedTheTransientCrystalPopup()
    {
        var vision = new ShuraVision { HideCrystalReward = true }; vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await RunAsync(vision, new(8), token: stop.Token);
        Assert.Equal(8, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task ExitArrowCompletesADuelWithoutWaveNumbersOrCrystalPopup()
    {
        var vision = new ShuraVision { HideWaveNumbers = true, HideCrystalReward = true }; vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await RunAsync(vision, new(9), token: stop.Token);
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task BossAbsenceCompletesADuelWithoutAnArrowOrCrystalPopup()
    {
        var vision = new ShuraVision { HideWaveNumbers = true, HideExitArrow = true, HideCrystalReward = true, UseBossHealth = true };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await RunAsync(vision, new(9), token: stop.Token);
        // 前两帧有血条，第3帧开始消失，第4帧满两秒，第5帧打开设置。
        Assert.Equal(5, vision.BattleSettingsSnapshot);
        Assert.Equal(9, vision.Records[0]);
        Assert.Single(vision.Actions, action => action == "退出关卡");
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task BossAbsenceCannotEndAKnownUnfinishedWaveWhenWaveTextDrops()
    {
        var vision = new ShuraVision
        {
            DropWaveTextMidBattle = true,
            HideExitArrow = true,
            HideCrystalReward = true,
            UseBossHealth = true
        };
        vision.Records[0] = 0;
        var reports = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await RunAsync(vision, new(9), (stage, _) => reports.Add(stage), stop.Token);
        Assert.Contains("修罗自动战斗 11/11", reports);
        Assert.Equal(9, vision.Records[0]);
    }

    [Theory]
    [InlineData("000")]
    [InlineData("001")]
    [InlineData("002")]
    [InlineData("wide")]
    public async Task ObservedEdgeAndWideExitArrowsCompleteTheStageWithoutWaveNumbers(string frame)
    {
        var vision = new ShuraVision { HideWaveNumbers = true, HideCrystalReward = true, ExitArrowCrop = frame };
        vision.Records[0] = 0;
        // 测试限时覆盖进关、连续两帧识别和退关，在并行 CI 中也留够结算时间。
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await RunAsync(vision, new(9), token: stop.Token);
        Assert.Equal(9, vision.Records[0]);
        Assert.Single(vision.Actions, action => action == "退出关卡");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExitArrowCannotCompleteWhileWavesOrBossAreStillVisible(bool boss)
    {
        var vision = new ShuraVision { HideCrystalReward = true, PersistentBoss = boss, PendingWaves = !boss };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(9), token: stop.Token));
        Assert.DoesNotContain("关卡系统", vision.Actions); Assert.DoesNotContain("保存存档", vision.Actions);
    }

    [Fact]
    public async Task MissingWaveTextCannotEraseTheLastConfirmedUnfinishedWave()
    {
        var vision = new ShuraVision { DropWaveTextMidBattle = true, HideCrystalReward = true, ExitArrowCrop = "wide" };
        vision.Records[0] = 0;
        var reports = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(9), (stage, _) => reports.Add(stage), stop.Token);

        Assert.Contains("修罗自动战斗 11/11", reports);
        Assert.Equal(9, vision.Records[0]);
        Assert.Single(vision.Actions, action => action == "退出关卡");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingArrowOrABlockingPanelCannotCompleteADuel(bool blocked)
    {
        var vision = new ShuraVision { HideWaveNumbers = true, HideCrystalReward = true, HideExitArrow = !blocked, BlockingBattlePanel = blocked };
        vision.Records[0] = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(9), token: stop.Token));
        Assert.DoesNotContain("关卡系统", vision.Actions); Assert.DoesNotContain("保存存档", vision.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BossClockOverThirtyMinutesExitsAndLowersTheSameStageBeforeContinuing(bool numericReadOnly)
    {
        var vision = new ShuraVision { TimeoutFirstAttempt = true, ClockOnlyOnNumericRead = numericReadOnly };
        vision.Records[0] = 0; vision.Records[1] = 0;
        var reports = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await RunAsync(vision, new(8), (stage, _) => reports.Add(stage), stop.Token);
        Assert.Equal<string>(["沃土镇", "沃土镇", "杨梅岭"], vision.EnteredStages);
        Assert.Equal<int>([8, 7, 8], vision.EnteredDifficulties);
        Assert.Equal(0, vision.CancelledRevives); Assert.Equal(7, vision.Records[0]); Assert.Equal(8, vision.Records[1]);
        Assert.Contains(reports, stage => stage.Contains("降级通关1关", StringComparison.Ordinal));
        Assert.DoesNotContain(reports, stage => stage.Contains("失败1/3", StringComparison.Ordinal));
        Assert.Equal("town", vision.State);
    }
    [Theory]
    [InlineData("town")]
    [InlineData("town-map")]
    public async Task ThirdFailureLowersTheSameStageAndTheNextStageStartsAtThePlanDifficulty(string destination)
    {
        var vision = new ShuraVision { FailuresBeforeSuccess = 3, ReviveDestination = destination };
        vision.Records[0] = 0; vision.Records[1] = 0;
        var reports = new List<string>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(8), (stage, _) => reports.Add(stage), deadline.Token);
        Assert.Equal(3, vision.CancelledRevives);
        Assert.Equal<int>([8, 8, 8, 7, 8], vision.EnteredDifficulties);
        Assert.Equal(4, vision.EnteredStages.Count(name => name == "沃土镇"));
        Assert.Equal(7, vision.Records[0]); Assert.Equal(8, vision.Records[1]);
        Assert.Contains(reports, stage => stage.Contains("失败3次", StringComparison.Ordinal) && stage.Contains("降为修罗七", StringComparison.Ordinal));
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task FailureAtTheLowestDifficultyKeepsTheStageUnclearedAndContinues()
    {
        var vision = new ShuraVision { AlwaysFailFirstStage = true }; vision.Records[0] = 0; vision.Records[1] = 0;
        var reports = new List<string>();
        await RunAsync(vision, new(2), (stage, _) => reports.Add(stage));
        Assert.Equal<int>([2, 2, 2, 1, 1, 1, 2], vision.EnteredDifficulties);
        Assert.Equal(6, vision.CancelledRevives); Assert.Equal(0, vision.Records[0]);
        Assert.Contains(reports, stage => stage.Contains("修罗一仍未通关", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoweringToAnAlreadyClearedWeeklyDifficultyDoesNotReplayIt()
    {
        var vision = new ShuraVision { FailuresBeforeSuccess = 3 }; vision.Records[0] = 7;
        await RunAsync(vision, new(8));
        Assert.Equal<int>([8, 8, 8], vision.EnteredDifficulties);
        Assert.Equal(7, vision.Records[0]); Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task EachLowerDifficultyGetsItsOwnThreeFailures()
    {
        var vision = new ShuraVision { FirstStageWinningDifficulty = 6 }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal<int>([8, 8, 8, 7, 7, 7, 6], vision.EnteredDifficulties);
        Assert.Equal(6, vision.CancelledRevives); Assert.Equal(6, vision.Records[0]);
    }

    [Fact]
    public async Task RepeatedTimeoutsStopLoweringAtOneAndContinueWithThePlanDifficulty()
    {
        var vision = new ShuraVision { TimeoutEveryDifficulty = true }; vision.Records[0] = 0; vision.Records[1] = 0;
        await RunAsync(vision, new(2));
        Assert.Equal<int>([2, 1, 2], vision.EnteredDifficulties);
        Assert.Equal(0, vision.CancelledRevives); Assert.Equal(0, vision.Records[0]);
    }

    [Fact]
    public async Task ClaimsEveryAvailableTreasureAfterTheLastBattleThenSavesAndReturnsTown()
    {
        var vision = new ShuraVision { TreasureTotal = 3, TreasurePopup = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal(3, vision.TreasuresClaimed);
        Assert.Equal(3, vision.Actions.Count(action => action == "确认宝箱奖励"));
        Assert.True(vision.Actions.IndexOf("返回修罗") < vision.Actions.IndexOf("领取修罗宝箱"));
        Assert.True(vision.Actions.LastIndexOf("确认宝箱奖励") < vision.Actions.IndexOf("保存存档"));
        Assert.True(vision.SawSaveSuccess); Assert.Equal("town", vision.State);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    public async Task TreasureConfirmationSurvivesMissingTitleOrAnIgnoredClick(bool missingTitle, bool ignoreFirst, bool delayedButton)
    {
        var vision = new ShuraVision
        {
            TreasureTotal = 1,
            TreasurePopup = true,
            HideTreasureTitle = missingTitle,
            IgnoreFirstTreasureConfirmation = ignoreFirst,
            DelayTreasureButton = delayedButton
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await RunAsync(vision, new(9), token: stop.Token);
        Assert.Equal(ignoreFirst ? 2 : 1, vision.TreasureConfirmClicks);
        Assert.True(vision.SawSaveSuccess);
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task InterruptedTreasureClaimDoesNotSaveOrReportCompletion()
    {
        using var stop = new CancellationTokenSource();
        var vision = new ShuraVision { TreasureTotal = 1, OnTreasureClicked = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(8), token: stop.Token));
        Assert.DoesNotContain("保存存档", vision.Actions);
    }

    [Fact]
    public async Task AlreadyClaimedTreasuresAreNotClickedAgainButTheSaveStillRuns()
    {
        var vision = new ShuraVision { TreasureTotal = 8, TreasuresClaimed = 8 };
        await RunAsync(vision, new(8));
        Assert.DoesNotContain("领取修罗宝箱", vision.Actions);
        Assert.True(vision.SawSaveSuccess); Assert.Equal("town", vision.State);
    }

    [Fact]
    public async Task ClickingSaveWithoutItsSuccessMessageCannotCompleteTheRun()
    {
        using var stop = new CancellationTokenSource();
        var vision = new ShuraVision { SuppressSaveSuccess = true, OnSaveClicked = () => stop.CancelAfter(250) };
        var reports = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(vision, new(8), (stage, _) => reports.Add(stage), stop.Token));
        Assert.Contains("保存存档", vision.Actions); Assert.False(vision.SawSaveSuccess);
        Assert.DoesNotContain(reports, stage => stage.StartsWith("修罗完成：", StringComparison.Ordinal));
    }
    [Fact]
    public async Task TownMenuObservationDoesNotWaitForSlowFullMapOcrBeforeClicking()
    {
        var vision = new ShuraVision { State = "town", SlowTownFullOcr = true };
        await RunAsync(vision, new(8));
        Assert.Equal("town", vision.State); Assert.Empty(vision.EnteredDifficulties);
    }
    [Fact]
    public async Task DifficultyFadeDoesNotRejectAnAvailableEighthButton()
    {
        var vision = new ShuraVision { FadeDifficultyFirstRead = true }; vision.Records[0] = 0;
        await RunAsync(vision, new(8));
        Assert.Equal(8, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal("town", vision.State);
    }
    [Fact]
    public async Task AutomaticShuraResultReturnsToListWithoutOpeningBattleSettingsAgain()
    {
        var vision = new ShuraVision { AutomaticBattleResult = true, IgnoreFirstResultReturn = true }; vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await RunAsync(vision, new(8), token: deadline.Token);
        Assert.Equal(8, Assert.Single(vision.EnteredDifficulties));
        Assert.DoesNotContain("关卡系统", vision.Actions);
        Assert.Contains("返回修罗", vision.Actions); Assert.Equal("town", vision.State);
    }
    [Fact]
    public async Task IgnoredFirstSettingsClickRetriesFromTheObservedBattle()
    {
        var vision = new ShuraVision { HideCrystalReward = true, IgnoreFirstSettingsClick = true }; vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(9), token: deadline.Token);
        Assert.Equal(2, vision.BattleSettingsClicks);
        Assert.Equal(1, vision.Actions.Count(action => action == "退出关卡"));
        Assert.Equal(9, Assert.Single(vision.EnteredDifficulties));
        Assert.Equal("town", vision.State);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACompletedDarkCaveCanOpenSettingsAndFinishExiting(bool darkFromBattleStart)
    {
        var vision = new ShuraVision
        {
            HideCrystalReward = true,
            DarkCaveDuringExit = true,
            DarkCaveDuringBattle = darkFromBattleStart,
        };
        vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(9), token: deadline.Token);
        Assert.Equal(1, vision.BattleSettingsClicks);
        Assert.Equal(1, vision.Actions.Count(action => action == "退出关卡"));
        Assert.Equal("town", vision.State);
    }

    [Fact]
    public void AFlatBlackCaveGapIsNotAnOverlayButALargeOpaquePanelStillIs()
    {
        var bytes = Enumerable.Repeat((byte)80, 950 * 600 * 3).ToArray();
        using var grid = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shura-cave-exit-dark-samples.png"));
        for (var y = 0; y < grid.Height; y++) for (var x = 0; x < grid.Width; x++)
        {
            var color = grid.GetPixel(x, y); var at = ((100 + y * 10) * 950 + 150 + x * 10) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        Assert.True(SkyTopSceneVision.HasBlockingPanel(new(950, 600, bytes)));
        Assert.False(SkyTopSceneVision.HasShuraBlockingPanel(new(950, 600, bytes)));
        for (var y = 100; y < 460; y++) for (var x = 150; x < 800; x++)
            Array.Clear(bytes, (y * 950 + x) * 3, 3);
        Assert.True(SkyTopSceneVision.HasShuraBlockingPanel(new(950, 600, bytes)));
    }
    [Fact]
    public async Task IgnoredSystemTabClickRetriesWithoutTogglingTheSettingsPanel()
    {
        var vision = new ShuraVision { HideCrystalReward = true, BattleSettingsOnOtherTab = true, IgnoreFirstSystemTabClick = true }; vision.Records[0] = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await RunAsync(vision, new(9), token: deadline.Token);
        Assert.Equal(1, vision.BattleSettingsClicks);
        Assert.Equal(2, vision.SystemTabClicks);
        Assert.Equal(1, vision.Actions.Count(action => action == "退出关卡"));
        Assert.Equal("town", vision.State);
    }
    private static Task RunAsync(ShuraVision vision, ShuraFarmOptions options,
        Action<string, ScriptRunState>? stage = null, CancellationToken token = default)
        => WithSessionAsync((executor, session, deadline) => executor.FarmShuraAsync(session, options, stage ?? ((_, _) => { }), deadline), vision, token);

    /// <summary>测试会话只使用临时虚构数据库和目标，不启动游戏进程。</summary>
    private static async Task WithSessionAsync(Func<OfficialScriptExecutor, AutomationGameSession, CancellationToken, Task> action,
        ShuraVision vision, CancellationToken token = default)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-shura-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync(token);
            var profile = await launcher.CreateProfileAsync("虚构修罗账号", token);
            var session = (await launcher.StartAutomationSessionAsync(profile.Id, token))!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await action(new(vision), session, timeout.Token);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    private sealed class FakeRuntime : IAutomationGameRuntime
    {
        public Task<GamePageResolution> ResolveGamePageAsync() => throw new NotSupportedException();
        public Task<IGameSession> StartAsync(GameProfile profile, CancellationToken token = default) => Task.FromResult<IGameSession>(new FakeSession(profile.Id));
        public Task<IGameSession> StartAutomationAsync(GameProfile profile, CancellationToken token = default) => StartAsync(profile, token);
    }

    private sealed class FakeSession(Guid profile) : IAutomationGameSession
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid Id { get; } = Guid.NewGuid();
        public Guid ProfileId => profile;
        public Task Completion => _closed.Task;
        public void Activate() { }
        public Task CloseAsync(CancellationToken token = default) { _closed.TrySetResult(); return Task.CompletedTask; }
        public Task AcquireWindowLockAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task ReleaseWindowLockAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task<SpeedMultiplier> ApplySpeedAsync(SpeedMultiplier speed, CancellationToken token = default) => Task.FromResult(SpeedMultiplier.Original);
        public Task<AutomationWindowTarget> GetTargetAsync(CancellationToken token = default) => Task.FromResult(new AutomationWindowTarget(Id, profile, 1, 2, 3, 950, 600));
    }

    /// <summary>菜单状态转换独立约束坐标与流程；战斗只提供通关证据，不允许走位、拾取或查限额。</summary>
    private sealed class ShuraVision : IScriptVision
    {
        public string State { get; set; } = "list";
        public int[] Records { get; } = Enumerable.Repeat(9, 20).ToArray();
        public int HighestEnabled { get; init; } = 9;
        public int EmptyEightRecordIndex { get; init; } = -1;
        public string EightRecordFixture { get; init; } = "shura-completed-eight-0101.png";
        public int FailuresBeforeSuccess { get; init; }
        public string ReviveDestination { get; init; } = "town";
        public bool FadeBattleAfterRevive { get; init; }
        private int _reviveFadeFrames;
        public bool IgnoreFirstMapEntryClick { get; init; }
        public int MapEntryClicks { get; private set; }
        public bool ReviveAfterFirstBattleFrame { get; init; }
        public bool ShowRewardBanner { get; init; }
        public bool HideCrystalReward { get; init; }
        public bool HideExitArrow { get; init; }
        public bool UseBossHealth { get; init; }
        public bool PersistentBoss { get; init; }
        public bool PendingWaves { get; init; }
        public bool DropWaveTextMidBattle { get; init; }
        public string? ExitArrowCrop { get; init; }
        public bool HideWaveNumbers { get; init; }
        public bool BlockingBattlePanel { get; init; }
        public bool ResultWithoutVictory { get; init; }
        public bool DelayCrystalReward { get; init; }
        public bool ReviveWhenOpeningSettings { get; init; }
        public int BattleSettingsSnapshot { get; private set; }
        private int _battleSnapshots;
        private long _crystalSnapshot;
        public int FirstStageWinningDifficulty { get; init; } = 9;
        public bool AlwaysFailFirstStage { get; init; }
        public bool TimeoutFirstAttempt { get; init; }
        public bool TimeoutEveryDifficulty { get; init; }
        public bool ClockOnlyOnNumericRead { get; init; }
        public bool ShortClockWithWavePrefix { get; init; }
        public bool OneFrameLongClock { get; init; }
        private long _firstClockSnapshot;
        private int _shortClockHudReads;
        public bool SlowTownFullOcr { get; init; }
        public bool FadeDifficultyFirstRead { get; init; }
        public bool AutomaticBattleResult { get; init; }
        public bool IgnoreFirstResultReturn { get; init; }
        public bool IgnoreFirstSettingsClick { get; init; }
        public bool DarkCaveDuringBattle { get; init; }
        public bool DarkCaveDuringExit { get; init; }
        public bool MissingModeClosingBracket { get; init; }
        public bool MissingMenuTitle { get; init; }
        public int NarrowTitleReads { get; private set; }
        public bool BattleSettingsOnOtherTab { get; init; }
        public bool IgnoreFirstSystemTabClick { get; init; }
        public int BattleSettingsClicks { get; private set; }
        public int SystemTabClicks { get; private set; }
        public int TreasureTotal { get; init; }
        public bool TreasurePopup { get; init; }
        public bool HideTreasureTitle { get; init; }
        public bool IgnoreFirstTreasureConfirmation { get; init; }
        public bool DelayTreasureButton { get; init; }
        private int _treasureFrames;
        public int TreasureConfirmClicks { get; private set; }
        public Action? OnTreasureClicked { get; init; }
        public int TreasuresClaimed { get; set; }
        public bool SuppressSaveSuccess { get; init; }
        public Action? OnSaveClicked { get; init; }
        public bool SawSaveSuccess { get; private set; }
        private bool _saveSuccessRead;
        private int _resultReturnClicks;
        private int _difficultyPixelReads;
        public bool AnimateTitle { get; init; }
        public string? CurrentStageName { get; init; }
        public bool HideStageName { get; init; }
        public bool OfficialSidebarOpen { get; set; }
        public string? RightThirdStageName { get; init; }
        public int MissingStageIndex { get; init; } = -1;
        public int FadingStageIndex { get; init; } = -1;
        private long _firstPlanSnapshot;
        public bool InventoryOverList { get; set; }
        public bool OpenSettingsOnFirstBattle { get; init; }
        private bool _battleSettingsOverlay;
        public bool WrongStageTitle { get; init; }
        private int _titleReads;
        public int CancelledRevives { get; private set; }
        private int _firstStageAttempts;
        public HashSet<int> ReadRecords { get; } = [];
        public HashSet<long> RecordSnapshots { get; } = [];
        public int RecordsReadBeforeFirstStage { get; private set; }
        public List<string> Actions { get; } = [];
        public List<string> EnteredStages { get; } = [];
        public List<int> EnteredDifficulties { get; } = [];
        public int AiToggles { get; private set; }
        public bool SupportsBattleAi => true;
        private int _selected;
        private long _snapshot;
        private long _captured;
        private long _bossClockStart;
        private readonly ShuraSceneVision.Stage[] _stages = ShuraSceneVision.LoadStages();
        private readonly ScriptPixels _difficulty = ShuraSceneVisionTests.ReadDifficultyPixels();
        private string StageName(int index) => index == 0 ? CurrentStageName ?? _stages[index].Name
            : index == 12 ? RightThirdStageName ?? _stages[index].Name : _stages[index].Name;
        public Task BeginAsync(CancellationToken token) => Task.CompletedTask;
        public Task EndAsync() => Task.CompletedTask;
        public Task ReleaseTargetAsync(AutomationWindowTarget target) => Task.CompletedTask;
        public Task<ScriptRect?> FindImageAsync(AutomationWindowTarget target, ScriptRect region, byte[] image, CancellationToken token)
            => throw new InvalidOperationException("修罗不应加载掉落模板");
        public Task<ScriptVisionFrame> ReadAsync(AutomationWindowTarget target, ScriptRect region, CancellationToken token,
            long snapshotId = 0, ScriptTextStyle style = ScriptTextStyle.Normal)
        {
            token.ThrowIfCancellationRequested();
            // 取消框先消失，一轮复查仍能读到战斗计时，下一张新快照才是城镇。
            if (State == "revive-fade" && snapshotId == 0 && ++_reviveFadeFrames > 2) State = ReviveDestination;
            if (snapshotId == 0 && State == "battle")
            {
                _battleSnapshots++;
                if (ReviveAfterFirstBattleFrame && _firstStageAttempts == 1 && _battleSnapshots >= 2) State = "revive";
            }
            if (State == "save-success" && snapshotId == 0 && _saveSuccessRead) State = "town-system";
            if (AutomaticBattleResult && State == "battle") { Records[_selected] = EnteredDifficulties.Last(); State = "result"; }
            if (snapshotId == 0) { _snapshot++; _captured = Stopwatch.GetTimestamp(); }
            if (snapshotId == 0 && State == "treasure-popup") _treasureFrames++;
            if (UseBossHealth && State == "battle" && snapshotId == 0)
            {
                // 虚拟截图每两秒一帧，验证生产退关使用截图时间。
                if (_bossClockStart == 0) _bossClockStart = _captured;
                _captured = _bossClockStart + _battleSnapshots * 2 * Stopwatch.Frequency;
            }
            if (State == "battle" && OneFrameLongClock && _firstClockSnapshot == 0) _firstClockSnapshot = _snapshot;
            if (SlowTownFullOcr && State == "town" && region == ShuraSceneVision.Full) _captured -= Stopwatch.Frequency * 6;
            var lines = new List<ScriptText>();
            void Add(string text, int x, int y, int width = 60, int height = 20)
            { if (x >= region.X && x < region.X + region.Width && y >= region.Y && y < region.Y + region.Height) lines.Add(new(text, new(x, y, width, height), 1)); }
            void AddCrystal()
            {
                // 奖励提示只在本次帧显示，下一帧自行收起；同帧补读仍保持一致。
                if (_crystalSnapshot != 0 && _crystalSnapshot != _snapshot) return;
                var count = lines.Count;
                Add("获得修罗水晶×8", 365, 220, 180, 20);
                if (lines.Count > count) _crystalSnapshot = _snapshot;
            }
            if (State is "list" or "difficulty" or "treasure-popup")
            {
                Add("修罗模式", 438, 16);
                Add($"领修罗宝箱{TreasuresClaimed}/{TreasureTotal}", 746, 46, 100, 18);
                if (State == "treasure-popup")
                {
                    if (!HideTreasureTitle) Add("获得修罗宝箱", 380, 200, 180, 20);
                    if (!DelayTreasureButton || _treasureFrames >= 3) Add("确定", 450, 305, 50, 20);
                }
                else if (State == "list") for (var i = 0; i < _stages.Length; i++)
                {
                    if (i == MissingStageIndex) continue;
                    if (region == ShuraSceneVision.Menu && _firstPlanSnapshot == 0) _firstPlanSnapshot = _snapshot;
                    if (i == FadingStageIndex && _snapshot == _firstPlanSnapshot) continue;
                    var label = ShuraSceneVision.NameRegion(_stages[i]);
                    if (!HideStageName || i != 0) Add(StageName(i), label.X + 10, label.Y + 7);
                    var row = ShuraSceneVision.RecordRegion(_stages[i]);
                    if (region == row) { ReadRecords.Add(i); RecordSnapshots.Add(_snapshot); }
                    if (Records[i] >= 0 && i != EmptyEightRecordIndex && !(OfficialSidebarOpen && i >= 12))
                        Add(Records[i] == 0 ? "00:00" : ShuraFarmOptions.Name(Records[i])[2..] + "00:05", row.X + 10, row.Y + 7);
                }
                else
                {
                    if (region == ShuraSceneVision.DifficultyMenu) _titleReads++;
                    if (region == new ScriptRect(380, 110, 250, 34))
                    {
                        if (snapshotId == 0) throw new InvalidOperationException("标题补读必须使用原菜单的同一帧。");
                        NarrowTitleReads++;
                    }
                    if ((!AnimateTitle || _titleReads > 1) && (!MissingMenuTitle || region != ShuraSceneVision.DifficultyMenu))
                        Add((WrongStageTitle ? "杨梅岭" : StageName(_selected))
                            + (MissingModeClosingBracket && region == ShuraSceneVision.DifficultyMenu ? "[冷门" : "[冷门]"),
                            426, AnimateTitle && _titleReads == 2 ? 141 : 122);
                    foreach (var level in Enumerable.Range(1, 9))
                    {
                        var point = ShuraSceneVision.DifficultyPoint(level);
                        var shift = AnimateTitle && _titleReads < 3 ? (3 - _titleReads) * 19 : 0;
                        Add(ShuraFarmOptions.Name(level), point.X - 25, point.Y - 8 + shift);
                    }
                }
            }
            else if (State == "revive")
            {
                Add("是否使用重生石复活主角的生命？", 368, 193, 210, 20); Add("取消", 513, 305, 32, 18); Add("确定", 402, 304, 33, 21);
                if (ReviveAfterFirstBattleFrame) Add("通关抽奖获得", 280, 17);
            }
            else if (State == "revive-fade") Add("5/10 00:30", 830, 12);
            else if (State == "battle")
            {
                if (_selected == 0 && OneFrameLongClock)
                {
                    Add(_snapshot == _firstClockSnapshot ? "52:05" : "11/11 00:05", 830, 7);
                    if (_snapshot != _firstClockSnapshot) Add("通关抽奖获得", 280, 17);
                }
                else if (_selected == 0 && ShortClockWithWavePrefix)
                {
                    if (region == new ScriptRect(800, 0, 150, 75)) _shortClockHudReads++;
                    if (style == ScriptTextStyle.QuotaCounter) Add(region.Width < 100 ? "600:05" : "6/600:05", 848, 7);
                    else Add(_shortClockHudReads < 2 ? "6/6" : "6/6 00:05", 830, 12);
                    if (_shortClockHudReads >= 2) Add("通关抽奖获得", 280, 17);
                }
                else if (_selected == 0 && (TimeoutEveryDifficulty || TimeoutFirstAttempt && EnteredDifficulties.LastOrDefault(8) == 8))
                { if (!ClockOnlyOnNumericRead || style == ScriptTextStyle.QuotaCounter) Add("52:05", 848, 7); }
                else
                {
                    // 首帧读到未完波次，随后只剩计时；血条用例延长波次漏读以跨过2秒补判。
                    if (DropWaveTextMidBattle && _battleSnapshots < (UseBossHealth ? 6 : 4))
                        Add(_battleSnapshots == 1 ? "4/11 00:11" : "00:12", 830, 12);
                    else
                    {
                        Add(PendingWaves ? "3/10 00:12" : HideWaveNumbers ? "00:05" : "11/11 00:05", 830, 12);
                        if (ShowRewardBanner) Add("通关抽奖获得", 280, 17);
                    }
                }
                if (!HideCrystalReward && !(DelayCrystalReward && _battleSnapshots == 1) && !(ReviveAfterFirstBattleFrame && _firstStageAttempts == 1)
                    && !(_selected == 0 && (TimeoutEveryDifficulty || TimeoutFirstAttempt && EnteredDifficulties.LastOrDefault(8) == 8))
                    && !(_selected == 0 && (OneFrameLongClock && _snapshot == _firstClockSnapshot || ShortClockWithWavePrefix && _shortClockHudReads < 2)))
                    AddCrystal();
            }
            else if (State == "battle-settings") { Add("系统", 455, 38); Add("系统", 260, 80); Add("显示", 365, 80); }
            else if (State == "battle-system") { Add("退出关卡", 400, 340, 120, 25); Add("重玩关卡", 400, 295); }
            else if (State == "battle-confirm") Add("是否退出关卡", 300, 180, 200, 30);
            else if (State == "result")
            {
                if (!ResultWithoutVictory) { Add("胜利", 457, 57); Add("综合评分：5星", 427, 176); }
                Add("返回修罗", 365, 445, 80, 25);
                if (!HideCrystalReward) AddCrystal();
            }
            else if (State == "town") Add("助理", 100, 45, 50, 24);
            else if (State == "town-map")
            {
                // 城镇地图上的实际入口还在，单独模拟助理文字漏读。
                Add("修罗地图", 202, 55, 49, 16);
            }
            else if (State == "ordinary-defeat")
            {
                Add("失败", 451, 49);
                Add("综合评分：0星", 430, 176, 120);
            }
            else if (State == "town-system") { Add("退出存档", 400, 300, 100, 25); Add("保存存档", 420, 225, 100, 25); }
            else if (State == "save-success")
            {
                Add("系统", 455, 38, 40, 20); Add("保存存档", 420, 225, 100, 25);
                Add("存档成功！", 438, 229, 80, 18); _saveSuccessRead = true; SawSaveSuccess = true;
            }
            else if (State == "save-confirm") { Add("是否退出存档", 300, 180, 200, 30); Add("确定", 380, 300, 60, 30); }
            else if (State == "home") Add("读取存档", 400, 550, 100, 25);
            if (OfficialSidebarOpen) Add("日常操作复制23/23", 790, 169, 115);
            if (InventoryOverList)
            {
                Add("背包", 711, 26); Add("武器", 550, 61); Add("装备", 640, 61); Add("基因体", 735, 61);
            }
            if (_battleSettingsOverlay)
            {
                Add("系统", 455, 38); Add("系统", 260, 80); Add("显示", 365, 80); Add("重玩关卡", 400, 295);
            }
            return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
        }
        public Task<ScriptPixels> PixelsAsync(AutomationWindowTarget target, ScriptRect region, long snapshotId, CancellationToken token)
        {
            if (State == "difficulty" && AnimateTitle && _titleReads < 3)
                throw new InvalidOperationException("标题仍在开页动画中，不能提前判断固定位置按钮。");
            var bytes = State == "difficulty" ? (byte[])_difficulty.Bgr.Clone() : new byte[950 * 600 * 3];
            void Paint(int x, int y, int w, int h, byte b, byte g, byte r)
            { for (var yy = y; yy < y + h; yy++) for (var xx = x; xx < x + w; xx++) { var at = (yy * 950 + xx) * 3; bytes[at] = b; bytes[at + 1] = g; bytes[at + 2] = r; } }
            if (State == "list" && FadingStageIndex >= 0)
            {
                var row = _stages[FadingStageIndex];
                // 只留下右侧三角入口，首帧的关卡名、类型和周记录暂不可读。
                for (var x = 0; x < 8; x++)
                    Paint(row.X - 4 + x, row.Y - 5 + x / 2, 1, 11 - x, 178, 174, 172);
            }
            if (State == "difficulty") foreach (var level in Enumerable.Range(HighestEnabled + 1, 9 - HighestEnabled))
            { var point = ShuraSceneVision.DifficultyPoint(level); Paint(point.X - 85, point.Y - 22, 170, 44, 40, 60, 80); }
            if (State == "battle")
            {
                Array.Fill(bytes, (byte)80);
                Paint(60, 10, 130, 10, 0, 150, 255);
                if (AiToggles > 0) Paint(7, 7, 15, 15, 0, 255, 0);
                if (PersistentBoss || UseBossHealth && _battleSnapshots <= 2)
                {
                    var sample = BossHealthCompletionTests.ReadBar("gold");
                    for (var y = 24; y < 46; y++)
                        Array.Copy(sample.Bgr, (y * 950 + 310) * 3, bytes, (y * 950 + 310) * 3, 332 * 3);
                }
                if (BlockingBattlePanel) Paint(150, 100, 650, 360, 0, 0, 0);
                var clockPending = _selected == 0 && (TimeoutEveryDifficulty || TimeoutFirstAttempt && EnteredDifficulties.LastOrDefault(8) == 8
                    || OneFrameLongClock && _snapshot == _firstClockSnapshot || ShortClockWithWavePrefix && _shortClockHudReads < 2);
                if (!HideExitArrow && !clockPending && !(DelayCrystalReward && _battleSnapshots == 1))
                {
                    if (ExitArrowCrop is { } crop)
                    {
                        // 用通关现场的局部画面保留箭头的坐标、轮廓和遮挡。
                        var (file, left, top) = crop == "wide" ? ("shura-wide-exit.png", 707, 324) : ($"shura-edge-exit-{crop}.png", 44, 55);
                        using var image = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
                        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
                        {
                            var color = image.GetPixel(x, y);
                            Paint(left + x, top + y, 1, 1, color.B, color.G, color.R);
                        }
                        if (crop == "002")
                        {
                            // 只保留暗场景判定读取的像素，回放旧规则误判遮挡的现场帧。
                            using var grid = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shura-cave-dark-samples.png"));
                            for (var y = 0; y < grid.Height; y++) for (var x = 0; x < grid.Width; x++)
                            {
                                var color = grid.GetPixel(x, y);
                                Paint(150 + x * 10, 100 + y * 10, 1, 1, color.B, color.G, color.R);
                            }
                        }
                    }
                    else
                    {
                        // 合成出口保留浅色描边，以生产规则验证标准场景内箭头。
                        var arrowX = DarkCaveDuringBattle || DarkCaveDuringExit ? 810 : 550;
                        Paint(arrowX - 2, 250, 1, 40, 160, 200, 220);
                        for (var row = 0; row < 40; row++) Paint(arrowX, 250 + row, 40 - Math.Abs(row - 20), 1, 0, 180, 230);
                    }
                }
                if (DarkCaveDuringBattle || DarkCaveDuringExit && _battleSnapshots >= 3)
                {
                    // 只回放现场遮挡算法读取的匿名采样像素，不携带人物、背包或账号画面。
                    using var grid = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "shura-cave-exit-dark-samples.png"));
                    for (var y = 0; y < grid.Height; y++) for (var x = 0; x < grid.Width; x++)
                    {
                        var color = grid.GetPixel(x, y);
                        Paint(150 + x * 10, 100 + y * 10, 1, 1, color.B, color.G, color.R);
                    }
                }
            }
            if (State == "difficulty" && FadeDifficultyFirstRead && ++_difficultyPixelReads == 1) Array.Clear(bytes);
            if (_battleSettingsOverlay) Array.Clear(bytes);
            if (State == "list" && EmptyEightRecordIndex >= 0)
            {
                // 真实匿名八档裁剪覆盖用时漏字及图案偏移；OCR漏掉难度时仍须完成本轮计划。
                using var image = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", EightRecordFixture));
                var row = ShuraSceneVision.RecordRegion(_stages[EmptyEightRecordIndex]);
                for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
                {
                    var color = image.GetPixel(x, y); var at = ((row.Y + y) * 950 + row.X + x) * 3;
                    bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
                }
            }
            return Task.FromResult(new ScriptPixels(950, 600, bytes));
        }
        public Task ToggleBattleAiAsync(AutomationWindowTarget target, CancellationToken token) { AiToggles++; return Task.CompletedTask; }
        public Task ClickAsync(AutomationWindowTarget target, int x, int y, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (InventoryOverList && (x, y) == (880, 32))
            { Actions.Add("关闭背包"); InventoryOverList = false; }
            else if (_battleSettingsOverlay && (x, y) == (825, 44))
            { Actions.Add("关闭意外战斗设置"); _battleSettingsOverlay = false; }
            else if (OfficialSidebarOpen && (x, y) == (937, 178))
            { Actions.Add("收起官方侧栏"); OfficialSidebarOpen = false; }
            else if (State == "list" && (x, y) == (790, 55))
            { Actions.Add("领取修罗宝箱"); TreasuresClaimed++; if (TreasurePopup) State = "treasure-popup"; OnTreasureClicked?.Invoke(); }
            else if (State == "treasure-popup" && (x, y) == (475, 315))
            {
                TreasureConfirmClicks++;
                if (!IgnoreFirstTreasureConfirmation || TreasureConfirmClicks > 1)
                { Actions.Add("确认宝箱奖励"); State = "list"; }
            }
            else if (State == "list" && (x, y) == (872, 27)) { Actions.Add("关闭列表"); State = "town"; }
            else if (State == "list" && Array.FindIndex(_stages, stage => stage.X == x && stage.Y == y) is var index && index >= 0)
            { if (EnteredStages.Count == 0) RecordsReadBeforeFirstStage = ReadRecords.Count; _selected = index; EnteredStages.Add(_stages[index].Name); State = "difficulty"; }
            else if (State == "difficulty" && (x, y) == (680, 126)) { Actions.Add("关闭难度"); State = "list"; }
            else if (State == "difficulty" && Enumerable.Range(1, HighestEnabled).FirstOrDefault(level => ShuraSceneVision.DifficultyPoint(level) == (x, y)) is var level && level > 0)
            {
                EnteredDifficulties.Add(level);
                _crystalSnapshot = 0;
                if (_selected == 0) _firstStageAttempts++;
                State = _selected == 0 && (AlwaysFailFirstStage || level > FirstStageWinningDifficulty || _firstStageAttempts <= FailuresBeforeSuccess) ? "revive" : "battle";
                _battleSettingsOverlay = OpenSettingsOnFirstBattle && State == "battle" && EnteredDifficulties.Count == 1;
            }
            else if (State == "revive" && (x, y) == (530, 315))
            {
                CancelledRevives++;
                _reviveFadeFrames = 0;
                State = FadeBattleAfterRevive ? "revive-fade" : ReviveDestination;
            }
            else if (State == "ordinary-defeat" && (x, y) == (691, 60)) { Actions.Add("关闭普通评价"); State = "town-map"; }
            else if (State == "battle" && (x, y) == (29, 574))
            {
                Actions.Add("关卡系统");
                BattleSettingsSnapshot = _battleSnapshots;
                BattleSettingsClicks++;
                // 发送有回执但界面仍在战场，模拟通关过渡期间首击未生效。
                if (!IgnoreFirstSettingsClick || BattleSettingsClicks > 1)
                    State = ReviveWhenOpeningSettings && _selected == 0 && _firstStageAttempts == 1 ? "revive"
                        : BattleSettingsOnOtherTab ? "battle-settings" : "battle-system";
            }
            else if (State == "battle-settings" && (x, y) == (280, 80))
            {
                SystemTabClicks++;
                if (!IgnoreFirstSystemTabClick || SystemTabClicks > 1) State = "battle-system";
            }
            else if (State == "battle-system" && (x, y) == (470, 356)) { Actions.Add("退出关卡"); State = "battle-confirm"; }
            else if (State == "battle-confirm" && (x, y) == (420, 315))
            { if (_selected != 0 || !TimeoutEveryDifficulty && (!TimeoutFirstAttempt || EnteredDifficulties.LastOrDefault(8) < 8)) Records[_selected] = EnteredDifficulties.LastOrDefault(9); State = "result"; }
            else if (State == "result" && (x, y) == (405, 456))
            {
                // 淡入期按钮已可读，但首次点击尚未生效；必须观察当前结算页后再重试。
                if (!IgnoreFirstResultReturn || ++_resultReturnClicks > 1) { Actions.Add("返回修罗"); State = "list"; }
            }
            else if (State == "town" && (x, y) == (226, 45)) State = "list";
            else if (State == "town-map" && (x, y) == (226, 45))
            {
                MapEntryClicks++;
                if (!IgnoreFirstMapEntryClick || MapEntryClicks > 1) State = "list";
            }
            else if (State == "town" && (x, y) == (742, 565)) { Actions.Add("城镇系统"); State = "town-system"; }
            else if (State == "town-system" && (x, y) == (470, 237))
            { Actions.Add("保存存档"); State = SuppressSaveSuccess ? "save-pending" : "save-success"; OnSaveClicked?.Invoke(); }
            else if (State == "town-system" && (x, y) == (825, 44)) { Actions.Add("关闭系统"); State = "town"; }
            else if (State == "town-system" && (x, y) == (450, 312)) State = "save-confirm";
            else if (State == "save-confirm" && (x, y) == (410, 315)) State = "home";
            else throw new InvalidOperationException($"不应在{State}点击{x},{y}");
            return Task.CompletedTask;
        }
    }
}
