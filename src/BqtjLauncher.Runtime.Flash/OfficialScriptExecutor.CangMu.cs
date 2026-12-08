using BqtjLauncher.Application;
using BqtjLauncher.Domain;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    // 入口由950×600绿岛地图校准；与城市入口、难度按钮分开维护。
    private static readonly (int X, int Y) CangMuMapEntry = (292, 415);

    /// <summary>一轮苍木道拾取的适配器状态，停止后随材料语句保留，真正进入下一轮才清除。</summary>
    private sealed class CangMuPickupProgress : IMaterialPickupProgress
    {
        internal readonly CangMuLootNavigation.Progress Route = new();
        internal bool Searched;
        internal bool QuotaChecked;
        internal DailyMaterialRoundResult Result = DailyMaterialRoundResult.Collected;
    }

    private sealed partial class SkyTopBattle
    {
        /// <summary>先有限拾取，再查实际计数；不足直接原难度重玩，不重新扫描一整遍平台。</summary>
        private async Task<DailyMaterialRoundResult> CollectPickedMaterialsAsync(bool checkQuota, CancellationToken token)
        {
            var pickup = progress.Pickup as CangMuPickupProgress;
            if (pickup is null) progress.Pickup = pickup = new();
            if (!pickup.Searched)
            {
                if (hasPresident) await Task.Delay(1000, token).ConfigureAwait(false);
                else
                {
                    await TidyInventoryIfFullAsync(context).ConfigureAwait(false);
                    await CollectPlatformDropsAsync(pickup, token).ConfigureAwait(false);
                }
                pickup.Searched = true;
            }
            if (checkQuota && !pickup.QuotaChecked)
            {
                context.Stage("本轮拾取结束，检查当前难度稀零箱上限");
                var quota = await ReadCollectedQuotaAsync(token).ConfigureAwait(false);
                pickup.Result = quota?.IsFull == true ? DailyMaterialRoundResult.QuotaFull
                    : quota is null ? DailyMaterialRoundResult.UnconfirmedEmpty : DailyMaterialRoundResult.Collected;
                pickup.QuotaChecked = true;
                if (pickup.Result != DailyMaterialRoundResult.QuotaFull)
                    await DismissSystemAsync(context).ConfigureAwait(false);
            }
            if (pickup.Result == DailyMaterialRoundResult.QuotaFull) return pickup.Result;
            await EnsureBattleAiAsync(true).ConfigureAwait(false);
            return pickup.Result;
        }

        /// <summary>按小地图逐段扫台面；看到可定位的稀零箱时改去对应台面，同轮继续沿用扫取进度。</summary>
        private async Task CollectPlatformDropsAsync(CangMuPickupProgress pickup, CancellationToken token)
        {
            await EnsureBattleAiAsync(false).ConfigureAwait(false);
            var navigation = new CangMuLootNavigation(PickupCatalog, MovementSpeed, pickup.Route);
            var elapsed = System.Diagnostics.Stopwatch.StartNew(); var pause = context.PausedDuration;
            var recoveryTime = TimeSpan.Zero;
            var missingPlayer = 0;
            var aiming = false;
            var settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds;
            bool? lastLookingUp = null;
            try
            {
                context.Stage("调整苍木道镜头，准备沿平台扫取");
                while (pickup.Route.ActiveTime + elapsed.Elapsed - (context.PausedDuration - pause) - recoveryTime < CangMuLootNavigation.MaximumActiveTime)
                {
                    token.ThrowIfCancellationRequested();
                    // 移动键会释放原生悬停。每次走位后先重新放准星，再截图识别，避免读到镜头上偏的旧画面。
                    var continuity = context.ObservationContinuity;
                    var target = context.Target;
                    var lookingUp = navigation.LookingUp;
                    var aim = navigation.ViewAim;
                    if (lookingUp != lastLookingUp) settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds;
                    try
                    {
                        aiming = true;
                        await context.HoverAsync(aim.X, aim.Y, requireBackground: true).ConfigureAwait(false);
                    }
                    catch (ReobserveException) { settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds; continue; }
                    await Task.Delay(settleMilliseconds, token).ConfigureAwait(false);
                    var frame = await context.CaptureAsync().ConfigureAwait(false);
                    if (context.ObservationContinuity != continuity || context.Target != target)
                    { settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds; continue; }
                    lastLookingUp = lookingUp;
                    settleMilliseconds = 80;
                    if (SkyTopSceneVision.HasBlockingPanel(frame.Pixels))
                    {
                        // 收面板期间没有走位，恢复后沿用同一段拾取路线与搜索预算。
                        var recovering = System.Diagnostics.Stopwatch.StartNew(); var paused = context.PausedDuration;
                        try
                        {
                            await ClearGroundAimAsync().ConfigureAwait(false);
                            aiming = false;
                            settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds;
                            if (await RecoverBattlePanelAsync(context, frame.Frame.SnapshotId).ConfigureAwait(false)) continue;
                        }
                        finally { recoveryTime += recovering.Elapsed - (context.PausedDuration - paused); }
                        throw new InvalidOperationException("面板遮挡材料拾取，已保留窗口。");
                    }
                    var map = CangMuLootNavigation.ReadMap(frame.Pixels);
                    if (map.Player is null && ++missingPlayer <= 4)
                    { await Task.Delay(250, token).ConfigureAwait(false); continue; }
                    missingPlayer = 0;
                    var step = navigation.Next(frame.Pixels, map);
                    context.Stage("拾取稀零箱：" + step.Stage);
                    if (lookingUp != navigation.LookingUp || step.UpperMove)
                        context.Trace("cangmu-upper-platform", x: map.Player?.X, y: map.Player?.Y,
                            duration: step.Milliseconds, result: step.Key?.ToString() ?? (lookingUp ? "end" : "start"));
                    if (step.Key is { } key)
                    {
                        try { await context.PulseAsync(key, step.Milliseconds).ConfigureAwait(false); }
                        catch (ReobserveException) { navigation.InputWasNotSent(step); settleMilliseconds = CangMuLootNavigation.CameraSettleMilliseconds; continue; }
                    }
                    if (step.Finished) break;
                    if (lookingUp == navigation.LookingUp) await Task.Delay(80, token).ConfigureAwait(false);
                }
                pickup.Route.Finished = true;
                context.Trace("cangmu-search-complete", duration: pickup.Route.UsedInput, result: "right");
            }
            finally
            {
                pickup.Route.ActiveTime += elapsed.Elapsed - (context.PausedDuration - pause) - recoveryTime;
                if (aiming) await ClearGroundAimAsync().ConfigureAwait(false);
            }
        }

        /// <summary>拾取结束或中断先归还本窗口准星，再交给上限查询或后续语句。</summary>
        private async Task ClearGroundAimAsync()
        {
            if (context.Target is not { } target) return;
            try { await vision.ClearBackgroundHoverAsync(target, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidOperationException or System.IO.IOException)
            { context.Trace("cangmu-aim-clear", result: error.GetType().Name); }
        }

        /// <summary>查询每日拾取量，系统面板和悬停清理沿用共享流程。</summary>
        private async Task<MaterialQuota?> ReadCollectedQuotaAsync(CancellationToken token)
        {
            await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var quota = await ReadHoveredQuotaAsync(context, vision, 160, 488, Full,
                    frame => ReadPickupQuotaAsync(context, vision, frame, DailyPickupLimit)).ConfigureAwait(false);
                if (quota is not null)
                {
                    context.Stage($"稀零箱 {quota.Collected}/{quota.Limit}");
                    return quota;
                }
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            return null;
        }
    }
}
