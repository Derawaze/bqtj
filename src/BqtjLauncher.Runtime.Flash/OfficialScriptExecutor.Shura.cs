using System.Diagnostics;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    public bool SupportsShuraFarming => Environment.Is64BitOperatingSystem && Vision.SupportsBattleAi && ShuraSceneVision.HasResources;
    public string ShuraUnavailableReason => "修罗刷图需要64位Windows、协议5或更新的视觉组件及配套修罗关卡资源。";

    private enum ShuraBattleOutcome { Cleared, Defeated, TimedOut }

    /// <summary>复用根运行互斥持有的窗口，按本周通关难度跳过已完成关卡；始终不执行拾取、限额或背包动作。</summary>
    public async Task FarmShuraAsync(AutomationGameSession session, ShuraFarmOptions options,
        Action<string, ScriptRunState> stage, CancellationToken token)
    {
        if (!SupportsShuraFarming) throw new NotSupportedException(ShuraUnavailableReason);
        var stages = ShuraSceneVision.LoadStages();
        var recordIcons = ShuraSceneVision.LoadRecordIcons();
        var context = Create(session, stage, token);
        await EnsureShuraListAsync(context).ConfigureAwait(false);
        var plan = await ReadShuraPlanAsync(context, stages, recordIcons).ConfigureAwait(false);
        var cleared = 0; var skipped = 0; var failed = 0; var lowered = 0;
        var failedNames = new List<string>();
        var loweredNames = new List<string>();
        foreach (var (plannedMap, record) in plan)
        {
            var map = plannedMap;
            token.ThrowIfCancellationRequested();
            var requested = options.Difficulty ?? 9;
            if (record.Difficulty >= requested)
            {
                skipped++;
                context.Stage($"{map.DisplayName}：本周已通过{ShuraFarmOptions.Name(record.Difficulty)}，跳过", "修罗周记录");
                continue;
            }
            await EnsureShuraListAsync(context).ConfigureAwait(false);
            var (selected, currentName) = await EnterShuraAsync(context, map, options).ConfigureAwait(false);
            map = map with { Name = currentName };
            // 自动最高档可能低于修罗九；已有记录足够时只收起难度页，不重复进入。
            if (record.Difficulty >= selected)
            {
                await CloseShuraDifficultyAsync(context).ConfigureAwait(false);
                skipped++; continue;
            }
            var failures = 0; var initialDifficulty = selected;
            while (true)
            {
                context.Stage($"{map.DisplayName}：进入{ShuraFarmOptions.Name(selected)}" + (failures == 0 ? "" : $"，失败后重试{failures}/2"), "修罗进关");
                context.Trace("shura-attempt", result: $"level={selected};failures={failures}");
                await ClickShuraDifficultyAsync(context, map, selected).ConfigureAwait(false);
                var outcome = await FightShuraAsync(context).ConfigureAwait(false);
                if (outcome == ShuraBattleOutcome.TimedOut)
                    context.Stage(map.DisplayName + "：游戏计时超过30分钟，退出并准备降低难度", "修罗超时降级");
                else if (outcome == ShuraBattleOutcome.Cleared)
                    context.Stage(map.DisplayName + "：战斗已完成，处理结算", "修罗结算");

                // 决定退出与真正打开设置之间仍可能战败，复活提示优先，不能卡在系统页等待或漏计失败。
                if (outcome != ShuraBattleOutcome.Defeated && !await ExitShuraBattleAsync(context).ConfigureAwait(false))
                    outcome = ShuraBattleOutcome.Defeated;
                context.Trace("shura-outcome", result: $"{outcome};level={selected};failures={failures}");
                if (outcome == ShuraBattleOutcome.Cleared)
                {
                    cleared++;
                    if (selected < initialDifficulty) { lowered++; loweredNames.Add(map.DisplayName + "（" + ShuraFarmOptions.Name(selected) + "）"); }
                    break;
                }
                if (outcome == ShuraBattleOutcome.Defeated)
                {
                    failures++;
                    context.Trace("shura-failure", attempt: failures, result: $"level={selected}");
                    context.Stage($"{map.DisplayName}：失败{failures}/3次，已取消复活", "修罗失败");
                    // 同一档位连续失败才累计；未满3次保持当前难度重进，降级后重新计数。
                    await EnsureShuraListAsync(context, afterRevive: true).ConfigureAwait(false);
                    if (failures < 3)
                    {
                        await EnterShuraAsync(context, map, new ShuraFarmOptions(selected)).ConfigureAwait(false);
                        continue;
                    }
                }
                var reason = outcome == ShuraBattleOutcome.TimedOut ? "游戏计时超过30分钟" : "连续失败3次";
                if (selected == 1)
                {
                    failed++; failedNames.Add(map.DisplayName);
                    context.Stage($"{map.DisplayName}：{reason}，修罗一仍未通关，继续下一关", "修罗最低难度未通关");
                    break;
                }
                selected--; failures = 0;
                context.Trace("shura-lower", result: $"level={selected};reason={outcome}");
                context.Stage($"{map.DisplayName}：{reason}，降为{ShuraFarmOptions.Name(selected)}继续挑战", "修罗降级");
                // 已有周记录仍然有效，降到本周已通过的档位就不再重刷；不把它冒充原目标难度通关。
                if (record.Difficulty >= selected)
                {
                    skipped++;
                    context.Stage($"{map.DisplayName}：本周已通过{ShuraFarmOptions.Name(record.Difficulty)}，保留记录并继续下一关", "修罗周记录");
                    break;
                }
                await EnterShuraAsync(context, map, new ShuraFarmOptions(selected)).ConfigureAwait(false);
            }
        }
        var treasures = await ClaimShuraTreasuresAsync(context).ConfigureAwait(false);
        await SaveShuraProgressAsync(context).ConfigureAwait(false);
        context.Stage($"修罗完成：本次通关{cleared}关，其中降级通关{lowered}关，本周记录跳过{skipped}关，最低难度仍未通关{failed}关，本次领取宝箱{treasures}个，已保存存档并返回城镇"
            + (lowered == 0 ? "" : "；降级通关：" + string.Join("、", loweredNames))
            + (failed == 0 ? "" : "；未通关：" + string.Join("、", failedNames)));
    }

    /// <summary>进关、结算和异常重试统一回到修罗列表；恢复后重新观察，不能把背景城镇当作弹层已关闭。</summary>
    private static async Task EnsureShuraListAsync(Context context, bool afterBattle = false, bool afterRevive = false)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
        var lastReturn = TimeSpan.FromSeconds(-1); var lastEntry = TimeSpan.FromSeconds(-1);
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(120))
        {
            var frame = await ReadScenePanelsAsync(context).ConfigureAwait(false);
            if (ShuraSceneVision.HasRevive(frame))
            {
                await CancelShuraReviveAsync(context).ConfigureAwait(false);
                afterRevive = true;
                continue;
            }
            if (HasPendingDialog(frame)) { await Task.Delay(250, context.Token).ConfigureAwait(false); continue; }
            if (await RecoverUnexpectedPanelAsync(context, frame).ConfigureAwait(false)) continue;
            if (ShuraSceneVision.HasDifficulty(frame)) { await CloseShuraDifficultyAsync(context).ConfigureAwait(false); continue; }
            var now = elapsed.Elapsed - (context.PausedDuration - pause);
            if (ShuraSceneVision.HasResult(frame))
            {
                // 结算淡入时按钮文字可能先出现，首次点击会被忽略；只在仍确认同一结算页时限频重试。
                if (now - lastReturn >= TimeSpan.FromSeconds(1))
                {
                    try { await context.ClickAsync(ShuraSceneVision.ReturnToList.X, ShuraSceneVision.ReturnToList.Y).ConfigureAwait(false); lastReturn = now; }
                    catch (ReobserveException) { continue; }
                }
            }
            else if (HasOrdinaryResult(frame)) await CloseOrdinaryResultAsync(context).ConfigureAwait(false);
            else if (ShuraSceneVision.HasList(frame)) return;
            else if (ShuraSceneVision.HasTownEntry(frame) || Unique(frame, text => text == "助理") is not null)
            {
                // 取消复活可以直接回地图。入口点击有回执但未开列表时，重读到地图后再点击。
                if ((!afterBattle || now >= TimeSpan.FromSeconds(2)) && now - lastEntry >= TimeSpan.FromSeconds(1))
                {
                    context.Stage("从城镇地图打开修罗列表", "修罗列表恢复");
                    try { await context.ClickAsync(ShuraSceneVision.Entry.X, ShuraSceneVision.Entry.Y).ConfigureAwait(false); lastEntry = now; }
                    catch (ReobserveException) { continue; }
                }
            }
            else if (!afterBattle && !afterRevive && HasBattleHud(frame))
            {
                // 仅对尚未退出的战斗打开设置。已取消复活时，残留计时属于退关转场，继续等回城或结算。
                await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
                await ConfirmSystemActionAsync(context, "退出关卡").ConfigureAwait(false);
                afterBattle = true;
            }
            await Task.Delay(250, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("未能返回修罗列表，窗口保留。");
    }

    /// <summary>同一帧确定当前列表有哪些关卡及其周记录，按左列、右列顺序生成计划。</summary>
    private async Task<(ShuraSceneVision.Stage Map, ShuraSceneVision.WeeklyRecord Record)[]> ReadShuraPlanAsync(
        Context context, ShuraSceneVision.Stage[] stages, ShuraSceneVision.RecordIcons icons)
    {
        string? unreadable = null;
        HashSet<(int X, int Y)>? previousEmpty = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            unreadable = null;
            context.Stage("读取本轮修罗列表和周记录", "修罗周记录");
            var menu = await context.ReadAsync(ShuraSceneVision.Menu).ConfigureAwait(false);
            if (!ShuraSceneVision.HasList(menu) || ShuraSceneVision.HasDifficulty(menu))
                throw new InvalidOperationException("读取周记录时修罗列表已变化，窗口保留。");
            var plan = new List<(ShuraSceneVision.Stage, ShuraSceneVision.WeeklyRecord)>();
            var empty = new HashSet<(int X, int Y)>();
            ScriptPixels? pixels = null;
            foreach (var slot in stages)
            {
                var name = ShuraSceneVision.ReadStageName(menu.Text, slot);
                if (name is null)
                {
                    var label = await context.ReadAsync(ShuraSceneVision.NameRegion(slot), menu.SnapshotId).ConfigureAwait(false);
                    name = ShuraSceneVision.ReadStageName(label.Text, slot);
                }
                // 名称漏读时保留实时记录和位置，进难度页后补全名称。
                var map = slot with { Name = name ?? string.Empty };
                var row = await context.ReadAsync(ShuraSceneVision.RecordRegion(map), menu.SnapshotId).ConfigureAwait(false);
                var record = ShuraSceneVision.ReadRecord(row.Text, map);
                if (record is null)
                {
                    pixels ??= await Vision.PixelsAsync(context.Target!, ShuraSceneVision.Full, menu.SnapshotId, context.Token).ConfigureAwait(false);
                    record = ShuraSceneVision.ReadRecord(row.Text, map, pixels, icons);
                }
                if (record is null)
                {
                    if (name is null && !ShuraSceneVision.HasStageBadge(pixels!, slot) && !ShuraSceneVision.HasStageEntry(pixels!, slot))
                    {
                        empty.Add((slot.X, slot.Y));
                        continue;
                    }
                    unreadable = map.DisplayName;
                    break;
                }
                plan.Add((map, record));
            }
            // 空位须在两张列表截图上都成立，避免列表刷新时把尚未绘制的行漏掉。
            if (unreadable is null && plan.Count > 0 && (empty.Count == 0 || previousEmpty?.SetEquals(empty) == true))
                return plan.ToArray();
            previousEmpty = unreadable is null ? empty : null;
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new InvalidOperationException(unreadable is null ? "未能读取当前修罗列表的关卡，窗口保留。"
            : $"未能确认{unreadable}的本周通关记录，窗口保留。请检查修罗列表。");
    }

    /// <summary>进入难度页后只判断可用档位，实际点击留到周记录比较之后，避免最高可选时误重刷。</summary>
    private async Task<(int Difficulty, string Name)> EnterShuraAsync(Context context, ShuraSceneVision.Stage map, ShuraFarmOptions options)
    {
        context.Trace("shura-stage-entry", x: map.X, y: map.Y, result: map.DisplayName);
        while (true)
        {
            var frame = await context.ReadAsync(new(400, 0, 150, 65)).ConfigureAwait(false);
            if (!ShuraSceneVision.HasList(frame)) throw new InvalidOperationException("修罗列表已变化，请继续后重新确认。");
            try { await context.ClickAsync(map.X, map.Y).ConfigureAwait(false); break; }
            catch (ReobserveException) { }
        }
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var unavailableFrames = 0;
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
        {
            var frame = await WaitShuraDifficultyAsync(context, map).ConfigureAwait(false);
            if (ShuraSceneVision.HasDifficulty(frame))
            {
                var pixels = await Vision.PixelsAsync(context.Target!, ShuraSceneVision.Full, frame.SnapshotId, context.Token).ConfigureAwait(false);
                var selected = options.Difficulty ?? Enumerable.Range(1, 9).LastOrDefault(level => ShuraSceneVision.IsDifficultyEnabled(pixels, level));
                if (selected == 0 || !ShuraSceneVision.IsDifficultyEnabled(pixels, selected))
                {
                    // 页面淡入时文字可能先可读，按钮金色尚未完成绘制；连续确认后才判不可用。
                    if (++unavailableFrames >= 3) throw new InvalidOperationException("所选修罗难度当前不可用，窗口保留。");
                    await Task.Delay(250, context.Token).ConfigureAwait(false);
                    continue;
                }
                return (selected, ShuraSceneVision.ReadDifficultyStageName(frame) ?? map.Name);
            }
            await Task.Delay(250, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("修罗难度页未打开，窗口保留。");
    }

    /// <summary>菜单按钮到固定位置后直接点击难度；仅输入前画面过期时重新观察。</summary>
    private async Task ClickShuraDifficultyAsync(Context context, ShuraSceneVision.Stage stage, int difficulty)
    {
        var point = ShuraSceneVision.DifficultyPoint(difficulty);
        while (true)
        {
            try { await context.ClickAsync(point.X, point.Y).ConfigureAwait(false); return; }
            catch (ReobserveException)
            {
                var frame = await WaitShuraDifficultyAsync(context, stage).ConfigureAwait(false);
                var pixels = await Vision.PixelsAsync(context.Target!, ShuraSceneVision.Full, frame.SnapshotId, context.Token).ConfigureAwait(false);
                if (!ShuraSceneVision.IsDifficultyEnabled(pixels, difficulty)) throw new InvalidOperationException("修罗难度已不可用，窗口保留。");
            }
        }
    }

    /// <summary>按钮布局到位即可固定选档；标题仅用于补名和明确错关的核对，不因漏读阻塞点击。</summary>
    private static async Task<ScriptVisionFrame> WaitShuraDifficultyAsync(Context context, ShuraSceneVision.Stage stage)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
        {
            var frame = await context.ReadAsync(ShuraSceneVision.DifficultyMenu).ConfigureAwait(false);
            if (ShuraSceneVision.IsDifficultyLayoutReady(frame))
            {
                var title = ShuraSceneVision.ReadDifficultyStageName(frame);
                if (title is not null && stage.Name.Length > 0 && title != stage.Name)
                    throw new InvalidOperationException($"当前难度页是{title}，与列表中的{stage.Name}不符，窗口保留。");
                return frame;
            }
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("修罗难度按钮未确认到位，窗口保留。");
    }

    private static async Task CloseShuraDifficultyAsync(Context context)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var sent = false;
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
        {
            var frame = await ReadScenePanelsAsync(context).ConfigureAwait(false);
            if (!ShuraSceneVision.HasDifficulty(frame)) return;
            if (!sent)
            {
                try { await context.ClickAsync(ShuraSceneVision.DifficultyClose.X, ShuraSceneVision.DifficultyClose.Y).ConfigureAwait(false); sent = true; }
                catch (ReobserveException) { continue; }
            }
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("修罗难度页未能关闭，窗口保留。");
    }

    /// <summary>每帧先处理复活提示；胜利结算或通关抽奖栏可直接确认，也支持两帧出口和首领血条补判。</summary>
    private async Task<ShuraBattleOutcome> FightShuraAsync(Context context)
    {
        var aiSent = false; var clearCandidate = false; var wavesRemaining = false;
        var boss = new BossHealthCompletion(TimeSpan.FromSeconds(2));
        while (true)
        {
            var prompt = await context.ReadAsync(ShuraSceneVision.ReviveMenu).ConfigureAwait(false);
            if (ShuraSceneVision.HasRevive(prompt))
            {
                context.Trace("shura-battle-evidence", result: "revive-prompt");
                await CancelShuraReviveAsync(context).ConfigureAwait(false);
                return ShuraBattleOutcome.Defeated;
            }
            var result = await context.ReadAsync(new(320, 425, 170, 65), prompt.SnapshotId).ConfigureAwait(false);
            var resultVisible = ShuraSceneVision.HasResult(result);
            if (resultVisible)
            {
                var title = await context.ReadAsync(new(400, 35, 180, 205), prompt.SnapshotId).ConfigureAwait(false);
                if (ShuraSceneVision.HasVictoryResult(result with { Text = result.Text.Concat(title.Text).ToArray() }))
                { context.Trace("shura-battle-evidence", result: "victory-result"); context.Stage("已确认修罗通关，处理结算", "修罗结算"); return ShuraBattleOutcome.Cleared; }
            }
            var frame = await context.ReadAsync(SkyTopSceneVision.BattleHud, prompt.SnapshotId).ConfigureAwait(false);
            var reward = await context.ReadAsync(SkyTopSceneVision.RewardOverlay, frame.SnapshotId).ConfigureAwait(false);
            var banner = SkyTopSceneVision.HasClearBanner(reward.Text);
            if (banner && !resultVisible)
            {
                context.Trace("shura-battle-evidence", result: "clear-banner");
                context.Stage("已确认修罗通关，处理结算", "修罗结算");
                return ShuraBattleOutcome.Cleared;
            }
            var pixels = await Vision.PixelsAsync(context.Target!, ShuraSceneVision.Full, frame.SnapshotId, context.Token).ConfigureAwait(false);
            var blocked = SkyTopSceneVision.HasBlockingPanel(pixels);
            if (blocked)
            {
                var overlay = await context.ReadAsync(ShuraSceneVision.Full, frame.SnapshotId).ConfigureAwait(false);
                if (await RecoverUnexpectedPanelAsync(context, overlay).ConfigureAwait(false))
                {
                    clearCandidate = false;
                    boss.Interrupt();
                    continue;
                }
                blocked = HasPendingDialog(overlay) || ShuraSceneVision.HasList(overlay) || ShuraSceneVision.HasDifficulty(overlay)
                    || ShuraSceneVision.HasResult(overlay) || ShuraSceneVision.HasCrystalReward(overlay)
                    || SkyTopSceneVision.HasShuraBlockingPanel(pixels);
            }
            var ai = SkyTopSceneVision.ReadBattleAi(pixels);
            if (ai == false && !aiSent)
            {
                try { await context.ToggleBattleAiAsync().ConfigureAwait(false); aiSent = true; }
                catch (ReobserveException) { boss.Interrupt(); continue; }
            }
            var round = SkyTopSceneVision.ReadRound(frame.Text);
            context.Stage(round is null ? "观察修罗自动战斗" : $"修罗自动战斗 {round.Finished}/{round.Total}", "修罗战斗");
            var battleVisible = !blocked && !resultVisible && (ai is not null || HasBattleHud(frame) || round is not null);
            var bossVisible = !blocked && BossHealthVision.IsVisible(pixels);
            if (round is not null) wavesRemaining = round.Finished < round.Total;
            // 未看到抽奖栏时，漏读一帧波次不能解除已知的未完保护。
            var completed = battleVisible && !bossVisible && !wavesRemaining
                && SkyTopSceneVision.FindBattleExitArrow(pixels) is not null;
            if (completed && clearCandidate)
            { context.Trace("shura-battle-evidence", result: "confirmed-exit-arrow"); context.Stage("已确认修罗通关，处理结算", "修罗结算"); return ShuraBattleOutcome.Cleared; }
            clearCandidate = completed;
            var bossCleared = boss.Observe(frame, battleVisible && bossVisible, battleVisible,
                wavesRemaining, context.ObservationContinuity);
            if (bossCleared && !await CanConfirmBossClearAsync(context, frame.SnapshotId).ConfigureAwait(false))
            {
                boss.Interrupt();
                bossCleared = false;
            }
            if (await HasBattleTimedOutAsync(context, frame).ConfigureAwait(false)) return ShuraBattleOutcome.TimedOut;
            if (bossCleared)
            {
                context.Trace("shura-battle-evidence", result: "boss-health-absent");
                context.Stage("已确认修罗通关，处理结算", "修罗结算");
                return ShuraBattleOutcome.Cleared;
            }
            await Task.Delay(completed ? 150 : 500, context.Token).ConfigureAwait(false);
        }
    }

    /// <summary>退关按界面反馈重试设置和页签，继续优先观察复活/奖励；返回false走原难度失败重试。</summary>
    private async Task<bool> ExitShuraBattleAsync(Context context)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
        var lastSettings = TimeSpan.FromSeconds(-1); var lastSystemTab = TimeSpan.FromSeconds(-1);
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(120))
        {
            var frame = await ReadScenePanelsAsync(context).ConfigureAwait(false);
            if (ShuraSceneVision.HasRevive(frame))
            {
                context.Trace("shura-battle-evidence", result: "revive-during-exit");
                await CancelShuraReviveAsync(context).ConfigureAwait(false);
                return false;
            }
            if (ShuraSceneVision.HasCrystalReward(frame))
            {
                // 水晶奖励没有确认按钮，等提示自行消失后再操作设置。
                context.Stage("等待修罗水晶提示收起", "修罗退关");
                await Task.Delay(150, context.Token).ConfigureAwait(false);
                continue;
            }
            if (HasPendingDialog(frame)) { await Task.Delay(150, context.Token).ConfigureAwait(false); continue; }
            if (ShuraSceneVision.HasResult(frame) || HasOrdinaryResult(frame) || ShuraSceneVision.HasList(frame)
                || ShuraSceneVision.HasTownEntry(frame) || Unique(frame, text => text == "助理") is not null)
            {
                await EnsureShuraListAsync(context, afterBattle: true).ConfigureAwait(false);
                return true;
            }
            else if (HasSystemMenu(frame))
            {
                await ConfirmSystemActionAsync(context, "退出关卡").ConfigureAwait(false);
                context.Stage("已确认退出，等待游戏结算或返回修罗列表", "修罗退关");
                await EnsureShuraListAsync(context, afterBattle: true).ConfigureAwait(false);
                return true;
            }
            else if (HasSettingsPanel(frame))
            {
                if (elapsed.Elapsed - (context.PausedDuration - pause) - lastSystemTab >= TimeSpan.FromSeconds(1))
                {
                    context.Stage("选择系统页，准备退出修罗关卡", "修罗退关");
                    try { await context.ClickAsync(280, 80).ConfigureAwait(false); lastSystemTab = elapsed.Elapsed - (context.PausedDuration - pause); }
                    catch (ReobserveException) { continue; }
                }
            }
            else if (await RecoverUnexpectedPanelAsync(context, frame).ConfigureAwait(false)) continue;
            else if (elapsed.Elapsed - (context.PausedDuration - pause) - lastSettings >= TimeSpan.FromSeconds(1))
            {
                // 回执只证明输入已发送。过渡期首击可能未生效，仍在无遮挡战场才间隔重试，
                // 不把未知弹层或尚未识别的设置窗口反复点开/关掉。
                var pixels = await Vision.PixelsAsync(context.Target!, ShuraSceneVision.Full, frame.SnapshotId, context.Token).ConfigureAwait(false);
                if (!SkyTopSceneVision.HasShuraBlockingPanel(pixels)
                    && (lastSettings < TimeSpan.Zero || HasBattleHud(frame) || SkyTopSceneVision.ReadBattleAi(pixels) is not null
                        || SkyTopSceneVision.FindBattleExitArrow(pixels) is not null))
                {
                    context.Stage("打开设置，准备退出修罗关卡", "修罗退关");
                    try { await context.ClickAsync(29, 574).ConfigureAwait(false); lastSettings = elapsed.Elapsed - (context.PausedDuration - pause); }
                    catch (ReobserveException) { continue; }
                }
            }
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("未能完成修罗退关，窗口保留。");
    }

    /// <summary>失败只取消复活，等待提示消失再重进；本模块没有确认复活或使用重生石的输入路径。</summary>
    private static async Task CancelShuraReviveAsync(Context context)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var lastCancel = TimeSpan.FromSeconds(-1);
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
        {
            var frame = await context.ReadAsync(ShuraSceneVision.ReviveMenu).ConfigureAwait(false);
            if (!ShuraSceneVision.HasRevive(frame)) return;
            if (elapsed.Elapsed - lastCancel >= TimeSpan.FromSeconds(1))
            {
                context.Stage("战斗失败，取消复活", "修罗失败");
                try { await context.ClickAsync(530, 315).ConfigureAwait(false); lastCancel = elapsed.Elapsed; }
                catch (ReobserveException) { continue; }
            }
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("复活提示未能取消，窗口保留。");
    }
    /// <summary>修罗结算、难度和列表都由本模块收尾；同档后续脚本接到无弹层的城镇。</summary>
    private static async Task DismissShuraPanelsAsync(Context context, bool waitForTown = false)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var sent = ""; var lastReturn = TimeSpan.MinValue;
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(120))
        {
            var frame = await ReadScenePanelsAsync(context).ConfigureAwait(false);
            if (ShuraSceneVision.HasRevive(frame)) { await CancelShuraReviveAsync(context).ConfigureAwait(false); continue; }
            if (HasPendingDialog(frame)) { await Task.Delay(150, context.Token).ConfigureAwait(false); continue; }
            if (ShuraSceneVision.HasDifficulty(frame)) { await CloseShuraDifficultyAsync(context).ConfigureAwait(false); continue; }
            var point = ShuraSceneVision.HasResult(frame) ? ShuraSceneVision.ReturnToList
                : ShuraSceneVision.HasList(frame) ? ShuraSceneVision.ListClose : ((int X, int Y)?)null;
            if (point is null)
            {
                if (!waitForTown || ShuraSceneVision.HasTownEntry(frame) || Unique(frame, text => text == "助理") is not null) return;
            }
            else
            {
                var panel = ShuraSceneVision.HasResult(frame) ? "result" : "list";
                if (sent != panel || panel == "result" && elapsed.Elapsed - lastReturn >= TimeSpan.FromSeconds(1))
                {
                    try { await context.ClickAsync(point.Value.X, point.Value.Y).ConfigureAwait(false); sent = panel; lastReturn = elapsed.Elapsed; }
                    catch (ReobserveException) { continue; }
                }
            }
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("修罗界面未能收起，窗口保留。");
    }
}
