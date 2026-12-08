namespace BqtjLauncher.Application;

/// <summary>刷关参数。空次数为刷满，正数为指定轮数，天空顶 -1 为持续刷零件。</summary>
public sealed record DailyMaterialFarmOptions(string Map, string Difficulty, int? Runs, bool HasPresident = false)
{
    /// <summary>旧方案仍可使用旧称，显示、选档和限额都以游戏当前名称为准。</summary>
    public string Difficulty { get; init; } = NormalizeDifficulty(Difficulty);
    /// <summary>所属方案已应用的倍率，供飞行短按换算真实输入时长。</summary>
    public decimal Speed { get; init; } = 2m;
    /// <summary>本轮语句检查点，由调度器持有；停止和异常重建执行器时继续复用。</summary>
    public DailyMaterialFarmProgress? Progress { get; init; }
    public const string DefaultDifficulty = "地狱四";
    public const int ContinuousParts = -1;
    public bool FarmsParts => Runs == ContinuousParts;
    public bool FarmsToQuota => Runs is null;
    public string TargetArgument => FarmsParts ? "-1" : Runs is { } count ? $"{count}次" : "刷满";
    public string TargetLabel => FarmsParts ? "持续刷零件" : TargetArgument;
    public bool CountsPickedMaterials => Map == "苍木道";
    public string City => CountsPickedMaterials ? "绿岛" : "寒光市";
    private static readonly string[] SkyTopDifficulties = ["简单", "普通", "困难", "超难", "神难", "炼狱", "地狱", "地狱二", "地狱三", DefaultDifficulty];
    private static readonly string[] GreenIslandDifficulties = SkyTopDifficulties[..^1];

    /// <summary>两个脚本表单和语句校验都使用同一组难度选项，按从低到高排列。</summary>
    public static IReadOnlyList<string> DifficultiesFor(string map)
        => Array.AsReadOnly(map == "苍木道" ? GreenIslandDifficulties : SkyTopDifficulties);

    private static string NormalizeDifficulty(string difficulty) => difficulty == "冲刺" ? "神难" : difficulty;

    /// <summary>苍木道选中难度的每日拾取上限，用于核对读数。</summary>
    public int? DailyPickupLimit => CountsPickedMaterials ? Array.IndexOf(GreenIslandDifficulties, Difficulty) + 2 : null;

    public static DailyMaterialFarmOptions Parse(string map, string difficulty, string target)
    {
        if (map is not ("天空顶" or "苍木道")) throw new InvalidDataException("当前刷材料支持天空顶和苍木道。");
        // 难度名称由游戏适配器映射固定按钮位置，未登记的名称在任何游戏操作前拒绝。
        difficulty = NormalizeDifficulty(difficulty);
        if (!DifficultiesFor(map).Contains(difficulty))
            throw new InvalidDataException($"{map}难度为简单至{DifficultiesFor(map)[^1]}。");
        if (target == "-1" && map == "天空顶") return new(map, difficulty, ContinuousParts);
        int? runs = null;
        if (target != "刷满")
        {
            var value = target.EndsWith('次') ? target[..^1] : target;
            if (!int.TryParse(value, out var count) || count <= 0)
                throw new InvalidDataException(map == "天空顶" ? "刷取目标为刷满、正整数次数或 -1（持续刷零件）。" : "刷取目标为刷满或正整数次数，例如8次。");
            runs = count;
        }
        return new(map, difficulty, runs);
    }
}

/// <summary>区分已确认上限与无法读取的空屏；空屏可能是遮挡，不能据此结束刷满。</summary>
public enum DailyMaterialRoundResult { Collected, QuotaFull, UnconfirmedEmpty, TimedOut }

/// <summary>一条材料语句的内存进度；与账号、语句索引隔离，不把预期掉落数当成实际拾取量。</summary>
public sealed class DailyMaterialFarmProgress
{
    public int Completed { get; set; }
    /// <summary>天空顶开始查限额的轮次；苍木道从第一轮起每轮查询。</summary>
    public int? NextQuotaCheck { get; set; }
    public DailyMaterialFarmPhase Phase { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? PreparedSessionId { get; set; }
    /// <summary>重玩确认已交给视觉组件，下一步等新战场；停止和回执不明时仍保留。</summary>
    public bool ReplayConfirmationSent { get; set; }
    /// <summary>本轮已确认通关，恢复拾取或重玩时可以沿用，直到进入下一轮。</summary>
    public bool RoundClearConfirmed { get; set; }
    /// <summary>关卡适配器自己的拾取检查点；共用调度器只负责在新轮次或换窗口时清除。</summary>
    public IMaterialPickupProgress? Pickup { get; set; }
}

/// <summary>拾取检查点的类型边界；具体地图保存路线与预算，共用调度器不解释这些细节。</summary>
public interface IMaterialPickupProgress { }

public enum DailyMaterialFarmPhase { Entry, Battle, Replay, Exit, Complete }

/// <summary>游戏适配边界：战斗方法在本轮完成并确认掉落后返回成功，超时另报TimedOut，不计完成轮次。</summary>
public interface IDailyMaterialBattle
{
    Task EnterAsync(string map, string difficulty, CancellationToken token);
    /// <summary>恢复现有战场；上一轮已计数时先确认是否需要重玩，不能再计旧轮。</summary>
    Task ResumeAsync(string map, string difficulty, bool previousRoundCompleted, CancellationToken token)
        => previousRoundCompleted ? ReplayAsync(token) : EnterAsync(map, difficulty, token);
    /// <summary>允许查询后按关卡策略检查；天空顶首屏无材料时查，苍木道拾取后查，读数失败都不能当已满。</summary>
    Task<DailyMaterialRoundResult> FightAndCollectAsync(bool checkQuotaWhenEmpty, CancellationToken token);
    Task ReplayAsync(CancellationToken token);
    Task ExitAsync(CancellationToken token);
}

/// <summary>共用刷取调度；关卡适配器报告当轮结果，统一处理查询时机、重玩和退出。</summary>
public sealed class DailyMaterialFarming(IDailyMaterialBattle battle)
{
    // 按当前难度的实际限额读取结束，不按掉落数量或连续空屏估算已满。
    public const int FirstQuotaCheckRound = 10;

    public async Task<int> RunAsync(DailyMaterialFarmOptions options, Action<string> stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var progress = options.Progress ?? new DailyMaterialFarmProgress();
        if (progress.Phase == DailyMaterialFarmPhase.Complete) return progress.Completed;
        if (progress.Phase == DailyMaterialFarmPhase.Exit) return await FinishAsync().ConfigureAwait(false);
        stage($"已完成{progress.Completed}次，" + (progress.Phase == DailyMaterialFarmPhase.Entry ? "进入" : "恢复")
            + options.City + "－" + options.Map + "－正常－" + options.Difficulty);
        var previous = progress.Phase;
        // 进关动作自身也能被停止；先保存天空顶的查询轮次，恢复后沿用。
        if (options.FarmsToQuota && !options.CountsPickedMaterials)
            progress.NextQuotaCheck ??= progress.Completed + FirstQuotaCheckRound;
        if (previous == DailyMaterialFarmPhase.Entry)
        {
            // 先记录即将进入的轮次；入关回执附近停止，恢复时观察现有场景，不强制退出重进。
            progress.Phase = DailyMaterialFarmPhase.Battle;
            await battle.EnterAsync(options.Map, options.Difficulty, token).ConfigureAwait(false);
        }
        else await battle.ResumeAsync(options.Map, options.Difficulty, previous == DailyMaterialFarmPhase.Replay, token).ConfigureAwait(false);
        progress.Phase = DailyMaterialFarmPhase.Battle;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            stage($"第{progress.Completed + 1}次：等待自动战斗完成" + (options.HasPresident ? "，总统自动拾取" : "并拾取关键掉落"));
            var checkQuota = options.FarmsToQuota && (options.CountsPickedMaterials || progress.Completed + 1 >= progress.NextQuotaCheck);
            var outcome = await battle.FightAndCollectAsync(checkQuota, token).ConfigureAwait(false);
            if (outcome == DailyMaterialRoundResult.TimedOut)
            {
                progress.Pickup = null;
                progress.RoundClearConfirmed = false;
                // 超时不是一次成功刷取；保持原地图、难度、目标轮次和对应关卡的查询批次。
                stage("游戏计时超过30分钟，退出并重进原关卡，本次不计完成次数");
                token.ThrowIfCancellationRequested();
                progress.Phase = DailyMaterialFarmPhase.Entry;
                await battle.ExitAsync(token).ConfigureAwait(false);
                progress.Phase = DailyMaterialFarmPhase.Battle;
                await battle.EnterAsync(options.Map, options.Difficulty, token).ConfigureAwait(false);
                continue;
            }
            progress.Completed++;
            progress.Pickup = null;
            var finished = !options.FarmsParts && (options.Runs is { } count ? progress.Completed >= count : outcome == DailyMaterialRoundResult.QuotaFull);
            // 成功计数与下一动作一起提交，再响应停止，避免“已捡完但还没退出”被当成下一轮。
            progress.Phase = finished ? DailyMaterialFarmPhase.Exit : DailyMaterialFarmPhase.Replay;
            token.ThrowIfCancellationRequested();
            // 顶部抽奖栏可连续遮住材料；读数失败与任何次数的空屏都不能替代双限额证据。
            if (outcome == DailyMaterialRoundResult.UnconfirmedEmpty) stage("限额未确认，空屏不能判断刷满，继续刷取");
            token.ThrowIfCancellationRequested();
            if (finished)
            {
                stage(options.Runs is not null ? $"已完成{progress.Completed}次，退出关卡"
                    : options.CountsPickedMaterials ? "稀零箱已刷满，退出关卡" : "两项材料均已刷满，退出关卡");
                return await FinishAsync().ConfigureAwait(false);
            }
            stage("重玩关卡并确认");
            await battle.ReplayAsync(token).ConfigureAwait(false);
            progress.Phase = DailyMaterialFarmPhase.Battle;
        }

        async Task<int> FinishAsync()
        {
            await battle.ExitAsync(token).ConfigureAwait(false);
            progress.RoundClearConfirmed = false;
            progress.Phase = DailyMaterialFarmPhase.Complete;
            return progress.Completed;
        }
    }
}
