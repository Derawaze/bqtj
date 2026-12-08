using System.Diagnostics;
using System.Text.RegularExpressions;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    public bool SupportsDailyMaterialFarming => Environment.Is64BitOperatingSystem && Vision.SupportsDiagonalInput && Vision.SupportsBattleAiRise && Vision.SupportsQuotaCounter;
    public string DailyMaterialUnavailableReason => "天空顶刷材料需要64位Windows及配套协议7视觉组件，请将组件包解压到启动器目录。";
    /// <summary>刷关适配复用已互斥接管的会话；倍率和尺寸锁仍由外层统一恢复。</summary>
    public async Task FarmDailyMaterialsAsync(AutomationGameSession session, DailyMaterialFarmOptions options,
        Action<string, ScriptRunState> stage, CancellationToken token)
    {
        if (!SupportsDailyMaterialFarming) throw new NotSupportedException(DailyMaterialUnavailableReason);
        _ = DailyMaterialFarmOptions.Parse(options.Map, options.Difficulty, options.TargetArgument);
        _ = SkyTopMenuLayout.Difficulty(options.Difficulty);
        if (options.CountsPickedMaterials && !Vision.SupportsBackgroundHover)
            throw new NotSupportedException("苍木道需要配套后台上限读取组件，请更新视觉组件后继续。");
        var context = Create(session, stage, token);
        context.Trace("farming-start", result: options.HasPresident ? "president" : "manual-pickup");
        try
        {
            var progress = options.Progress ?? new DailyMaterialFarmProgress();
            options = options with { Progress = progress };
            var retained = progress.SessionId == session.Id && progress.Phase != DailyMaterialFarmPhase.Entry;
            if (!retained && progress.Phase is DailyMaterialFarmPhase.Battle or DailyMaterialFarmPhase.Replay)
                progress.Phase = DailyMaterialFarmPhase.Entry;
            if (progress.SessionId != session.Id)
            {
                progress.Pickup = null;
                progress.RoundClearConfirmed = false;
                progress.ReplayConfirmationSent = false;
            }
            progress.SessionId = session.Id;
            var battle = new SkyTopBattle(context, Vision, options.Map, options.HasPresident, progress)
            {
                MovementSpeed = options.Speed,
                DailyPickupLimit = options.DailyPickupLimit,
                FarmsParts = options.FarmsParts
            };
            if (!retained && progress.Phase is not (DailyMaterialFarmPhase.Exit or DailyMaterialFarmPhase.Complete))
            {
                // 天空顶手动拾取同样依赖飞行准备；总统自动拾取和旧视觉组件沿用原入口。
                var needsPreparation = progress.PreparedSessionId != session.Id
                    && (options.CountsPickedMaterials || !options.HasPresident && Vision.SupportsTextInput);
                if (needsPreparation)
                {
                    await RecoverOpenMaterialEditorAsync(context).ConfigureAwait(false);
                    await battle.ExitBeforePreparationAsync().ConfigureAwait(false);
                }
                if (!options.FarmsParts && await battle.SkipFullMapAsync(options.Map, token).ConfigureAwait(false))
                {
                    progress.Phase = DailyMaterialFarmPhase.Complete;
                    context.Stage(options.Map + "材料已满，继续下一条语句");
                    context.Trace("farming-complete", result: "full-before-entry");
                    return;
                }
                if (needsPreparation)
                {
                    await PrepareMaterialScriptAsync(context).ConfigureAwait(false);
                    progress.PreparedSessionId = session.Id;
                }
            }
            await new DailyMaterialFarming(battle)
                .RunAsync(options, value => context.Stage(value, "刷关调度"), token).ConfigureAwait(false);
            context.Trace("farming-complete");
        }
        catch (Exception error) { context.Trace("farming-ended", result: error.GetType().Name); throw; }
    }

    /// <summary>地图/重玩/限额属于游戏UI；战斗由内置AI执行，后台输入只用于战后拾取。</summary>
    private sealed partial class SkyTopBattle(Context context, IScriptVision vision, string map, bool hasPresident,
        DailyMaterialFarmProgress progress) : IDailyMaterialBattle
    {
        private static readonly ScriptRect Full = new(0, 0, 950, 600);
        private static readonly ScriptRect Hud = SkyTopSceneVision.BattleHud;
        private const int PartsSceneHeight = 545;
        private bool _mapPrepared;
        private bool CountsPickedMaterials => map == "苍木道";
        private (double X, double Y)? _partsPickupSpeed;
        public bool FarmsParts { get; init; }
        public int? DailyPickupLimit { get; init; }
        public decimal MovementSpeed { get; set; } = 2m;

        /// <summary>同一运行恢复时接着观察战斗或拾取，上一轮已计数则重玩；若重玩已进入新战场就直接接管。</summary>
        public async Task ResumeAsync(string map, string difficulty, bool previousRoundCompleted, CancellationToken token)
        {
            // 确认后可能还在加载，直接交给战场就绪流程，避免重发确认或重新打开地图。
            if (progress.ReplayConfirmationSent) return;
            if (!previousRoundCompleted) await DismissSystemAsync(context).ConfigureAwait(false);
            var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
            while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
            {
                var frame = await context.ReadAsync(Full).ConfigureAwait(false);
                var pendingDialog = HasPendingDialog(frame);
                if (previousRoundCompleted && (HasReplayPrompt(frame) || pendingDialog && HasReplayPrompt(
                    await context.ReadAsync(SystemActionPrompt, frame.SnapshotId).ConfigureAwait(false))))
                {
                    await ConfirmSystemDialogAsync(context, "重玩关卡", RecordReplayConfirmation).ConfigureAwait(false);
                    return;
                }
                if (pendingDialog) { await Task.Delay(150, token).ConfigureAwait(false); continue; }
                if (await RecoverUnexpectedPanelAsync(context, frame).ConfigureAwait(false)) continue;
                var pixels = await ReadPixelsAsync(frame).ConfigureAwait(false);
                var clear = SkyTopSceneVision.HasClearBanner(frame.Text);
                var round = SkyTopSceneVision.ReadRound(frame.Text);
                var inBattle = clear || HasBattleHud(frame) || round is not null || SkyTopSceneVision.ReadBattleAi(pixels) is not null;
                if (!inBattle)
                {
                    if (!previousRoundCompleted || ShuraSceneVision.HasTownEntry(frame) || Unique(frame, text => text == "助理") is not null)
                    { await EnterAsync(map, difficulty, token).ConfigureAwait(false); return; }
                    await Task.Delay(150, token).ConfigureAwait(false);
                    continue;
                }
                var activeWave = round is { } active && active.Finished < active.Total;
                if (progress.RoundClearConfirmed && !SkyTopSceneVision.HasBlockingPanel(pixels))
                {
                    if (activeWave || BossHealthVision.IsVisible(pixels)) progress.RoundClearConfirmed = false;
                    else clear = true;
                }
                if (previousRoundCompleted && clear) { await ReplayAsync(token).ConfigureAwait(false); return; }
                // 上一轮已经记数时，只有未清完的波次能证明重玩已切入新战场；一帧漏读通关栏不能让旧轮再计一次。
                if (!previousRoundCompleted || activeWave)
                { context.Stage("沿用已完成次数，继续当前关卡"); return; }
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            throw new InvalidOperationException("未确认重玩是否切换到下一轮，保留已完成次数和窗口。");
        }

        /// <summary>接管未退出的材料关卡时先回城镇，才能运行本轮的官方辅助脚本。</summary>
        public async Task ExitBeforePreparationAsync()
        {
            var frame = await context.ReadAsync(Full).ConfigureAwait(false);
            if (!HasBattleHud(frame) && SkyTopSceneVision.ReadRound(frame.Text) is null && !SkyTopSceneVision.HasClearBanner(frame.Text)
                && Unique(frame, text => text == "重玩关卡") is null) return;
            await ExitAsync(context.Token).ConfigureAwait(false);
        }
        private (int X, int Y) Entry => CountsPickedMaterials ? CangMuMapEntry : (676, 444);
        // 已满直接跳过，总统依靠游戏拾取；只有进入手动拾取流程才加载掉落图案。
        private SkyTopDropVision.Catalog PickupCatalog => _drops ??= SkyTopDropVision.Load(map,
            FarmsParts ? SkyTopDropVision.PartsPurpose : "daily-materials");
        private SkyTopDropVision.Catalog? _drops;

        private sealed class PickupPositionException(string message) : InvalidOperationException(message);

        /// <summary>进关前读地图限额；苍木道仅在读到的满额覆盖目标难度时跳过。</summary>
        public async Task<bool> SkipFullMapAsync(string map, CancellationToken token)
        {
            if (!vision.SupportsBackgroundHover) return false;
            var initial = await context.ReadAsync(Full).ConfigureAwait(false);
            // 已停在战斗、模式或难度页时沿用原来的接管恢复，不为预检额外退出已打开的页面。
            if (SkyTopSceneVision.ReadRound(initial.Text) is not null
                || initial.Text.Any(line => line.Text is "重玩关卡" or "选择难度")
                || initial.Text.Any(line => line.Bounds.Y is >= 110 and <= 140 && Compact(line.Text) == map)) return false;
            await OpenCityAsync().ConfigureAwait(false);
            _mapPrepared = true;
            context.Stage("检查" + map + "材料");
            try
            {
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    DailyMaterialQuota? quota = null;
                    MaterialQuota? picked = null;
                    try
                    {
                        if (CountsPickedMaterials)
                        {
                            picked = await ReadHoveredQuotaAsync(context, vision, Entry.X, Entry.Y, Full,
                                frame => ReadPickupQuotaAsync(context, vision, frame)).ConfigureAwait(false);
                        }
                        else quota = await ReadHoveredMaterialQuotaAsync(context, vision, Entry.X, Entry.Y, new(390, 300, 300, 105)).ConfigureAwait(false);
                    }
                    catch (ReobserveException)
                    {
                        // 暂停恢复后可能已换页，交回正常进关流程重新定位。
                        _mapPrepared = false;
                        return false;
                    }
                    var pickedFull = picked is not null && IsCangMuMapQuotaFull(picked, DailyPickupLimit);
                    context.Trace("map-quota-read", attempt: attempt,
                        result: picked is not null ? pickedFull ? "full" : "not-full"
                            : quota is null ? "unavailable" : quota.IsFull ? "full" : "not-full");
                    if (picked is not null) return pickedFull;
                    if (quota is not null) return quota.IsFull;
                }
                return false;
            }
            catch (InvalidOperationException error) when (error.Data["ScriptVisionCode"] as string == "background-hover-unavailable")
            {
                context.Trace("map-quota-read", result: "host-unavailable");
                return false;
            }
        }

        public async Task EnterAsync(string map, string difficulty, CancellationToken token)
        {
            progress.RoundClearConfirmed = false;
            var difficultyPoint = SkyTopMenuLayout.Difficulty(difficulty);
            var frame = await context.ReadAsync(Full).ConfigureAwait(false);
            if (SkyTopSceneVision.ReadRound(frame.Text) is not null || Unique(frame, text => text == "重玩关卡") is not null)
            {
                // 异常后重试的是整条刷关语句，旧关卡不能冒充新一轮，也不能在关卡里等待城镇助理。
                context.Stage("准备材料关卡：退出未确认的旧关卡，保留已完成次数");
                await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
                await ConfirmSystemActionAsync(context, "退出关卡").ConfigureAwait(false);
                await WaitForTownAsync(context).ConfigureAwait(false);
                frame = await context.ReadAsync(Full).ConfigureAwait(false);
            }
            // 异常后继续可停在本关模式/难度弹窗；不要在弹窗遮挡时重新等待城镇入口。
            var difficultyOpen = Unique(frame, text => text.Contains("选择难度", StringComparison.Ordinal)) is not null;
            var modeOpen = frame.Text.Any(line => line.Bounds.X is >= 250 and <= 700 && line.Bounds.Y is >= 110 and <= 140 && Compact(line.Text) == map);
            if (!difficultyOpen)
            {
                if (!modeOpen)
                {
                    if (!_mapPrepared) await OpenCityAsync().ConfigureAwait(false);
                    _mapPrepared = false;
                    context.Stage("选择" + map + "关卡");
                    // 天空顶入口在950×600画面固定；详情框会挡住文字，直接点入口，不再等待关卡名OCR。
                    while (true)
                    {
                        await context.CaptureAsync().ConfigureAwait(false);
                        try { await context.ClickAsync(Entry.X, Entry.Y).ConfigureAwait(false); break; }
                        catch (ReobserveException) { }
                    }
                }
                await SelectNormalModeAsync().ConfigureAwait(false);
            }
            // 悬停说明会覆盖难度文字；页面切换已确认后，直接点击固定按钮中央。
            context.Stage("选择难度：" + difficulty, "选择关卡难度");
            while (true)
            {
                await context.CaptureAsync().ConfigureAwait(false);
                try { await context.ClickAsync(difficultyPoint.X, difficultyPoint.Y).ConfigureAwait(false); break; }
                catch (ReobserveException) { }
            }
            token.ThrowIfCancellationRequested();
        }

        /// <summary>后台点击回执不代表页面切换；只有原模式按钮仍在且未见难度页时，才有限重试。</summary>
        private async Task SelectNormalModeAsync()
        {
            var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
            var attempts = 0; var nextClick = TimeSpan.Zero;
            context.Stage("选择正常模式，等待难度页确认");
            while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(20))
            {
                var frame = await context.ReadAsync(new(250, 110, 450, 340)).ConfigureAwait(false);
                if (Unique(frame, text => text.Contains("选择难度", StringComparison.Ordinal)) is not null)
                { context.Trace("normal-mode-confirmed", result: "difficulty-visible"); return; }
                var buttons = await context.ReadAsync(new(260, 140, 440, 140), frame.SnapshotId).ConfigureAwait(false);
                var normal = Unique(buttons, text => Regex.IsMatch(text, @"^正常(?:[0-9]+级)?$", RegexOptions.CultureInvariant));
                var now = elapsed.Elapsed - (context.PausedDuration - pause);
                if (normal is not null && now >= nextClick && attempts < 3)
                {
                    context.Trace("normal-mode-attempt", attempt: attempts + 1);
                    try { await context.ClickAsync(normal.Bounds.X + normal.Bounds.Width / 2, normal.Bounds.Y + normal.Bounds.Height / 2).ConfigureAwait(false); }
                    catch (ReobserveException) { continue; }
                    attempts++; nextClick = now + TimeSpan.FromSeconds(1);
                }
                await Task.Delay(250, context.Token).ConfigureAwait(false);
            }
            context.Trace("normal-mode-timeout", duration: elapsed.ElapsedMilliseconds);
            throw new TimeoutException("正常模式未确认切换到难度页，已保留窗口；可查看脚本运行日志。");
        }

        /// <summary>从城镇打开材料地图，先处理遮住地图的已知面板或结算页。</summary>
        private async Task OpenCityAsync()
        {
            var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
            context.Stage("等待城镇地图入口");
            while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(120))
            {
                var frame = await context.ReadAsync(Full).ConfigureAwait(false);
                if (await RecoverUnexpectedPanelAsync(context, frame, returnToTown: true).ConfigureAwait(false)) continue;
                if (!HasPendingDialog(frame) && Unique(frame, text => text == "助理") is not null)
                {
                    var map = await context.ReadAsync(new(700, 250, 245, 300), frame.SnapshotId).ConfigureAwait(false);
                    var cityName = CountsPickedMaterials ? "绿岛" : "寒光市";
                    var city = Unique(map, text => text == cityName);
                    if (city is not null)
                    {
                        context.Stage("打开" + cityName + "地图");
                        try { await context.ClickAsync(city.Bounds.X + city.Bounds.Width / 2, city.Bounds.Y + city.Bounds.Height / 2).ConfigureAwait(false); return; }
                        catch (ReobserveException) { continue; }
                    }
                }
                await Task.Delay(250, context.Token).ConfigureAwait(false);
            }
            throw new TimeoutException("未找到城市入口，已保留窗口。");
        }

        public async Task<DailyMaterialRoundResult> FightAndCollectAsync(bool checkQuotaWhenEmpty, CancellationToken token)
        {
            var (needsAi, readyBanner) = await WaitForBattleReadyAsync(token).ConfigureAwait(false);
            if (progress.ReplayConfirmationSent)
            {
                progress.ReplayConfirmationSent = false;
                progress.RoundClearConfirmed = false;
            }
            var boss = new BossHealthCompletion();
            (long Revision, TimeSpan Waited)? cangMuExitContinuity = null;
            var cangMuWavesRemaining = false;
            while (true)
            {
                var frame = await context.ReadAsync(Hud).ConfigureAwait(false);
                var round = SkyTopSceneVision.ReadRound(frame.Text);
                var reward = await context.ReadAsync(SkyTopSceneVision.RewardOverlay, frame.SnapshotId).ConfigureAwait(false);
                var banner = readyBanner || SkyTopSceneVision.HasClearBanner(reward.Text);
                var pixels = await ReadPixelsAsync(frame).ConfigureAwait(false);
                var blocked = SkyTopSceneVision.HasBlockingPanel(pixels);
                if (blocked && await RecoverBattlePanelAsync(context, frame.SnapshotId).ConfigureAwait(false))
                {
                    readyBanner = banner;
                    cangMuExitContinuity = null;
                    boss.Interrupt();
                    continue;
                }
                readyBanner = false;
                // 没有抽奖栏时，末波才需要扫出口。优先用共享识别，保留材料原有的末波加普通箭头支持。
                var arrow = !blocked && !banner && round is not null && round.Finished == round.Total
                    ? SkyTopSceneVision.FindBattleExitArrow(pixels) ?? (CountsPickedMaterials ? null : SkyTopSceneVision.FindExitArrow(pixels))
                    : null;
                // 重玩确认后直接识别新截图；快速通关可能跳过初始波数，两轮计时也可能相同。
                context.Stage(round is null ? "观察自动战斗及通关提示" : $"自动战斗 {round.Finished}/{round.Total}");
                var unfinishedWaves = round is null ? cangMuWavesRemaining : round.Finished < round.Total;
                if (CountsPickedMaterials) cangMuWavesRemaining = unfinishedWaves;
                var bossVisible = !blocked && BossHealthVision.IsVisible(pixels);
                // 每日40次抽奖用完后不弹提示。苍木道在无栏时确认连续两帧末波、严格出口且没有首领血条。
                var exitCandidate = SkyTopSceneVision.HasCompletedWavesAndExit(round, arrow, pixels)
                    && (!CountsPickedMaterials || !bossVisible);
                var clearByExit = exitCandidate && (!CountsPickedMaterials || cangMuExitContinuity == context.ObservationContinuity);
                cangMuExitContinuity = CountsPickedMaterials && exitCandidate ? context.ObservationContinuity : null;
                var cleared = banner && !blocked || clearByExit;
                if (!blocked && await RecoverBattleSidebarAsync(context, pixels).ConfigureAwait(false))
                {
                    // 已确认的末波和出口仍有效，关闭侧栏后只刷新拾取画面，避免波次漏字让本轮卡回战斗。
                    if (!cleared) { cangMuExitContinuity = null; boss.Interrupt(); continue; }
                    pixels = (await context.CaptureAsync().ConfigureAwait(false)).Pixels;
                    arrow = null;
                }
                var battleVisible = !blocked && (HasBattleHud(frame) || SkyTopSceneVision.ReadBattleAi(pixels) is not null);
                if (battleVisible && (bossVisible || unfinishedWaves)) progress.RoundClearConfirmed = false;
                var bossCleared = boss.Observe(frame, bossVisible, battleVisible, unfinishedWaves, context.ObservationContinuity);
                if (!cleared && (bossCleared || progress.RoundClearConfirmed && battleVisible && !unfinishedWaves))
                {
                    if (await CanConfirmBossClearAsync(context, frame.SnapshotId).ConfigureAwait(false))
                    {
                        if (await HasBattleTimedOutAsync(context, frame).ConfigureAwait(false)) return DailyMaterialRoundResult.TimedOut;
                        context.Trace("material-battle-evidence", result: bossCleared ? "boss-health-absent" : "retained-round-clear");
                        cleared = true;
                    }
                    else boss.Interrupt();
                }
                if (cleared)
                {
                    // 本轮拾取或重玩之前停止时，较短的抽奖栏可能消失，续跑沿用已经确认的结果。
                    progress.RoundClearConfirmed = true;
                    if (CountsPickedMaterials)
                    {
                        if (banner || clearByExit) context.Trace("material-battle-evidence", result: banner ? "cangmu-clear-banner" : "cangmu-confirmed-exit");
                        return await CollectPickedMaterialsAsync(checkQuotaWhenEmpty, token).ConfigureAwait(false);
                    }
                    if (hasPresident)
                    {
                        // 游戏为本账号所有存档自动拾取和拆解；等待真实时间1秒，不关闭AI或发送走位。
                        context.Stage("有总统：等待约1秒自动拾取");
                        await Task.Delay(1000, token).ConfigureAwait(false);
                        await context.CaptureAsync().ConfigureAwait(false);
                        context.Trace("president-auto-pickup");
                        if (checkQuotaWhenEmpty)
                        {
                            context.Stage($"有总统：第{DailyMaterialFarming.FirstQuotaCheckRound}轮起检查两项每日限额");
                            var quota = await ReadQuotaAsync(token).ConfigureAwait(false);
                            if (quota?.IsFull == true) return DailyMaterialRoundResult.QuotaFull;
                            // 保留已打开的系统页供重玩复用；读取失败也不能借自动拾取后的空屏推断已满。
                        }
                        return DailyMaterialRoundResult.Collected;
                    }
                    context.Stage("通关已确认，整理掉落清单");
                    if (await TidyInventoryIfFullAsync(context).ConfigureAwait(false))
                    {
                        pixels = (await context.CaptureAsync().ConfigureAwait(false)).Pixels;
                        arrow = null;
                    }
                    if (FarmsParts)
                    {
                        try { await CollectAsync(token, pixels).ConfigureAwait(false); }
                        catch (PickupPositionException)
                        {
                            _partsPickupSpeed = null;
                            context.Stage("装备堆位置未确认，重玩天空顶");
                            context.Trace("parts-pickup", result: "position-unconfirmed");
                        }
                        await TidyInventoryIfFullAsync(context).ConfigureAwait(false);
                        await EnsureBattleAiAsync(true).ConfigureAwait(false);
                        return DailyMaterialRoundResult.Collected;
                    }
                    arrow ??= SkyTopSceneVision.FindBattleExitArrow(pixels) ?? SkyTopSceneVision.FindExitArrow(pixels);
                    var initialDrops = SkyTopDropVision.Find(pixels, SkyTopSceneVision.FindPlayer(pixels), arrow, PickupCatalog);
                    context.Trace("initial-drop-check", result: initialDrops.Any(item => item.Required) ? "materials-visible" : "no-materials");
                    // 第10轮起仅首屏无材料才查；有材料先拾取，绝不在拾取结束后追加限额检查。
                    var quotaUnavailable = false;
                    if (checkQuotaWhenEmpty && !initialDrops.Any(item => item.Required))
                    {
                        context.Stage("本轮首屏未见材料，查看两项每日限额");
                        var quota = await ReadQuotaAsync(token).ConfigureAwait(false);
                        if (quota?.IsFull == true) return DailyMaterialRoundResult.QuotaFull;
                        quotaUnavailable = quota is null;
                        await DismissSystemAsync(context).ConfigureAwait(false);
                    }
                    var sawMaterial = await CollectAsync(token).ConfigureAwait(false);
                    await EnsureBattleAiAsync(true).ConfigureAwait(false);
                    if (quotaUnavailable && !sawMaterial) context.Trace("quota-unconfirmed-empty");
                    return quotaUnavailable && !sawMaterial ? DailyMaterialRoundResult.UnconfirmedEmpty : DailyMaterialRoundResult.Collected;
                }
                if (await HasBattleTimedOutAsync(context, frame).ConfigureAwait(false)) return DailyMaterialRoundResult.TimedOut;
                // 首屏可能已经通关，先判通关再决定是否需要开启AI。
                if (needsAi && battleVisible)
                {
                    await EnsureBattleAiAsync(true).ConfigureAwait(false);
                    needsAi = false;
                    continue;
                }
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }

        /// <summary>入关等可用HUD或通关抽奖栏。保留就绪时已经读到的通关提示。</summary>
        private async Task<(bool NeedsAi, bool BannerSeen)> WaitForBattleReadyAsync(CancellationToken token)
        {
            var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
            var limit = TimeSpan.FromSeconds(CountsPickedMaterials ? 120 : 18);
            while (true)
            {
                var scene = await context.CaptureAsync().ConfigureAwait(false);
                var active = elapsed.Elapsed - (context.PausedDuration - pause);
                var state = SkyTopSceneVision.ReadBattleAi(scene.Pixels);
                var blocked = SkyTopSceneVision.HasBlockingPanel(scene.Pixels);
                // 原生点击回执可能早于画面切换；还显示重玩确认框时，底层战场属于旧轮。
                var replayPrompt = false;
                if (progress.ReplayConfirmationSent)
                {
                    var dialog = await context.ReadAsync(new(200, 130, 550, 230), scene.Frame.SnapshotId).ConfigureAwait(false);
                    replayPrompt = HasReplayPrompt(dialog) || HasPendingDialog(dialog);
                }
                if (!replayPrompt && state is { } enabled)
                {
                    if (blocked && await RecoverBattlePanelAsync(context, scene.Frame.SnapshotId).ConfigureAwait(false)) continue;
                    context.Trace("material-battle-ready", duration: (long)active.TotalMilliseconds, result: enabled ? "ai-on" : "ai-off");
                    return (!enabled, false);
                }
                if (!replayPrompt && !blocked && SkyTopSceneVision.HasClearBanner((await context.ReadAsync(
                    SkyTopSceneVision.RewardOverlay, scene.Frame.SnapshotId).ConfigureAwait(false)).Text))
                {
                    context.Trace("material-battle-ready", duration: (long)active.TotalMilliseconds, result: "clear-banner");
                    return (false, true);
                }

                context.Stage($"等待{map}战斗画面加载");
                if (active >= limit)
                {
                    context.Trace("material-battle-load-timeout", duration: (long)active.TotalMilliseconds);
                    throw new TimeoutException($"未识别到{map}战斗画面，已暂停并保留窗口。");
                }
                await Task.Delay(230, token).ConfigureAwait(false);
            }
        }

        /// <summary>N是切换开关：按前读状态，发出一次后只观察结果，避免延迟或恢复时反向切回。</summary>
        private async Task<int> EnsureBattleAiAsync(bool enabled, int riseMilliseconds = 0)
        {
            var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var sent = false; var used = 0;
            while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(3))
            {
                var scene = await context.CaptureAsync().ConfigureAwait(false);
                if (SkyTopSceneVision.HasBlockingPanel(scene.Pixels) && await RecoverBattlePanelAsync(context, scene.Frame.SnapshotId).ConfigureAwait(false)) continue;
                var state = SkyTopSceneVision.ReadBattleAi(scene.Pixels);
                if (state == enabled) { context.Trace("battle-ai-confirmed", result: enabled ? "on" : "off"); return used; }
                context.Stage(enabled ? "确认开启自动战斗" : "通关后关闭自动战斗");
                if (state.HasValue && !sent)
                {
                    try
                    {
                        if (!enabled && riseMilliseconds > 0)
                        {
                            await context.ToggleBattleAiAndRiseAsync(riseMilliseconds).ConfigureAwait(false);
                            used = riseMilliseconds;
                        }
                        else await context.ToggleBattleAiAsync().ConfigureAwait(false);
                        sent = true;
                        elapsed.Restart(); pause = context.PausedDuration;
                        continue;
                    }
                    catch (ReobserveException) { continue; }
                }
                await Task.Delay(150, context.Token).ConfigureAwait(false);
            }
            throw new InvalidOperationException("无法确认自动战斗开关状态，已暂停并保留窗口，不重复切换。");
        }

        /// <summary>先上后右搜索掉落区，途中见到目标即转入当前可见区域的拾取，不强行跑完整条路线。</summary>
        private async Task<bool> CollectAsync(CancellationToken token, ScriptPixels? firstFrame = null)
        {
            var settings = PickupCatalog.Sweep ?? throw new InvalidOperationException("缺少天空顶固定扫取参数，请更新脚本资源。");
            ScriptRect? rememberedArea = null, rememberedExit = null;
            var sawMaterial = false;
            context.Trace("fixed-sweep-start", attempt: 1);
            if (firstFrame is not null && await RecoverBattleSidebarAsync(context, firstFrame).ConfigureAwait(false))
                firstFrame = (await context.CaptureAsync().ConfigureAwait(false)).Pixels;
            var onFirstScreen = FarmsParts && firstFrame is not null && ObservePartsPile(firstFrame, "first-screen");
            var interrupted = onFirstScreen;
            if (onFirstScreen) await EnsureBattleAiAsync(false).ConfigureAwait(false);
            else
            {
                var firstRise = await EnsureBattleAiAsync(false, Math.Min(settings.MaxRiseMilliseconds,
                    Math.Max(50, settings.PulseMilliseconds))).ConfigureAwait(false);
                interrupted = await ReachEdgeAsync('W', settings.MaxRiseMilliseconds, firstRise).ConfigureAwait(false);
                if (!interrupted) interrupted = await ReachEdgeAsync('D', settings.MaxRightMilliseconds, 0).ConfigureAwait(false);
            }
            if (FarmsParts && rememberedArea is null)
            {
                context.Stage("沿顶搜索未见成堆装备，重玩天空顶");
                context.Trace("parts-pickup", result: "no-pile"); return false;
            }
            if (!FarmsParts && (await RemainingAsync(1).ConfigureAwait(false)).Length == 0 && rememberedArea is null)
            {
                context.Stage("当前未见必需材料，结束本轮拾取"); return sawMaterial;
            }
            // 搜索时已记录材料相对出口的位置；一帧漏识别不能抹掉尚未经过的目标区。
            context.Stage(FarmsParts ? "快速扫取装备堆" : interrupted ? "固定路线发现目标，直接拾取可见材料" : "上沿路线后仍见材料，准备补捡可见区域");
            var (speedX, speedY) = await PickupSpeedAsync().ConfigureAwait(false);
            context.Trace("fixed-sweep-calibrated", result: FormattableString.Invariant($"x={speedX:F3};y={speedY:F3}"));
            // 每次只处理新截图中的当前区域，最多三次；重叠物品新显露时继续补捡，不重启整条搜索路线。
            for (var pass = 2; pass <= 4; pass++)
            {
                var (observed, hero, exit) = await GeometryAsync().ConfigureAwait(false);
                var visible = FindVisible(observed);
                var area = (FarmsParts ? SkyTopFixedSweep.PartsPickupArea(visible, hero) : SkyTopFixedSweep.PickupArea(visible))
                    ?? (rememberedArea is { } old && rememberedExit is { } anchor
                    ? Shift(old, exit.X + exit.Width / 2 - anchor.X - anchor.Width / 2,
                        exit.Y + exit.Height / 2 - anchor.Y - anchor.Height / 2) : null);
                if (area is null) return sawMaterial;
                rememberedArea = area; rememberedExit = exit;
                var supplement = SkyTopFixedSweep.Build(hero, settings, speedX, speedY, area.Value, FarmsParts ? 1 : 2.4);
                context.Trace("pickup-area", area, attempt: pass, duration: supplement.Sum(step => (long)step.Milliseconds));
                if (FarmsParts)
                {
                    // 装备堆只扫一次，按键最多三秒；剩余或遮挡的单件留给下一轮。
                    await FollowAsync(supplement, pass, 3000).ConfigureAwait(false);
                    context.Trace("parts-pickup", result: "one-pass");
                    return true;
                }
                if (supplement.Sum(step => step.Milliseconds) > 12000)
                    throw new InvalidOperationException("可见材料补捡路线超出本关范围，已保留窗口，请检查移动校准。");
                await FollowAsync(supplement, pass).ConfigureAwait(false);
                // 每次局部拾取只做右、下、左，不再额外下移或扫第二行；收尾仍复查新显露材料。
                if ((await RemainingAsync(pass).ConfigureAwait(false)).Length == 0)
                {
                    context.Stage("目标区域已扫取，连续复查未见必需材料，拾取完成");
                    context.Trace("pickup-complete", attempt: pass, result: "swept-and-empty"); return sawMaterial;
                }
                // 拾取中也可能装满，先释放容量再走下一次有限补捡；不把满包未捡当作完成。
                await TidyInventoryIfFullAsync(context).ConfigureAwait(false);
                context.Stage("仍有材料显露，继续补捡当前区域");
            }
            throw new InvalidOperationException("三次补捡后仍见材料，已保留窗口，请检查背包或拾取情况。");

            async Task<bool> ReachEdgeAsync(char key, int limit, int used)
            {
                ScriptRect? before = null, oldExit = null;
                var lastMaterialCheck = -360;
                while (true)
                {
                    var frame = await context.CaptureAsync().ConfigureAwait(false);
                    if (SkyTopSceneVision.HasBlockingPanel(frame.Pixels))
                    {
                        if (await RecoverBattlePanelAsync(context, frame.Frame.SnapshotId).ConfigureAwait(false)) continue;
                        throw new InvalidOperationException("游戏面板遮挡边界检测，已保留窗口。");
                    }
                    if (await RecoverBattleSidebarAsync(context, frame.Pixels).ConfigureAwait(false)) continue;
                    var miniPlayer = settings.MiniMap is { } map ? SkyTopMiniMap.FindPlayer(frame.Pixels, map) : null;
                    // 小地图是场景位置，不受抽奖遮挡和镜头跟随影响；有明确黄点时以它为准。
                    bool? miniBoundary = miniPlayer is { } dot && settings.MiniMap is { } bounds
                        ? key == 'W' ? dot.Y <= bounds.Y + 2 : dot.X >= bounds.X + bounds.Width - 3 : null;
                    var hero = SkyTopSceneVision.FindTopEdgePlayer(frame.Pixels); var exit = PickupExit(frame.Pixels);
                    var reached = miniBoundary == true || miniBoundary is null && used > 0 && SkyTopFixedSweep.AtBoundary(before, oldExit, hero, exit, key == 'D');
                    // 按累计移动约每360ms分类一次；首帧和到边时也检查，避免每次短按都做全图匹配。
                    if (used - lastMaterialCheck >= 360 || reached || used >= limit)
                    {
                        lastMaterialCheck = used;
                        if (FarmsParts)
                        {
                            if (ObservePartsPile(frame.Pixels, key.ToString())) return true;
                        }
                        else if (FindRequired(frame) is { Length: > 0 } found)
                        {
                            var player = SkyTopSceneVision.FindPlayer(frame.Pixels);
                            // 人物被抽奖遮住时继续既定上/右搜索，不再靠盲目下移显露人物。
                            if (player is not null && exit is { } visibleExit)
                            {
                                Remember(FindVisible(frame), visibleExit);
                                context.Trace("fixed-route-target", duration: used, textCount: found.Length, result: key.ToString());
                                return true;
                            }
                        }
                    }
                    if (reached)
                    {
                        context.Trace("boundary-confirmed", miniPlayer is { } point ? new(point.X, point.Y, 1, 1) : hero,
                            duration: used, result: key + (miniBoundary == true ? ":mini-yellow" : ":health"));
                        if (key == 'W') context.Trace("fixed-route-visible", textCount: 0, result: "W");
                        return false;
                    }
                    if (used >= limit)
                    {
                        context.Trace("boundary-input-limit", duration: used, result: key.ToString());
                        context.Stage($"{(key == 'W' ? "上移" : "右移")}达到按键上限，按已到达继续");
                        return false;
                    }
                    context.Stage(key == 'W' ? "向上到顶：检测上边界" : "沿顶向右：检测右边界", "固定路线扫取");
                    var milliseconds = Math.Min(settings.PulseMilliseconds, limit - used);
                    try { await context.PulseAsync(key, milliseconds).ConfigureAwait(false); }
                    catch (ReobserveException) { continue; }
                    // 只在松键回执后记录位移起点；恢复或拒绝的输入不消耗移动预算。
                    before = hero; oldExit = exit; used += milliseconds;
                    await Task.Delay(40, token).ConfigureAwait(false);
                }
            }

            async Task FollowAsync(IReadOnlyList<SkyTopFixedSweep.Pulse> route, int pass, int budget = int.MaxValue)
            {
                context.Trace("local-pickup-start", attempt: pass, textCount: route.Count,
                    duration: route.Sum(step => (long)step.Milliseconds));
                for (var index = 0; index < route.Count && budget > 0;)
                {
                    var frame = await context.CaptureAsync().ConfigureAwait(false);
                    if (SkyTopSceneVision.HasBlockingPanel(frame.Pixels))
                    {
                        if (await RecoverBattlePanelAsync(context, frame.Frame.SnapshotId).ConfigureAwait(false)) continue;
                        throw new InvalidOperationException("游戏面板遮挡固定扫取，已保留窗口。");
                    }
                    var step = route[index];
                    var milliseconds = Math.Min(step.Milliseconds, budget);
                    context.Stage($"{(FarmsParts ? "扫取装备堆" : "拾取可见材料")} {index + 1}/{route.Count}", "局部材料拾取");
                    try { await context.PulseAsync(step.Key, milliseconds, step.Second).ConfigureAwait(false); index++; budget -= milliseconds; }
                    catch (ReobserveException) { continue; }
                    await Task.Delay(60, token).ConfigureAwait(false);
                }
            }
            async Task<SkyTopDropVision.Drop[]> RemainingAsync(int pass)
            {
                // 空屏补一帧确认，非空立即返回；一帧动画/天气漏识别不代表材料消失。
                for (var sample = 0; sample < 2; sample++)
                {
                    await Task.Delay(120, token).ConfigureAwait(false);
                    var review = await context.CaptureAsync().ConfigureAwait(false);
                    var visible = FindVisible(review); var found = visible.Where(item => item.Required).ToArray();
                    if (found.Length > 0 && SkyTopSceneVision.FindExitArrow(review.Pixels) is { } exit) Remember(visible, exit);
                    if (found.Length > 0 || sample == 1)
                    {
                        context.Trace("fixed-sweep-review", attempt: pass, textCount: found.Length,
                            result: found.Length > 0 ? "remaining" : "two-empty-frames");
                        // 只记录固定种类、置信度和几何，不写资源包中的任意名称，便于直接定位后续误拾取。
                        foreach (var item in found)
                            context.Trace("pickup-target", item.Bounds, attempt: pass,
                                result: FormattableString.Invariant($"{item.Kind}:{item.Confidence:F3}"));
                        return found;
                    }
                }
                return [];
            }
            void Remember(IReadOnlyList<SkyTopDropVision.Drop> visible, ScriptRect exit)
            {
                if (SkyTopFixedSweep.PickupArea(visible) is not { } area) return;
                rememberedArea = area; rememberedExit = exit;
            }
            bool ObservePartsPile(ScriptPixels pixels, string source)
            {
                var player = SkyTopSceneVision.FindPlayer(pixels);
                var exit = PickupExit(pixels);
                if (player is null || exit is not { } anchor) return false;
                var visible = SkyTopDropVision.Find(pixels, player, anchor, PickupCatalog, sceneHeight: PartsSceneHeight);
                if (SkyTopFixedSweep.PartsPickupArea(visible, player) is not { } area) return false;
                rememberedArea = area; rememberedExit = anchor;
                context.Trace("parts-pile", area, result: source);
                return true;
            }
            ScriptRect? PickupExit(ScriptPixels pixels)
                => SkyTopSceneVision.FindExitArrow(pixels) ?? (FarmsParts ? SkyTopSceneVision.FindBattleExitArrow(pixels) : null);
            static ScriptRect Shift(ScriptRect area, int dx, int dy) => area with { X = area.X + dx, Y = area.Y + dy };
            SkyTopDropVision.Drop[] FindRequired(ScriptSceneFrame scene)
                => FindVisible(scene).Where(item => item.Required).ToArray();
            IReadOnlyList<SkyTopDropVision.Drop> FindVisible(ScriptSceneFrame scene)
            {
                var visible = SkyTopDropVision.Find(scene.Pixels, SkyTopSceneVision.FindPlayer(scene.Pixels),
                    PickupExit(scene.Pixels), PickupCatalog, sceneHeight: FarmsParts ? PartsSceneHeight : 490);
                sawMaterial |= visible.Any(item => item.Required);
                return visible;
            }

            async Task<(double X, double Y)> PickupSpeedAsync()
            {
                if (FarmsParts && _partsPickupSpeed is { } cached) return cached;
                var y = await MeasureAsync(horizontal: false).ConfigureAwait(false);
                var x = await MeasureAsync(horizontal: true).ConfigureAwait(false);
                if (FarmsParts) _partsPickupSpeed = (x, y);
                return (x, y);
            }
            InvalidOperationException UnconfirmedPosition(string message)
                => FarmsParts ? new PickupPositionException(message) : new InvalidOperationException(message);

            async Task<double> MeasureAsync(bool horizontal)
            {
                for (var attempt = 1; attempt <= (FarmsParts ? 2 : 3);)
                {
                    var (_, before, oldExit) = await GeometryAsync().ConfigureAwait(false);
                    // 早停可发生在任意出生点，不能沿用“已在右上角”的S/A校准；短按选择远离最近边界的一侧。
                    var key = horizontal ? before.X < 475 || before.Y < 110 && before.X < 800 ? 'D' : 'A'
                        : before.Y < 250 ? 'S' : 'W';
                    // 短按可能尚未反映到首张截图。先补读同一按键的结果，再延长按键，最后尝试另一侧。
                    if (attempt == 3) key = key switch { 'D' => 'A', 'A' => 'D', 'S' => 'W', _ => 'S' };
                    var milliseconds = attempt == 1 ? 50 : 100;
                    context.Trace("pickup-calibration", before, attempt: attempt, duration: milliseconds, result: key.ToString());
                    try { await context.PulseAsync(key, milliseconds).ConfigureAwait(false); }
                    catch (ReobserveException) { continue; }
                    await Task.Delay(80, token).ConfigureAwait(false);
                    var (_, after, newExit) = await GeometryAsync().ConfigureAwait(false);
                    if (SkyTopFixedSweep.MeasuredSpeed(before, oldExit, after, newExit, key, milliseconds) is { } speed) return speed;
                    await Task.Delay(100, token).ConfigureAwait(false);
                    (_, after, newExit) = await GeometryAsync().ConfigureAwait(false);
                    if (SkyTopFixedSweep.MeasuredSpeed(before, oldExit, after, newExit, key, milliseconds) is { } delayed) return delayed;
                    context.Trace("pickup-calibration-unconfirmed", after, attempt: attempt, result: key.ToString());
                    attempt++;
                }
                throw UnconfirmedPosition($"天空顶{(horizontal ? "横向" : "纵向")}校准三次仍未确认移动，已暂停并保留窗口。");
            }
            async Task<(ScriptSceneFrame Frame, ScriptRect Hero, ScriptRect Exit)> GeometryAsync()
            {
                var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
                while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(FarmsParts ? 1 : 8))
                {
                    var scene = await context.CaptureAsync().ConfigureAwait(false);
                    if (SkyTopSceneVision.HasBlockingPanel(scene.Pixels))
                    {
                        if (await RecoverBattlePanelAsync(context, scene.Frame.SnapshotId).ConfigureAwait(false)) continue;
                        throw new InvalidOperationException("游戏面板遮挡战场，已保留窗口。");
                    }
                    if (await RecoverBattleSidebarAsync(context, scene.Pixels).ConfigureAwait(false)) continue;
                    var player = SkyTopSceneVision.FindPlayer(scene.Pixels); var arrow = PickupExit(scene.Pixels);
                    if (player is { } found && arrow is { } anchor) return (scene, found, anchor);
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
                throw UnconfirmedPosition("固定扫取未能定位人物和出口，已暂停并保留窗口。");
            }
        }

        private async Task<DailyMaterialQuota?> ReadQuotaAsync(CancellationToken token)
        {
            await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                DailyMaterialQuota? quota;
                // 与进关预检共用后台坐标和租约清理；弹层向底部展开，读取区域须覆盖图鉴末行。
                try { quota = await ReadHoveredMaterialQuotaAsync(context, vision, 160, 488, new(0, 0, 600, 600)).ConfigureAwait(false); }
                catch (ReobserveException) { continue; }
                catch (InvalidOperationException error) when (error.Data["ScriptVisionCode"] as string == "background-hover-unavailable")
                {
                    // 旧宿主不能提供窗口内坐标时继续原刷取，不借当前真实鼠标位置认定已满。
                    context.Trace("quota-read", attempt: attempt, result: "host-unavailable");
                    break;
                }
                context.Trace("quota-read", attempt: attempt, result: quota is null ? "unavailable" : quota.IsFull ? "full" : "not-full");
                if (quota is null) { await Task.Delay(150, token).ConfigureAwait(false); continue; }
                context.Stage($"宝石 {quota.Gems.Collected}/{quota.Gems.Limit}；冥王图鉴 {quota.Codex.Collected}/{quota.Codex.Limit}");
                return quota;
            }
            context.Stage(hasPresident ? "限额暂未读出，继续自动拾取刷关，不以空屏推断已满"
                : "限额暂未读出，继续搜索材料，不以空屏推断已满");
            return null;
        }

        public async Task ReplayAsync(CancellationToken token)
        {
            await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
            await ConfirmSystemActionAsync(context, "重玩关卡", RecordReplayConfirmation).ConfigureAwait(false);
            context.Trace("replay-confirmed");
            context.Stage("观察自动战斗及通关提示");
            token.ThrowIfCancellationRequested();
        }

        private void RecordReplayConfirmation(bool sent) => progress.ReplayConfirmationSent = sent;

        private static bool HasReplayPrompt(ScriptVisionFrame frame)
            => frame.Text.Any(line => line.Bounds.X >= SystemActionPrompt.X && line.Bounds.X < SystemActionPrompt.X + SystemActionPrompt.Width
                && line.Bounds.Y >= SystemActionPrompt.Y && line.Bounds.Y < SystemActionPrompt.Y + SystemActionPrompt.Height
                && Compact(line.Text).Contains("重玩关卡", StringComparison.Ordinal));

        public async Task ExitAsync(CancellationToken token)
        {
            // 停在退出回执附近时可能已经回城；恢复只确认收尾，不能再打开系统误操作。
            var frame = await context.ReadAsync(Full).ConfigureAwait(false);
            if (Unique(frame, text => text == "助理") is not null && !SkyTopSceneVision.HasClearBanner(frame.Text)) return;
            await OpenSystemAsync(context, knownBattle: true).ConfigureAwait(false);
            await ConfirmSystemActionAsync(context, "退出关卡").ConfigureAwait(false);
            await WaitForTownAsync(context).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        private Task<ScriptPixels> ReadPixelsAsync(ScriptVisionFrame frame)
            => vision.PixelsAsync(context.Target!, Full, frame.SnapshotId, context.Token);
    }
}
