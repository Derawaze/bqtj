using System.IO;
using BqtjLauncher.Domain;

namespace BqtjLauncher.Application.Tests;

/// <summary>受控战斗夹具覆盖刷取策略；不把定时等待当作真实战斗或拾取验证。</summary>
public sealed class DailyMaterialFarmingTests
{
    private static readonly int[] QuotaChecks = [10, 11, 12];

    [Theory]
    [InlineData("天空顶")]
    [InlineData("苍木道")]
    public void ShenNanReplacesTheOldNameInBothMenusAndStillParsesSavedScripts(string map)
    {
        var choices = DailyMaterialFarmOptions.DifficultiesFor(map);
        Assert.Equal("神难", choices[4]);
        Assert.DoesNotContain("冲刺", choices);
        var old = DailyMaterialFarmOptions.Parse(map, "冲刺", "刷满");
        Assert.Equal(DailyMaterialFarmOptions.Parse(map, "神难", "刷满"), old);
        Assert.Equal("神难", old.Difficulty);
    }

    [Fact]
    public async Task SkyTopPartsKeepsReplayingPastTheDailyQuotaAndRetainsProgressOnStop()
    {
        using var stop = new CancellationTokenSource();
        var progress = new DailyMaterialFarmProgress();
        var options = DailyMaterialFarmOptions.Parse("天空顶", "地狱四", "-1") with { Progress = progress };
        var battle = new Battle();
        battle.OnCollected = () => { if (battle.Collected == 12) stop.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(battle)
            .RunAsync(options, _ => { }, stop.Token));

        Assert.True(options.FarmsParts);
        Assert.Equal("-1", options.TargetArgument);
        Assert.Equal(12, progress.Completed);
        Assert.Equal(DailyMaterialFarmPhase.Replay, progress.Phase);
        Assert.Equal(11, battle.Replays);
        Assert.Equal(0, battle.Exits);
        Assert.Null(progress.NextQuotaCheck);
        Assert.Empty(battle.CheckedAfter);
        Assert.Throws<InvalidDataException>(() => DailyMaterialFarmOptions.Parse("苍木道", "地狱三", "-1"));
    }

    [Fact]
    public async Task InterruptedCangMuEntryStillChecksAfterTheFirstPickup()
    {
        using var stop = new CancellationTokenSource();
        var progress = new DailyMaterialFarmProgress { NextQuotaCheck = 4 };
        var options = new DailyMaterialFarmOptions("苍木道", "炼狱", null) { Progress = progress };
        var first = new Battle { OnEnter = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(first).RunAsync(options, _ => { }, stop.Token));
        Assert.Equal(DailyMaterialFarmPhase.Battle, progress.Phase);
        Assert.Equal(0, progress.Completed);
        var resumed = new Battle(); resumed.Results.Enqueue(DailyMaterialRoundResult.QuotaFull);
        Assert.Equal(1, await new DailyMaterialFarming(resumed).RunAsync(options, _ => { }, default));
        Assert.Equal([1], resumed.CheckedAfter);
    }

    [Fact]
    public async Task StopAfterThreeCompletedRoundsContinuesOnlyTheRemainingTwo()
    {
        var progress = new DailyMaterialFarmProgress();
        var options = new DailyMaterialFarmOptions("天空顶", "地狱四", 5) { Progress = progress };
        using var stop = new CancellationTokenSource();
        var first = new Battle(); first.OnCollected = () => { if (first.Collected == 3) stop.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(first).RunAsync(options, _ => { }, stop.Token));
        Assert.Equal(3, progress.Completed);
        var remaining = new Battle();
        Assert.Equal(5, await new DailyMaterialFarming(remaining).RunAsync(options, _ => { }, default));
        Assert.Equal(2, remaining.Collected); Assert.Equal(1, remaining.Resumes);
        Assert.DoesNotContain(remaining.Actions, action => action.StartsWith("enter:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedPickupResumesCurrentRoundWithoutCountingItTwice()
    {
        var options = new DailyMaterialFarmOptions("天空顶", "地狱四", 2) { Progress = new() };
        var battle = new Battle(); battle.OnCollected = () => battle.FailPickup = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal(1, options.Progress.Completed);
        battle.FailPickup = false; battle.OnCollected = null;
        Assert.Equal(2, await new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal(2, battle.Collected); Assert.Equal(1, battle.Resumes);
        Assert.Single(battle.Actions, action => action.StartsWith("enter:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExitFailureRetriesOnlyCleanupAfterTargetWasMet()
    {
        var options = new DailyMaterialFarmOptions("天空顶", "地狱四", 1) { Progress = new() };
        var battle = new Battle { FailExitOnce = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal(DailyMaterialFarmPhase.Exit, options.Progress.Phase);
        Assert.Equal(1, await new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal(1, battle.Collected); Assert.Equal(2, battle.Exits); Assert.Equal(0, battle.Resumes);
    }

    [Fact]
    public async Task StopAtRoundNineDoesNotDelayQuotaCheckToAnotherTenRounds()
    {
        var options = new DailyMaterialFarmOptions("天空顶", "地狱四", null) { Progress = new() };
        using var stop = new CancellationTokenSource();
        var first = new Battle(); first.OnCollected = () => { if (first.Collected == 9) stop.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(first).RunAsync(options, _ => { }, stop.Token));
        var last = new Battle(); last.Results.Enqueue(DailyMaterialRoundResult.QuotaFull);
        Assert.Equal(10, await new DailyMaterialFarming(last).RunAsync(options, _ => { }, default));
        Assert.Equal([1], last.CheckedAfter); Assert.Equal(1, last.Collected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeEmptyScreensCannotReplaceConfirmedQuotas(bool president)
    {
        var battle = new Battle();
        battle.Results.Enqueue(DailyMaterialRoundResult.UnconfirmedEmpty);
        battle.Results.Enqueue(DailyMaterialRoundResult.UnconfirmedEmpty);
        battle.Results.Enqueue(DailyMaterialRoundResult.UnconfirmedEmpty);
        battle.Results.Enqueue(DailyMaterialRoundResult.QuotaFull);
        var stages = new List<string>();
        var count = await new DailyMaterialFarming(battle).RunAsync(new("天空顶", "地狱四", null, president), stages.Add, default);
        Assert.Equal(13, count); Assert.Equal(12, battle.Replays);
        Assert.DoesNotContain(stages, stage => stage.Contains("保底", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConsecutiveHiddenDropsWithUnreadableQuotasKeepTheBattleUntilStopped()
    {
        using var stop = new CancellationTokenSource();
        var battle = new Battle();
        for (var index = 0; index < 9; index++) battle.Results.Enqueue(DailyMaterialRoundResult.UnconfirmedEmpty);
        battle.OnCollected = () => { if (battle.Collected == 18) stop.Cancel(); };
        var stages = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(battle)
            .RunAsync(new("天空顶", "地狱四", null), stages.Add, stop.Token));
        Assert.Equal(18, battle.Collected); Assert.Equal(0, battle.Exits);
        Assert.DoesNotContain(stages, text => text.Contains("保底", StringComparison.Ordinal));
        Assert.DoesNotContain(stages, text => text.Contains("均已刷满", StringComparison.Ordinal));
    }
    [Fact]
    public async Task SeeingMaterialsAfterRoundTenDoesNotOpenTheQuotaPanel()
    {
        using var stop = new CancellationTokenSource();
        var battle = new Battle { InitialMaterials = true };
        battle.OnCollected = () => { if (battle.Collected == 12) stop.Cancel(); };
        battle.Quotas.Enqueue(new(new(10, 10, true), new(5, 5, true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyMaterialFarming(battle)
            .RunAsync(new("天空顶", "地狱四", null), _ => { }, stop.Token));
        Assert.Empty(battle.CheckedAfter);
    }
    [Fact]
    public async Task StartsQuotaChecksFromTheTenthRoundAndNeedsBothLimits()
    {
        var battle = new Battle();
        battle.Quotas.Enqueue(new(new(10, 10, true), new(4, 5, false)));
        battle.Quotas.Enqueue(new(new(9, 10, false), new(5, 5, true)));
        battle.Quotas.Enqueue(new(new(10, 10, true), new(5, 5, true)));
        var count = await new DailyMaterialFarming(battle).RunAsync(DailyMaterialFarmOptions.Parse("天空顶", "地狱四", "刷满"), _ => { }, default);
        Assert.Equal(12, count);
        Assert.Equal(QuotaChecks, battle.CheckedAfter);
        Assert.Equal(11, battle.Replays); Assert.Equal(1, battle.Exits);
        Assert.Equal("enter:天空顶:地狱四", battle.Actions[0]); Assert.Equal("exit", battle.Actions[^1]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(10)]
    public async Task CountModeRunsExactlyRequestedNumberWithoutQuotaDependency(int runs)
    {
        var battle = new Battle();
        var count = await new DailyMaterialFarming(battle).RunAsync(new("天空顶", "地狱四", runs), _ => { }, default);
        Assert.Equal(runs, count); Assert.Equal(runs - 1, battle.Replays);
        Assert.Empty(battle.CheckedAfter); Assert.Equal(1, battle.Exits);
    }

    [Fact]
    public async Task TimedOutBattlesReenterTheSameMapAndDifficultyWithoutAdvancingCompletedRuns()
    {
        var battle = new Battle { TimeoutsRemaining = 2 };
        var stages = new List<string>();
        var completed = await new DailyMaterialFarming(battle).RunAsync(new("天空顶", "地狱三", 1), stages.Add, default);
        Assert.Equal(1, completed); Assert.Equal(1, battle.Collected); Assert.Equal(0, battle.Replays);
        Assert.Equal(3, battle.Exits);
        Assert.Equal(3, battle.Actions.Count(action => action == "enter:天空顶:地狱三"));
        Assert.Equal(2, stages.Count(stage => stage.Contains("超过30分钟", StringComparison.Ordinal)));
        Assert.Empty(battle.CheckedAfter);
    }

    [Fact]
    public async Task StopAfterBattleNeverReplaysOrExitsTheRetainedGame()
    {
        using var stop = new CancellationTokenSource();
        var battle = new Battle { OnCollected = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DailyMaterialFarming(battle).RunAsync(new("天空顶", "地狱四", null), _ => { }, stop.Token));
        Assert.Equal(0, battle.Replays); Assert.Equal(0, battle.Exits);
    }

    [Fact]
    public async Task FailureToConfirmPickupDoesNotReplayAndLoseTheDrop()
    {
        var battle = new Battle { FailPickup = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DailyMaterialFarming(battle).RunAsync(new("天空顶", "地狱四", 1), _ => { }, default));
        Assert.Equal(0, battle.Replays); Assert.Equal(0, battle.Exits); Assert.Empty(battle.CheckedAfter);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1次")]
    [InlineData("9999999999999")]
    [InlineData("八次")]
    public void InvalidTargetCannotStart(string target)
        => Assert.Throws<InvalidDataException>(() => DailyMaterialFarmOptions.Parse("天空顶", "地狱四", target));

    private sealed class Battle : IDailyMaterialBattle
    {
        public List<string> Actions { get; } = [];
        public List<int> CheckedAfter { get; } = [];
        public Queue<DailyMaterialQuota> Quotas { get; } = new();
        public Queue<DailyMaterialRoundResult> Results { get; } = new();
        public int Collected, Replays, Exits;
        public int TimeoutsRemaining;
        public bool FailPickup;
        public bool InitialMaterials;
        public Action? OnCollected;
        public Action? OnEnter;
        public int Resumes;
        public bool FailExitOnce;
        public Task ResumeAsync(string map, string difficulty, bool previousRoundCompleted, CancellationToken token)
        { Resumes++; return previousRoundCompleted ? ReplayAsync(token) : Task.CompletedTask; }
        public Task EnterAsync(string map, string difficulty, CancellationToken token)
        { Actions.Add("enter:" + map + ":" + difficulty); OnEnter?.Invoke(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public Task<DailyMaterialRoundResult> FightAndCollectAsync(bool checkQuotaWhenEmpty, CancellationToken token)
        {
            if (FailPickup) throw new InvalidOperationException("虚构：未确认拾取");
            if (TimeoutsRemaining-- > 0) return Task.FromResult(DailyMaterialRoundResult.TimedOut);
            Collected++; Actions.Add("collect"); OnCollected?.Invoke();
            if (!checkQuotaWhenEmpty || InitialMaterials) return Task.FromResult(DailyMaterialRoundResult.Collected);
            CheckedAfter.Add(Collected);
            return Task.FromResult(Results.Count > 0 ? Results.Dequeue() : Quotas.Count > 0 && Quotas.Dequeue().IsFull
                ? DailyMaterialRoundResult.QuotaFull : DailyMaterialRoundResult.Collected);
        }
        public Task ReplayAsync(CancellationToken token) { Replays++; Actions.Add("replay"); return Task.CompletedTask; }
        public Task ExitAsync(CancellationToken token)
        { Exits++; if (FailExitOnce) { FailExitOnce = false; throw new InvalidOperationException("虚构：退出未确认"); } Actions.Add("exit"); return Task.CompletedTask; }
    }
}
