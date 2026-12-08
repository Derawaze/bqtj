namespace BqtjLauncher.Application.Tests;

/// <summary>真实共用调度边界：中断保留当前拾取状态，成功或超时进入新轮次才清理。</summary>
public sealed class MaterialPickupCheckpointTests
{
    [Fact]
    public async Task InterruptedPickupIsRetainedUntilTheSameRoundCompletes()
    {
        var progress = new DailyMaterialFarmProgress();
        var options = new DailyMaterialFarmOptions("苍木道", "地狱三", 1) { Progress = progress };
        var first = new Battle(progress, stop: true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => new DailyMaterialFarming(first).RunAsync(options, _ => { }, default));
        Assert.Same(first.Marker, progress.Pickup);
        Assert.Equal(0, progress.Completed);
        Assert.Equal(DailyMaterialFarmPhase.Battle, progress.Phase);

        var resumed = new Battle(progress);
        Assert.Equal(1, await new DailyMaterialFarming(resumed).RunAsync(options, _ => { }, default));
        Assert.Same(first.Marker, resumed.SeenOnResume);
        Assert.Null(progress.Pickup);
        Assert.Equal(DailyMaterialFarmPhase.Complete, progress.Phase);
    }

    [Fact]
    public async Task TimedOutBattleClearsItsPickupBeforeExitAndReentry()
    {
        var progress = new DailyMaterialFarmProgress();
        var battle = new Battle(progress, timeout: true);
        var options = new DailyMaterialFarmOptions("苍木道", "地狱三", 1) { Progress = progress };
        Assert.Equal(1, await new DailyMaterialFarming(battle).RunAsync(options, _ => { }, default));
        Assert.Equal(2, battle.Entries);
        Assert.All(battle.SeenOnExit, state => Assert.Null(state));
        Assert.Null(progress.Pickup);
    }

    private sealed class Pickup : IMaterialPickupProgress { }

    private sealed class Battle(DailyMaterialFarmProgress progress, bool stop = false, bool timeout = false) : IDailyMaterialBattle
    {
        internal Pickup Marker { get; } = new();
        internal IMaterialPickupProgress? SeenOnResume;
        internal List<IMaterialPickupProgress?> SeenOnExit { get; } = [];
        internal int Entries;
        private int _fights;
        public Task EnterAsync(string map, string difficulty, CancellationToken token) { Entries++; return Task.CompletedTask; }
        public Task ResumeAsync(string map, string difficulty, bool previousRoundCompleted, CancellationToken token)
        { SeenOnResume = progress.Pickup; return Task.CompletedTask; }
        public Task<DailyMaterialRoundResult> FightAndCollectAsync(bool checkQuotaWhenEmpty, CancellationToken token)
        {
            progress.Pickup ??= Marker;
            if (++_fights == 1 && stop) throw new OperationCanceledException();
            return Task.FromResult(_fights == 1 && timeout ? DailyMaterialRoundResult.TimedOut : DailyMaterialRoundResult.Collected);
        }
        public Task ReplayAsync(CancellationToken token) => Task.CompletedTask;
        public Task ExitAsync(CancellationToken token) { SeenOnExit.Add(progress.Pickup); return Task.CompletedTask; }
    }
}
