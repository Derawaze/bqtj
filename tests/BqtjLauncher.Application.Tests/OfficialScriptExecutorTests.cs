using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using BqtjLauncher.Domain;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>官方流程使用合成菜单/像素，验证实际执行器选档、保存观察与确认退出，不读取用户游戏。</summary>
public sealed class OfficialScriptExecutorTests
{
    private static readonly System.Text.Json.JsonSerializerOptions TraceJsonOptions = new()
    { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] ExpectedActions = ["读取存档", "存档8", "助理", "日常操作复制", "运行", "确定运行", "收起日常侧栏", "退出存档", "确定退出"];
    private static readonly string[] SidebarExitActions = ["收起日常侧栏", "退出存档", "确定退出"];
    private static readonly string[] TakeoverActions = ["系统", "退出存档", "确定退出"];
    private static readonly string[] FailedEntryActions = ["读取存档", "存档5"];
    private static readonly string[] OneRoundActions = ["寒光市", "天空顶", "正常", "地狱四", "关卡系统", "退出关卡", "确定退出关卡", "关闭评价"];
    private static readonly string[] RetryRoundActions = ["关卡系统", "退出关卡", "确定退出关卡", "关闭评价", "寒光市", "天空顶", "正常", "地狱四"];
    private static readonly bool[] CompletedAiChanges = [false, true];

    [Theory]
    [InlineData("编辑中1行", "《脚本6》", true)]
    [InlineData("编辑中1行", "脚本6#", false)]
    [InlineData("编辑中2行", "《脚本6》", false)]
    [InlineData("编辑中1行", "《个人日常》", false)]
    public void AuxiliaryEditorOnlyReplacesTheConfirmedOneLineDefaultDraft(string counter, string title, bool canReplace)
    {
        var frame = new ScriptVisionFrame(1, 0, [
            new(counter, new(304, 86, 70, 17), .99),
            new(title, new(341, 125, 53, 17), .91)
        ]);
        Assert.Equal(canReplace, OfficialScriptExecutor.FindBlankMaterialDraftTitle(frame) is not null);
    }

    [Fact]
    public void AuxiliaryEditorCanSaveWithTheFullPresetWhenTheLineCountDigitIsMissing()
    {
        // 行数漏读且分隔逗号读成句号时，仍可按顺序确认五条指令。
        ScriptText[] visible = [
            new("编辑中行", new(304, 86, 70, 17), .99),
            new("辅助刷材料脚本》", new(343, 126, 104, 14), .91),
            new("购买，龙首，纪念币.1", new(338, 147, 113, 17), .91),
            new("切换P1,小白", new(339, 168, 69, 17), .91),
            new("上装备.p1.龙首", new(340, 191, 87, 17), .91),
            new("上装备，p1.远视镜", new(339, 213, 98, 17), .91),
            new("上装备，p1.超远视镜", new(340, 234, 112, 17), .91)
        ];
        Assert.NotNull(OfficialScriptExecutor.FindMaterialPresetTitle(new(1, 0, visible)));
        Assert.Null(OfficialScriptExecutor.FindMaterialPresetTitle(new(2, 0, visible[..^1])));
        var last = visible[^1];
        visible[^1] = visible[^2] with { Bounds = last.Bounds };
        visible[^2] = last with { Bounds = visible[^2].Bounds };
        Assert.Null(OfficialScriptExecutor.FindMaterialPresetTitle(new(3, 0, visible)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetainedMaterialCheckpointUsesCurrentBattleAndOnlyExitsAtTheRemainingTarget(bool savedClear)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-material-checkpoint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构续刷")).Id))!;
            var progress = new DailyMaterialFarmProgress
            {
                Completed = 2,
                NextQuotaCheck = 10,
                Phase = DailyMaterialFarmPhase.Battle,
                SessionId = session.Id,
                RoundClearConfirmed = savedClear
            };
            var vision = new MenuVision { State = "battle", FarmMode = "正常", HideAllArrows = savedClear };
            var trace = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await new OfficialScriptExecutor(vision, trace: trace.Add).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 3, true) { Progress = progress }, (_, _) => { }, timeout.Token);
            Assert.Equal(3, progress.Completed); Assert.Equal(DailyMaterialFarmPhase.Complete, progress.Phase);
            Assert.DoesNotContain("寒光市", vision.Actions); Assert.DoesNotContain("地狱四", vision.Actions);
            Assert.Single(vision.Actions, action => action == "退出关卡"); Assert.Equal("world", vision.State);
            Assert.Equal(savedClear, trace.Any(item => item.Event == "material-battle-evidence" && item.Result == "retained-round-clear"));
            Assert.Single(trace, item => item.Event == "president-auto-pickup");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("full", true)]
    [InlineData("partial", false)]
    [InlineData("blue", false)]
    [InlineData("missing", false)]
    [InlineData("old-host", false)]
    [InlineData("old-component", false)]
    public async Task MapQuotaSkipsEntryOnlyWhenBothCountersAreFullAndGreen(string quotaState, bool skip)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-map-quota-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构地图预检")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                SupportsBackgroundHover = quotaState != "old-component",
                SupportsTextInput = skip,
                MapQuotaState = quotaState
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal(skip ? "city" : "world", vision.State);
            Assert.Equal(skip, vision.LevelClick is null);
            Assert.Equal(quotaState == "old-component" ? 0 : quotaState == "missing" ? 2 : 1, vision.MapQuotaReads);
            Assert.Equal(quotaState == "old-component" ? 0 : quotaState == "missing" ? 2 : 1, vision.MapQuotaClears);
            Assert.Equal(1, vision.Actions.Count(action => action == "寒光市"));
            if (skip) { Assert.Equal(0, vision.BattleFrames); Assert.Equal(0, vision.Movements); }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SkyTopRunsTheHelperBeforeManualPickupRunsOnly(bool hasPresident, bool precheck)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-sky-top-helper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构天空顶辅助")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                SupportsTextInput = true,
                DailyNames = [MaterialPreparationScript.Name],
                SupportsBackgroundHover = precheck,
                MapQuotaState = "partial",
                OnDifficultySelected = stop.Cancel
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1, hasPresident), (_, _) => { }, stop.Token));
            Assert.Contains("地狱四", vision.Actions);
            if (hasPresident) Assert.DoesNotContain("确定运行", vision.Actions);
            else
            {
                Assert.Contains(MaterialPreparationScript.Name, vision.Actions);
                Assert.InRange(vision.Actions.IndexOf("确定运行"), 0, vision.Actions.IndexOf("地狱四") - 1);
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedMapPreflightClearsHoverAndDoesNotEnter(bool uncertain)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-map-quota-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构预检中断")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                SupportsBackgroundHover = true,
                MapQuotaState = uncertain ? "uncertain" : "full",
                OnMapQuotaRead = uncertain ? null : () => stop.Cancel()
            };
            var run = new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, stop.Token);
            if (uncertain) await Assert.ThrowsAsync<InvalidOperationException>(() => run);
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Null(vision.LevelClick); Assert.Equal(1, vision.MapQuotaClears);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PresidentWaitsForAutomaticPickupWithoutMovementOrDismantling(bool fillQuota)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-president-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构总统刷取")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                ReplayHud = ["7/7 01:35"],
                QuotaFull = true,
                RoundTenHasMaterial = true,
                BagFull = true
            };
            var trace = new List<ScriptTraceEvent>();
            var elapsed = Stopwatch.StartNew();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await new OfficialScriptExecutor(vision, trace: trace.Add).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", fillQuota ? null : 2, true), (_, _) => { }, stop.Token);
            var rounds = fillQuota ? 10 : 2;
            Assert.InRange(elapsed.Elapsed.TotalSeconds, rounds, 25);
            Assert.Equal(rounds - 1, vision.Replays); Assert.Equal("world", vision.State);
            Assert.Equal(fillQuota ? 1 : 0, vision.QuotaReads);
            Assert.Equal(0, vision.Movements); Assert.Empty(vision.InventoryActions);
            Assert.DoesNotContain(false, vision.AiChanges);
            Assert.Equal(rounds, trace.Count(item => item.Event == "president-auto-pickup"));
            Assert.DoesNotContain(trace, item => item.Event is "initial-drop-check" or "fixed-sweep-start" or "inventory-full");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task BlueQuotaDigitsAreReadSeparatelyFromTheSameSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-blue-quota-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构蓝色计数")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                ReplayHud = ["7/7 01:35"],
                SplitQuotaDigits = true
            };
            var events = new List<ScriptTraceEvent>();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision, trace: item =>
            {
                events.Add(item);
                if (item.Event == "quota-read" && item.Result == "not-full") stop.Cancel();
            }).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null), (_, _) => { }, stop.Token));
            Assert.Contains(events, item => item.Event == "quota-read" && item.Result == "not-full");
            Assert.Single(vision.CounterSnapshots); Assert.True(vision.CounterSnapshots[0] > 0);
            Assert.Equal(vision.LastQuotaSnapshot, vision.CounterSnapshots[0]);
            Assert.Equal(9, vision.Replays);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayUsesFixedButtonsWhenTheMenuLabelIsHidden(bool settingsOtherTab)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-fixed-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构固定重玩")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                ReplayHud = ["7/7 01:35"],
                HideReplayLabel = true,
                StartSettingsOnDisplay = settingsOtherTab
            };
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 2), (_, _) => { }, stop.Token);
            Assert.Equal(1, vision.Replays); Assert.Equal("world", vision.State);
            Assert.Equal((470, 309), vision.ReplayPoint); Assert.Equal((420, 315), vision.ReplayConfirmPoint);
            Assert.Equal(settingsOtherTab ? 1 : 0, vision.SystemTabSelections);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InventoryDialogsUseTheirFixedButtonsWithoutReadingTheirLabels(bool labelsHidden)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-fixed-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构固定拆解")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                BagFull = true,
                ActualInventoryResult = true,
                HideInventoryDialogText = labelsHidden
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal("world", vision.State); Assert.Equal(0, vision.InventoryDialogOcrReads);
            Assert.Equal(new (int X, int Y)[] { (420, 315), (475, 315), (420, 315), (475, 315) }, vision.InventoryDialogClicks);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AFullBagIsTidiedBeforePickupAndOnlyFullGenesAreDecomposed(bool genesFull, bool nothingToDismantle)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构满包整理")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                BagFull = true,
                GenesFull = genesFull,
                NothingToDismantle = nothingToDismantle,
                DelayedInventoryResult = true
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            var expected = new List<string> { "打开背包", "武器", "一键拆解武器", "确认拆解武器", "确认武器结果",
                "装备", "一键拆解装备", "确认拆解装备", "确认装备结果" };
            if (genesFull) expected.AddRange(["基因体", "一键分解", "确认分解"]);
            expected.Add("关闭背包");
            Assert.Equal(expected, vision.InventoryActions);
            Assert.True(vision.TidiedBeforeMovement); Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InventoryTooltipsAreClearedBeforeReadingOrClickingTheControls(bool genesFull)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-inventory-tooltip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构悬停整理")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                BagFull = true,
                GenesFull = genesFull,
                InventoryTooltips = true
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal("world", vision.State); Assert.True(vision.BagTidied); Assert.True(vision.TidiedBeforeMovement);
            Assert.Equal(2, vision.InventoryActions.Count(item => item.StartsWith("一键拆解", StringComparison.Ordinal)));
            Assert.Equal(genesFull ? 1 : 0, vision.InventoryActions.Count(item => item == "一键分解"));
            Assert.NotEmpty(vision.InventoryHoverPoints);
            Assert.All(vision.InventoryHoverPoints, point => Assert.Equal((720, 32), point));
            Assert.Equal(0, vision.QuotaReads);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AnUnknownDismantleResultDoesNotConfirmAgainOrReplay()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-inventory-result-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构拆解异常")).Id))!;
            var vision = new MenuVision { State = "world", FarmMode = "正常", BagFull = true, UnknownDismantleResult = true };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Equal("inventory-weapon-result", vision.State); Assert.Equal(0, vision.Replays);
            Assert.Equal(1, vision.InventoryActions.Count(value => value == "确认拆解武器"));
            Assert.DoesNotContain("确认武器结果", vision.InventoryActions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task PostBattleQuotaUsesBackgroundCoordinatesAndClearsTheLease(bool president, bool full)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-battle-quota-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构战后限额")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                SupportsBackgroundHover = true,
                MapQuotaState = "partial",
                QuotaFull = full,
                SplitQuotaDigits = true,
                ReplayHud = ["7/7 01:35"]
            };
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var run = new OfficialScriptExecutor(vision, trace: item =>
            {
                if (!full && item.Event == "quota-read" && item.Result == "not-full") stop.Cancel();
            }).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null, president), (_, _) => { }, stop.Token);
            if (full) await run;
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Equal(1, vision.BackgroundBattleQuotaReads);
            Assert.Equal(1, vision.BattleQuotaClears);
            Assert.Equal(0, vision.LegacyBattleQuotaReads);
            Assert.Equal(9, vision.Replays); Assert.Equal(full ? "world" : "battle-system", vision.State);
            Assert.Single(vision.CounterSnapshots);
            Assert.Equal(vision.LastQuotaSnapshot, vision.CounterSnapshots[0]);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableBattleQuotaDoesNotUseLegacyHoverOrClaimFull(bool oldHost)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-battle-quota-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构限额缺失")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                SupportsBackgroundHover = true,
                MapQuotaState = "partial",
                ReplayHud = ["7/7 01:35"],
                HoverAppearsAfter = int.MaxValue,
                BattleHoverFailure = oldHost ? "background-hover-unavailable" : null
            };
            var events = new List<ScriptTraceEvent>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision, trace: item =>
            {
                events.Add(item);
                if (item.Event == "quota-read" && (oldHost || item.Attempt == 4)) stop.Cancel();
            }).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null), (_, _) => { }, stop.Token));
            Assert.Equal(oldHost ? 1 : 4, vision.BackgroundBattleQuotaReads);
            Assert.Equal(vision.BackgroundBattleQuotaReads, vision.BattleQuotaClears);
            Assert.Equal(0, vision.LegacyBattleQuotaReads); Assert.Equal(9, vision.Replays);
            Assert.DoesNotContain(events, item => item.Event == "quota-read" && item.Result == "full");
            Assert.Equal("battle-system", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedBattleQuotaClearsHoverAndPreservesTheBattle(bool uncertain)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-battle-quota-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构限额中断")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                SupportsBackgroundHover = true,
                MapQuotaState = "partial",
                ReplayHud = ["7/7 01:35"],
                BattleHoverFailure = uncertain ? "input-uncertain" : null,
                OnBattleQuotaRead = uncertain ? null : () => stop.Cancel()
            };
            var run = new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", null), (_, _) => { }, stop.Token);
            if (uncertain) await Assert.ThrowsAsync<InvalidOperationException>(() => run);
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Equal(1, vision.BackgroundBattleQuotaReads); Assert.Equal(1, vision.BattleQuotaClears);
            Assert.Equal(0, vision.LegacyBattleQuotaReads); Assert.Equal(9, vision.Replays);
            Assert.Equal("battle-system", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuotaReadingRefreshesTheBackgroundHoverWhenTheFirstMessagesDoNotOpenIt(bool hideLabel)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-quota-hover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构后台悬停")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                QuotaFull = true,
                ReplayHud = ["7/7 01:35"],
                HoverAppearsAfter = 3,
                HideQuotaLabel = hideLabel
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null), (_, _) => { }, timeout.Token);
            Assert.Equal(3, vision.QuotaReads); Assert.Equal(9, vision.Replays); Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ThreeUnreadableEmptyRoundsDoNotExitOrClaimBothCountersAreFull()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-quota-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构限额保底")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                ReplayHud = ["7/7 01:35"],
                HoverAppearsAfter = int.MaxValue
            };
            var events = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision, trace: item =>
            {
                events.Add(item);
                if (events.Count(entry => entry.Event == "quota-unconfirmed-empty") == 3) timeout.Cancel();
            }).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null), (_, _) => { }, timeout.Token));
            Assert.Equal(11, vision.Replays); Assert.Equal(12, vision.QuotaReads); Assert.Equal("battle", vision.State);
            Assert.Equal(3, events.Count(item => item.Event == "quota-unconfirmed-empty"));
            Assert.DoesNotContain(events, item => item.Event == "farming-fallback");
            Assert.DoesNotContain(events, item => item.Event == "quota-read" && item.Result == "full");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("简单", 370, 182)]
    [InlineData("超难", 584, 237)]
    [InlineData("神难", 370, 292)]
    [InlineData("炼狱", 584, 292)]
    [InlineData("地狱三", 370, 402)]
    [InlineData("地狱四", 584, 402)]
    public async Task DifficultySelectionUsesTheFixedButtonWhenItsTextIsCovered(string difficulty, int x, int y)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-difficulty-tooltip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构难度遮挡")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                DifficultyTooltipCoversLabels = true
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", difficulty, 1), (_, _) => { }, timeout.Token);
            Assert.Equal<(int X, int Y)?>((x, y), vision.DifficultyClick);
            Assert.Equal(0, vision.DifficultyLabelReads);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task EarlyPickupHandlesAnEdgeAFlickeringReadAndNewlyExposedMaterial(bool leftEdge, bool flicker, bool second)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-pickup-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构拾取复查")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                VisibleMaterialDuringRise = true,
                StartAtLeftEdge = leftEdge,
                FlickerFirstPickupReview = flicker,
                ExposeSecondMaterial = second
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.True(vision.EarlyMaterialCollected, "识别暂时消失不能代替实际走到材料附近。");
            if (second) Assert.True(vision.SecondMaterialCollected, "补捡后新显露的同堆材料仍需处理，不能立即暂停。");
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task SkyTopPartsPicksTheFirstScreenPileOrRestartsAfterOneSearch(bool hasPile, int sidebarClicksToClose)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-parts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构天空顶零件")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PartsPile = hasPile,
                BattleSidebarClicksToClose = sidebarClicksToClose,
                SupportsBackgroundHover = true,
                MapQuotaState = "full",
                BagFull = hasPile
            };
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var trace = new List<ScriptTraceEvent>();
            var options = DailyMaterialFarmOptions.Parse("天空顶", "地狱四", "-1") with { Progress = new() };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision, trace: trace.Add)
                .FarmDailyMaterialsAsync(session, options, (stage, _) =>
                {
                    if (stage == "重玩关卡并确认") stop.Cancel();
                }, stop.Token));

            Assert.Equal(DailyMaterialFarmPhase.Replay, options.Progress.Phase);
            Assert.Equal(1, options.Progress.Completed);
            Assert.Equal(0, vision.MapQuotaReads);
            Assert.Equal(0, vision.QuotaReads);
            Assert.Equal(hasPile, vision.BagTidied);
            Assert.Equal(sidebarClicksToClose, vision.BattleSidebarClicks);
            Assert.Equal(hasPile ? 0 : 1, vision.CombinedAiRiseCount);
            Assert.Contains(trace, entry => entry.Event == "parts-pickup" && entry.Result == (hasPile ? "one-pass" : "no-pile"));
            Assert.Equal(hasPile, trace.Any(entry => entry.Event == "parts-pile" && entry.Result == "first-screen"));
            Assert.True(vision.TidiedBeforeMovement);
            Assert.True(vision.AiEnabled);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(10750, true, false)]
    [InlineData(0, false, false)]
    [InlineData(0, false, true)]
    public async Task SkyTopStartsAsSoonAsTheBattleIsReadyAndOnlyEnablesAiInAnActiveFight(
        int loadMilliseconds, bool aiInitiallyOn, bool mustEnable)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-fast-battle-start-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构入关准备")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                BattleLoadMilliseconds = loadMilliseconds,
                AiEnabled = aiInitiallyOn,
                ShowRewardBanner = true,
                ShowRewardOnlyWithAi = mustEnable,
                BattleWaveText = "1/7 00:12",
                HideAllArrows = true
            };
            var trace = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(19));
            await new OfficialScriptExecutor(vision, trace: trace.Add).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1, true), (_, _) => { }, timeout.Token);

            Assert.Equal(mustEnable ? [true] : Array.Empty<bool>(), vision.AiChanges);
            Assert.Equal("world", vision.State);
            Assert.Single(trace, entry => entry.Event == "president-auto-pickup");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PickupContinuesWhenTheFirstCalibrationFrameShowsNoMovement(bool firstPressDropped)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-pickup-calibration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构移动校准")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                VisibleMaterialDuringRise = true,
                FirstCalibrationPressDropped = firstPressDropped,
                FirstCalibrationFrameDelayed = !firstPressDropped
            };
            var trace = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await new OfficialScriptExecutor(vision, trace: trace.Add)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);

            long?[] expectedPresses = firstPressDropped ? [50, 100] : [50];
            Assert.Equal(expectedPresses, trace.Where(item => item.Event == "pickup-calibration" && item.Result == "S")
                .Select(item => item.DurationMs));
            Assert.True(vision.EarlyMaterialCollected);
            Assert.Equal(0, vision.Replays);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AHiddenPlayerContinuesTheUpperSearchInsteadOfBlindlyMovingDown()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-covered-pickup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构遮挡拾取")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                VisibleMaterialDuringRise = true,
                HideHealthUntilRight = true,
                ShowYellowMapDot = true
            };
            var stages = new List<string>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (stage, _) => stages.Add(stage), timeout.Token);
            Assert.True(vision.EarlyMaterialCollected);
            Assert.DoesNotContain(stages, stage => stage.Contains("显露人物", StringComparison.Ordinal));
            var right = vision.MovementKeys.IndexOf('D');
            Assert.True(right > 0); Assert.All(vision.MovementKeys.Take(right), key => Assert.Equal('W', key));
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AVisibleMaterialInterruptsTheFixedRouteAndIsCollectedImmediately()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-early-pickup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构提前拾取")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                VisibleMaterialDuringRise = true
            };
            var trace = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await new OfficialScriptExecutor(vision, trace: trace.Add).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal(180, vision.MovementDurations.TakeWhile((_, index) => vision.MovementKeys[index] == 'W').Sum());
            Assert.Contains(trace, item => item.Event == "fixed-route-target" && item.Result == "W");
            Assert.True(vision.EarlyMaterialCollected);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SkyTopEntryUsesItsFixedPositionWithoutReadingTheLevelTitle()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-map-tooltip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构地图悬停")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                MapTooltipCoversTitle = true
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal(0, vision.MapTooltipDismissals);
            Assert.Equal(0, vision.MapTitleReads);
            Assert.Equal<(int X, int Y)?>((676, 444), vision.LevelClick);
            Assert.Equal(OneRoundActions, vision.Actions);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ALevelBarAfterTheAiToggleDoesNotBlockTheFirstRise()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-ai-level-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构AI血条遮挡")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                LevelBarAfterAiOff = true,
                ShowYellowMapDot = true
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal(CompletedAiChanges, vision.AiChanges);
            Assert.Equal(1, vision.CombinedAiRiseCount);
            Assert.Contains('D', vision.MovementKeys);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HiddenHealthUsesYellowMapDotOrFinishesAtTheInputLimit(bool showYellow)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-mini-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构黄点边界")).Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                CornerMaterial = true,
                HidePickupHealth = true,
                ShowYellowMapDot = showYellow
            };
            var trace = new List<ScriptTraceEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await new OfficialScriptExecutor(vision, trace: trace.Add).FarmDailyMaterialsAsync(session,
                new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            var right = vision.MovementKeys.IndexOf('D');
            var rise = vision.MovementDurations.Take(right).Sum();
            Assert.InRange(rise, 1, 1200);
            if (!showYellow) Assert.Equal(1200, rise);
            Assert.Equal(1, vision.CombinedAiRiseCount);
            Assert.Contains(trace, item => item.Event == (showYellow ? "boundary-confirmed" : "boundary-input-limit"));
            Assert.True(vision.CornerMaterialCollected); Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PauseAfterCombinedFirstRiseReobservesBeforeContinuing()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-sweep-pause-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构扫取暂停")).Id))!;
            var control = new ScriptRunControl(); var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                OnInitialSweepObservation = () => { control.Pause(); paused.TrySetResult(); }
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var running = new OfficialScriptExecutor(vision).ForRun(control)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            await paused.Task.WaitAsync(timeout.Token); Assert.Equal(1, vision.Movements);
            control.Resume(); await running;
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task OnlyAnEmptyFirstScreenFromRoundTenCanOpenTheQuotaPanel(bool materialsVisible, bool quotaFull)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-quota-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构十轮检查")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                QuotaFull = quotaFull,
                ReplayHud = ["7/7 01:35"],
                RoundTenHasMaterial = materialsVisible
            };
            if (materialsVisible || !quotaFull) vision.MovementObserved = () => { if (vision.Replays == 9) cancel.Cancel(); };
            var run = new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", null), (_, _) => { }, cancel.Token);
            if (materialsVisible || !quotaFull) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            else await run;
            Assert.Equal(9, vision.Replays);
            Assert.Equal(materialsVisible ? 0 : 1, vision.QuotaReads);
            Assert.Equal(materialsVisible || !quotaFull ? "battle" : "world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("vision")]
    [InlineData("capture")]
    [InlineData("controller-connect")]
    [InlineData("recognition")]
    public async Task FirstObservationFailureReconnectsOnceThenReadsAllEightSaves(string code)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-first-observation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构首次识别")).Id))!;
            var vision = new MenuVision { FailureReads = [1], FailureCode = code };
            var trace = new List<ScriptTraceEvent>();
            var saves = await new OfficialScriptExecutor(vision, trace: trace.Add).ReadSavesAsync(session, _ => { }, default);
            Assert.Equal(8, saves.Count);
            Assert.Equal(1, vision.Releases);
            Assert.Equal("读取存档", Assert.Single(vision.Actions));
            Assert.Equal(code, Assert.Single(trace, entry => entry.Event == "initial-observation-retry").Result);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistentOrLaterObservationFailureIsNotRepeatedIndefinitely(bool initial)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-observation-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构观察中断")).Id))!;
            var vision = new MenuVision { FailureReads = initial ? [1, 2, 3] : [2] };
            await Assert.ThrowsAsync<InvalidOperationException>(() => new OfficialScriptExecutor(vision).ReadSavesAsync(session, _ => { }, default));
            Assert.Equal(2, vision.ReadCount);
            Assert.Equal(initial ? 1 : 0, vision.Releases);
            Assert.Empty(vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("胜利")]
    [InlineData("失败")]
    public async Task MaterialBattleTimeoutUsesSystemExitThenReentersTheSameDifficulty(string resultTitle)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-battle-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构战斗时限")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var entries = 0;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                HideAllArrows = true,
                BattleWaveText = "1/7 52:05",
                ExitResultTitle = resultTitle,
                OnDifficultySelected = () => { if (++entries == 2) stop.Cancel(); }
            };
            var stages = new List<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱三", 1), (stage, _) => stages.Add(stage), stop.Token));
            Assert.Equal(2, entries); Assert.Equal(0, vision.Replays);
            Assert.Equal(2, vision.Actions.Count(action => action == "天空顶"));
            Assert.Contains("退出关卡", vision.Actions); Assert.Contains("确定退出关卡", vision.Actions);
            Assert.Contains(stages, stage => stage.Contains("超过30分钟", StringComparison.Ordinal));
            Assert.DoesNotContain(stages, stage => stage.StartsWith("已完成1次", StringComparison.Ordinal));
            Assert.Equal(SkyTopMenuLayout.Difficulty("地狱三"), vision.DifficultyClick);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 4)]
    public async Task CangMuClearsWithTheBannerOrAConfirmedExitAfterTheDrawLimit(bool showBanner, bool missingSecondArrow, int expectedFrame)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-cangmu-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构苍木道")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var vision = new MenuVision
            {
                State = "battle",
                FarmMode = "正常",
                SupportsBackgroundHover = true,
                BattleWaveText = showBanner ? "9/10 00:07" : "10/10 00:07",
                ShowRewardBanner = showBanner,
                HideAllArrows = showBanner,
                VerifiedExitArrow = !showBanner,
                MissingSecondArrow = missingSecondArrow,
                OnAiToggle = stop.Cancel
            };
            var progress = new DailyMaterialFarmProgress { SessionId = session.Id, Phase = DailyMaterialFarmPhase.Battle };
            var options = new DailyMaterialFarmOptions("苍木道", "地狱三", 2) { Progress = progress };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, options, (_, _) => { }, stop.Token));
            Assert.False(Assert.Single(vision.AiChanges));
            Assert.Equal(expectedFrame, vision.BattleFrames);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("battle-replay", false)]
    [InlineData("replay-accepted", false)]
    [InlineData("replay-loading", false)]
    [InlineData("replay-loading", true)]
    public async Task StoppedReplayResumesWithoutCountingTheOldRoundAgain(string stoppedScene, bool afterReplayReturns)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-replay-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构重玩续跑")).Id))!;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var confirmAlreadySent = stoppedScene != "battle-replay";
            var vision = new MenuVision
            {
                State = "battle",
                FarmMode = "正常",
                ShowRewardBanner = true,
                BattleWaveText = "7/7 00:06",
                ReplayHud = ["7/7 00:06"],
                ReplayLoadingFrames = 4,
                ReplayConfirmHoldFrames = stoppedScene == "replay-accepted" ? 2 : 0,
                OnReplayOpened = confirmAlreadySent ? null : stop.Cancel,
                OnReplayConfirmed = confirmAlreadySent && !afterReplayReturns ? stop.Cancel : null
            };
            var progress = new DailyMaterialFarmProgress { SessionId = session.Id, Phase = DailyMaterialFarmPhase.Battle };
            var options = new DailyMaterialFarmOptions("天空顶", "地狱四", 2, true) { Progress = progress };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, options, (stage, _) =>
                {
                    if (afterReplayReturns && stage == "等待天空顶战斗画面加载") stop.Cancel();
                }, stop.Token));
            Assert.Equal(1, progress.Completed);
            Assert.Equal(afterReplayReturns ? DailyMaterialFarmPhase.Battle : DailyMaterialFarmPhase.Replay, progress.Phase);
            Assert.Equal(stoppedScene, vision.State);
            Assert.Equal(confirmAlreadySent ? 1 : 0, vision.Replays);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, options, (_, _) => { }, deadline.Token);
            Assert.Equal(2, progress.Completed);
            Assert.Equal(DailyMaterialFarmPhase.Complete, progress.Phase);
            Assert.Single(vision.Actions, action => action == "重玩关卡");
            Assert.Single(vision.Actions, action => action == "确定重玩关卡");
            Assert.Single(vision.Actions, action => action == "退出关卡");
            Assert.DoesNotContain("寒光市", vision.Actions);
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task WindowScriptContinuesWhileConfirmedReplayIsStillLoading()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-window-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构窗口续跑");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                ShowRewardBanner = true,
                ReplayHud = ["7/7 00:06"],
                ReplayLoadingFrames = 4
            };
            await using var run = new ScriptCoordinator(launcher, new OfficialScriptExecutor(vision));
            vision.OnReplayConfirmed = run.Stop;
            var plan = new WindowScriptRequest("虚构材料", "刷取每日材料,天空顶,地狱四,2次")
                .Compile(new(profile.Id, "虚构窗口续跑", "", HasPresident: true), new(profile.Id, session.Id));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await run.RunAsync(plan, deadline.Token);
            Assert.True(run.CanContinue);
            Assert.Equal("replay-loading", vision.State);

            await run.ContinueAsync(deadline.Token);
            var result = Assert.Single(run.Updates);
            Assert.True(result.State == ScriptRunState.Completed, result.Stage);
            Assert.False(run.CanContinue);
            Assert.Single(vision.Actions, action => action == "确定重玩关卡");
            Assert.Single(vision.Actions, action => action == "退出关卡");
            Assert.Single(vision.Actions, action => action == "寒光市");
            Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("1/7 00:01")]
    [InlineData("3/7 00:08")]
    [InlineData("7/7 00:06")]
    public async Task ReplayImmediatelyResumesRecognitionWithoutRequiringWaveOrTimerReset(string firstHud)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-replay-banner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构快速重玩")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常",
                ShowRewardBanner = true,
                BattleWaveText = "7/7 00:06",
                DropWaveDigitAfterClear = true,
                PlayerAtSurveyPoint = true,
                QuotaFull = true,
                ReplayHud = [firstHud, "7/7 00:06"]
            };
            var completions = 0; var replayHudReadsAtCompletion = 0;
            var stages = new List<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 2), (stage, _) =>
                {
                    stages.Add(stage);
                    if (stage != "通关已确认，整理掉落清单" || ++completions != 2) return;
                    replayHudReadsAtCompletion = vision.ReplayHudReads; cancel.Cancel();
                }, cancel.Token));
            Assert.Equal(1, vision.Replays);
            Assert.Equal(2, completions);
            // 确认重玩后立即读取新截图；即使两轮都在6秒通关，也不等波数或计时复位。
            Assert.Equal(1, replayHudReadsAtCompletion);
            Assert.DoesNotContain(stages, stage => stage.Contains("等待本次重玩开始", StringComparison.Ordinal));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FixedSweepReachesTheTopThenRightAndCollectsTheMaterialOutsideTheOldRectangle()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-search-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构搜索上限")).Id))!;
            var vision = new MenuVision { State = "world", FarmMode = "正常", DropWaveDigitAfterClear = true, CornerMaterial = true };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var trace = new List<ScriptTraceEvent>();
            await new OfficialScriptExecutor(vision, trace: trace.Add)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.True(vision.CornerMaterialCollected, "旧出口矩形没有覆盖右上方材料；必须先到顶再沿顶向右通过它。");
            var firstRight = vision.MovementKeys.IndexOf('D');
            Assert.True(firstRight > 0);
            Assert.All(vision.MovementKeys.Take(firstRight), key => Assert.Equal('W', key));
            Assert.All(vision.MovementKeys.Skip(firstRight), key => Assert.Equal('D', key));
            Assert.True(vision.MovementDurations.Take(firstRight).Sum() < 1200, "已经到顶时应立即结束上移，不耗完固定时长。");
            Assert.True(vision.MovementDurations.Skip(firstRight).Sum() < 1800, "已经到右边界时应立即结束右移。");
            Assert.Single(trace, entry => entry.Event == "fixed-sweep-review" && entry.TextCount == 0);
            Assert.Equal(0, vision.Replays); Assert.Equal("world", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("日常操作,日常操作复制", "", "日常操作复制", false)]
    [InlineData("日常操作", "", "日常操作", false)]
    [InlineData("日常操作复制,我的日常", "我的日常", "我的日常", false)]
    [InlineData("日常操作", "", "日常操作", true)]
    public async Task DailySelectsThePreferredOrSpecifiedNameAndConfirmsItsFinalCheck(string available, string requested, string expected, bool splitPrompt)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-fast-daily-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构快速日常")).Id))!;
            var vision = new MenuVision { State = "world", FastDaily = true, DailyNames = available.Split(','), SplitDailyPrompt = splitPrompt };
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var definition = new ScriptDefinition { Id = "daily", Entry = "daily", Flow = [new() { Id = "daily", Type = "runOfficialDaily", Text = requested }] };
            await new OfficialScriptExecutor(vision).ExecuteAsync(session, definition, new() { SaveNumber = 5 }, SpeedMultiplier.Create(2), (_, _) => { }, cancel.Token);
            Assert.Equal("saved", vision.State);
            Assert.DoesNotContain("保存存档", vision.Actions);
            Assert.Equal(expected, vision.Actions[1]);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task MissingInitialMaterialsStartsByAscendingWithoutOpeningTheQuotaMenu()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构搜索账号")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var vision = new MenuVision { State = "world", FarmMode = "正常", DropWaveDigitAfterClear = true, OnMovement = cancel.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, cancel.Token));
            Assert.Equal('W', Assert.Single(vision.MovementKeys));
            Assert.Equal(0, vision.QuotaReads);
            Assert.DoesNotContain("关卡系统", vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RetryingFarmingFromExistingBattleReturnsToTownBeforeEnteringAgain()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-farm-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构刷关重试账号")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var vision = new MenuVision { State = "battle", FarmMode = "正常", OnDifficultySelected = cancel.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, cancel.Token));
            Assert.Equal(RetryRoundActions, vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DailyClearsItsOwnPanelsBeforeFarmingOpensTheMap(bool firstFrameIsTransition, bool sidebarExpanded)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-daily-farm-panels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构日常衔接")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            // 首帧模拟保存后的过渡空帧；侧栏按实机位置遮住寒光市，不允许直接穿过它点击地图。
            var vision = new MenuVision
            {
                State = "saved",
                SaveOnlyMenu = true,
                HideSystemOnFirstRead = firstFrameIsTransition,
                SidebarExpanded = sidebarExpanded,
                SidebarCollapseDelayFrames = 2,
                FarmMode = "正常98级",
                OnDifficultySelected = cancel.Cancel
            };
            await ((IScriptExecutor)new OfficialScriptExecutor(vision)).DismissDailyPanelsAsync(session, (_, _) => { }, cancel.Token);
            Assert.Equal("world", vision.State);
            Assert.False(vision.SidebarExpanded);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, cancel.Token));
            var expected = new List<string> { "关闭系统" };
            if (sidebarExpanded) expected.Add("收起日常侧栏");
            expected.AddRange(["寒光市", "天空顶", "正常98级", "地狱四"]);
            Assert.Equal(expected, vision.Actions);
            Assert.Equal("battle", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ExitSaveCollapsesTheDailySidebarBeforeReadingTheCoveredExitButton()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-daily-sidebar-exit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构切档侧栏")).Id))!;
            var vision = new MenuVision { State = "saved", SaveOnlyMenu = true, SidebarExpanded = true, ExitHiddenBySidebar = true };
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await new OfficialScriptExecutor(vision).ExitSaveAsync(session, (_, _) => { }, stop.Token);
            Assert.Equal("home", vision.State);
            Assert.False(vision.SidebarExpanded);
            Assert.Equal(SidebarExitActions, vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("saved", "关闭系统")]
    [InlineData("level-result", "关闭评价")]
    public async Task MaterialEntryRecoversTheVisiblePanelAndSidebar(string screen, string firstAction)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-material-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构材料恢复")).Id))!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var vision = new MenuVision { State = screen, SidebarExpanded = true, FarmMode = "正常", OnDifficultySelected = cancel.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, cancel.Token));
            Assert.Equal(new[] { firstAction, "收起日常侧栏", "寒光市", "天空顶", "正常", "地狱四" }, vision.Actions);
            Assert.Equal("battle", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DailySystemDismissalClosesOnlyItsMenuAndDoesNotExitTheSave(bool saveOnlyMenu)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-dismiss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构接续账号")).Id))!;
            var vision = new MenuVision { State = "saved", SaveOnlyMenu = saveOnlyMenu };
            var executor = new OfficialScriptExecutor(vision);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await executor.DismissSystemAsync(session, (_, _) => { }, timeout.Token);
            await executor.DismissSystemAsync(session, (_, _) => { }, timeout.Token);
            Assert.Equal("world", vision.State);
            Assert.Equal("关闭系统", Assert.Single(vision.Actions));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task StoppingWhilePausedStillAccountsForThePauseBeforeSavingPickupTime()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-pause-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构暂停停止账号")).Id))!;
            var control = new ScriptRunControl();
            var vision = new MenuVision();
            using var stop = new CancellationTokenSource();
            var context = new OfficialScriptExecutor.Context(session, vision, (_, _) => { }, _ => { }, control,
                Guid.NewGuid(), null, stop.Token);
            control.Pause();
            var observing = context.CaptureAsync();
            await Task.Delay(70);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observing);
            Assert.True(context.PausedDuration >= TimeSpan.FromMilliseconds(40), "暂停中停止也必须扣除已经等待的暂停时间。");
            Assert.Equal(0, vision.ReadCount);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PausingBetweenObservationAndClickReobservesBeforeContinuing()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-pause-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构暂停账号")).Id))!;
            var control = new ScriptRunControl();
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vision = new MenuVision { State = "world", OnFirstRead = () => { control.Pause(); observed.TrySetResult(); } };
            var executor = new OfficialScriptExecutor(vision).ForRun(control);
            var definition = new ScriptDefinition { Id = "pause-check", Entry = "click", Flow = [new() { Id = "click", Type = "click", X = 125, Y = 25 }] };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var running = executor.ExecuteAsync(session, definition, new() { SaveNumber = 1 }, SpeedMultiplier.Create(2), (_, _) => { }, timeout.Token);
            await observed.Task.WaitAsync(timeout.Token);
            await Task.Delay(70, timeout.Token);
            Assert.Empty(vision.Actions);
            control.Resume();
            await running.WaitAsync(timeout.Token);
            Assert.True(vision.ReadCount >= 2);
            Assert.Equal("助理", Assert.Single(vision.Actions));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectRewardBannerStartsLootDiscoveryWithoutWaitingForWaveOrExitArrow()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-reward-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构通关账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var vision = new MenuVision { State = "world", FarmMode = "正常98级", ShowRewardBanner = true, HideAllArrows = true, BattleWaveText = "1/7 00:14" };
            var discovered = false;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (value, _) =>
                { if (value.Contains("整理掉落清单", StringComparison.Ordinal)) { discovered = true; timeout.Cancel(); } }, timeout.Token));
            Assert.True(discovered); Assert.InRange(vision.BattleFrames, 1, 2); Assert.Equal(0, vision.Movements);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("/7 01:35")]
    [InlineData("1/7 01:35")]
    public async Task ConfirmedBattleKeepsCollectingWhenWaveOcrDropsADigit(string waveText)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-wave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构波数账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var vision = new MenuVision { State = "world", FarmMode = "正常98级", DropWaveDigitAfterClear = true, WaveAfterClear = waveText, OnMovement = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Equal(1, vision.BattleFrames);
            Assert.Equal(1, vision.Movements);
            Assert.Equal('W', Assert.Single(vision.MovementKeys));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task OneCompletedRoundExitsTheLevelThroughSettingsAndConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-one-round-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构单场账号")).Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var vision = new MenuVision { State = "world", FarmMode = "正常", DropWaveDigitAfterClear = true, PlayerAtSurveyPoint = true, QuotaFull = true };
            await new OfficialScriptExecutor(vision).FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token);
            Assert.Equal("world", vision.State);
            Assert.Equal(OneRoundActions, vision.Actions);
            Assert.True(vision.Movements > 2);
            Assert.Equal(0, vision.QuotaReads);
            Assert.Equal(CompletedAiChanges, vision.AiChanges);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HiddenHealthBarDoesNotChangeTheUpwardThenRightwardRoute()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-hidden-bar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构遮挡账号")).Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var vision = new MenuVision { State = "world", FarmMode = "正常", ShowRewardBanner = true, OnMovement = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Equal('W', Assert.Single(vision.MovementKeys));
            Assert.Equal(180, Assert.Single(vision.MovementDurations));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConfirmedBattleCanOpenItsSystemGearWhenLaterWaveTextIsMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-menu-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构战后账号")).Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var vision = new MenuVision { State = "world", FarmMode = "正常", DropWaveDigitAfterClear = true, WaveAfterClear = "/7", PlayerAtSurveyPoint = true, OnBattleSystemOpened = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Contains("关卡系统", vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConfirmedClearDoesNotWaitForAnAnimatedArrowDuringPickupSearch()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-arrow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构动画账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var vision = new MenuVision { State = "world", FarmMode = "正常98级", MissingSecondArrow = true, DropWaveDigitAfterClear = true, OnMovement = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Equal(1, vision.BattleFrames);
            Assert.Equal('W', Assert.Single(vision.MovementKeys));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("正常")]
    [InlineData("正常98级")]
    public async Task FarmingSelectsNormalModeWithDisplayedLevel(string mode)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构刷关账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            // 使用现场OCR“正常98级”，选到难度后结束，不进入战斗或发送走位。
            var vision = new MenuVision { State = "world", FarmMode = mode, OnDifficultySelected = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.Equal(new[] { "寒光市", "天空顶", mode, "地狱四" }, vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task NormalModeClickWaitsForTheNextPageAndCanRetryAnUnchangedModePanel()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-mode-ack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构模式确认")).Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var vision = new MenuVision
            {
                State = "world",
                FarmMode = "正常98级",
                IgnoreFirstModeClick = true,
                DelayDifficultyFrames = 2,
                OnDifficultySelected = timeout.Cancel
            };
            var trace = new List<ScriptTraceEvent>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision, trace: trace.Add)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            string[] expected = ["寒光市", "天空顶", "正常98级", "正常98级", "地狱四"];
            Assert.Equal(expected, vision.Actions);
            Assert.Equal("battle", vision.State);
            Assert.Equal(new int?[] { 1, 2 }, trace.Where(entry => entry.Event == "normal-mode-attempt").Select(entry => entry.Attempt));
            var confirmation = Assert.Single(trace, entry => entry.Event == "normal-mode-confirmed");
            Assert.Contains(trace, entry => entry.Event == "click-ack" && entry.At < confirmation.At);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("difficulty")]
    public async Task FarmingCanContinueFromItsRetainedModeOrDifficultyPanel(string state)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-mode-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构模式继续")).Id))!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var vision = new MenuVision { State = state, FarmMode = "正常98级", OnDifficultySelected = timeout.Cancel };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OfficialScriptExecutor(vision)
                .FarmDailyMaterialsAsync(session, new("天空顶", "地狱四", 1), (_, _) => { }, timeout.Token));
            Assert.DoesNotContain("寒光市", vision.Actions);
            Assert.Equal(state == "mode" ? 2 : 1, vision.Actions.Count);
            Assert.Equal("地狱四", vision.Actions[^1]);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ScriptTraceKeepsClickEvidenceWithoutCustomOcrOrStepNames()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-safe-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构私有账号名")).Id))!;
            var trace = new List<ScriptTraceEvent>();
            var vision = new MenuVision { State = "world", ExtraOcr = "虚构口令_不进入日志" };
            var executor = new OfficialScriptExecutor(vision, trace: trace.Add).ForRun(new ScriptRunControl());
            var definition = new ScriptDefinition { Entry = "私有步骤名称", Flow = [new() { Id = "私有步骤名称", Type = "click", X = 125, Y = 25 }] };
            await executor.ExecuteAsync(session, definition, new() { SaveNumber = 5 }, SpeedMultiplier.Create(2), (_, _) => { }, default);
            var sent = Assert.Single(trace, entry => entry.Event == "click-send");
            var acknowledged = Assert.Single(trace, entry => entry.Event == "click-ack");
            Assert.Equal(sent.Snapshot, acknowledged.Snapshot);
            Assert.True(sent.Snapshot > 0); Assert.Equal(session.Id, acknowledged.Session);
            Assert.Single(trace.Select(entry => entry.Run).Distinct());
            Assert.Contains(trace.SelectMany(entry => entry.Menu ?? []), line => line.Text == "助理");
            var serialized = System.Text.Json.JsonSerializer.Serialize(trace, TraceJsonOptions);
            Assert.DoesNotContain("虚构口令", serialized); Assert.DoesNotContain("私有步骤名称", serialized);
            Assert.DoesNotContain("虚构私有账号名", serialized);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("capture", "capture", "", -1, -1)]
    [InlineData("recognition", "recognition", "", -1, -1)]
    [InlineData("controller-connect", "controller-connect", "", -1, -1)]
    [InlineData("capture-timeout", "capture-timeout", "timing=8004,-1", 8004, -1)]
    [InlineData("recognition-timeout", "recognition-timeout", "timing=115,8020", 115, 8020)]
    [InlineData("private-native-detail", "unknown", "timing=private-native-detail,1", -1, -1)]
    public async Task ScriptTracePreservesSafeNativeFailureCodes(string nativeCode, string expected,
        string timingField, int captureMs, int recognitionMs)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-trace-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构诊断失败")).Id))!;
            var trace = new List<ScriptTraceEvent>();
            var vision = new MenuVision { FailureReads = [1, 2], FailureCode = nativeCode, FailureTiming = SharedScriptVision.ParseTiming(timingField) };
            var definition = new ScriptDefinition { Entry = "click", Flow = [new() { Id = "click", Type = "click", X = 125, Y = 25 }] };
            await Assert.ThrowsAsync<InvalidOperationException>(() => new OfficialScriptExecutor(vision, trace: trace.Add)
                .ExecuteAsync(session, definition, new() { SaveNumber = 5 }, SpeedMultiplier.Create(2), (_, _) => { }, default));
            var failure = Assert.Single(trace, entry => entry.Event == "observe-error");
            Assert.Equal(expected, failure.Result);
            if (captureMs < 0 && recognitionMs < 0) Assert.Null(failure.VisionTiming);
            else Assert.Equal(new ScriptVisionTiming(captureMs >= 0 ? captureMs : null, recognitionMs >= 0 ? recognitionMs : null), failure.VisionTiming);
            Assert.DoesNotContain("private-native-detail", System.Text.Json.JsonSerializer.Serialize(trace));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakeoverCanExitWorldThroughObservedSystemGear(bool rightFooterExit)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-takeover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构接管账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            var vision = new MenuVision { State = "world", RightFooterExit = rightFooterExit };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await new OfficialScriptExecutor(vision).ExitSaveAsync(session, (_, _) => { }, timeout.Token);
            Assert.Equal("home", vision.State);
            Assert.Equal(TakeoverActions, vision.Actions);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task ReadsNamesForAllEightCardsInRowOrder(int incompleteFrames)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构流程账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            var vision = new MenuVision { IncompleteFrames = incompleteFrames };
            var executor = new OfficialScriptExecutor(vision);
            var saves = await executor.ReadSavesAsync(session, _ => { }, default);
            Assert.Equal(Enumerable.Range(1, 8), saves.Select(save => save.Number));
            Assert.Equal(Enumerable.Range(1, 8).Select(number => number == 1 ? "123456 lv.99" : "测试档" + number + " lv.99"), saves.Select(save => save.Name));
            Assert.Equal("selection", vision.State);
            Assert.Equal("读取存档", Assert.Single(vision.Actions));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("未创建", true)]
    [InlineData("测试档5 lv.99", false)]
    public async Task FailedSaveEntryChecksTheClickedCardAndReportsTheAccountPause(string name, bool missing)
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-missing-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构空档账号")).Id))!;
            var vision = new MenuVision { KeepSelectionAfterClick = true, SelectionName = name };
            var script = new ScriptDefinition { Entry = "entry", Flow = [new() { Id = "entry", Type = "enterSave", TimeoutSeconds = 1 }] };
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new OfficialScriptExecutor(vision)
                .ExecuteAsync(session, script, new() { SaveNumber = 5 }, SpeedMultiplier.Create(2), (_, _) => { }, cancel.Token));
            Assert.Equal(missing ? "未读取到存档5，请确认存档已创建后继续。" : "存档5未能进入，请检查游戏后继续。", error.Message);
            Assert.Equal(5, vision.SelectedSave);
            Assert.Equal(0, vision.NameReadsBeforeSelection);
            Assert.Equal(1, vision.SaveNameReads);
            Assert.Equal(FailedEntryActions, vision.Actions);
            Assert.Equal("selection", vision.State);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SuccessfulSaveEntryDoesNotReadTheCardName()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-normal-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(root, "fake.db")), new FakeRuntime());
            await launcher.InitializeAsync();
            var session = (await launcher.StartAutomationSessionAsync((await launcher.CreateProfileAsync("虚构正常账号")).Id))!;
            var vision = new MenuVision();
            var script = new ScriptDefinition { Entry = "entry", Flow = [new() { Id = "entry", Type = "enterSave" }] };
            await new OfficialScriptExecutor(vision).ExecuteAsync(session, script, new() { SaveNumber = 5 }, SpeedMultiplier.Create(2), (_, _) => { }, default);
            Assert.Equal("world", vision.State);
            Assert.Equal(0, vision.SaveNameReads);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task IncompleteMenuWaitCanStopWithoutClickingAnySave()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构未绘制菜单");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            var vision = new MenuVision { IncompleteFrames = int.MaxValue };
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new OfficialScriptExecutor(vision).ReadSavesAsync(session, _ => { }, cancel.Token));
            Assert.Equal(0, vision.SelectedSave);
            Assert.Equal("读取存档", Assert.Single(vision.Actions));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
    [Fact]
    public async Task DailyConfirmsHeaderCheckWithLastSaveRowOutsideViewportThenExits()
    {
        var root = Path.Combine(Path.GetTempPath(), "bqtj-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var repository = new SqliteGameProfileRepository(Path.Combine(root, "fake.db"));
            await using var launcher = new LauncherModule(repository, new FakeRuntime());
            await launcher.InitializeAsync();
            var profile = await launcher.CreateProfileAsync("虚构流程账号");
            var session = (await launcher.StartAutomationSessionAsync(profile.Id))!;
            var vision = new MenuVision { IncompleteFrames = 2 };
            var executor = new OfficialScriptExecutor(vision);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var script = new ScriptDefinition { Id = "official-daily", Entry = "daily", Flow = [new() { Id = "daily", Type = "officialDaily" }] };
            var timer = Stopwatch.StartNew();
            await executor.ExecuteAsync(session, script, new() { ProfileId = profile.Id, SaveNumber = 8 },
                SpeedMultiplier.Create(2), (_, _) => { }, timeout.Token);
            Assert.True(timer.Elapsed >= TimeSpan.FromSeconds(3));
            Assert.Equal(8, vision.SelectedSave);
            Assert.Equal("saved", vision.State);
            Assert.DoesNotContain("保存存档", vision.Actions);
            await executor.ExitSaveAsync(session, (_, _) => { }, timeout.Token);
            Assert.Equal("home", vision.State);
            Assert.Equal(ExpectedActions, vision.Actions);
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
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid Id { get; } = Guid.NewGuid();
        public Guid ProfileId => profile;
        public Task Completion => _completion.Task;
        public void Activate() { }
        public Task CloseAsync(CancellationToken token = default) { _completion.TrySetResult(); return Task.CompletedTask; }
        public bool WindowLocked { get; private set; } = true;
        public Task AcquireWindowLockAsync(CancellationToken token = default) => System.Threading.Tasks.Task.CompletedTask;
        public Task ReleaseWindowLockAsync(CancellationToken token = default) { WindowLocked = false; return System.Threading.Tasks.Task.CompletedTask; }
        public Task<AutomationWindowTarget> GetTargetAsync(CancellationToken token = default)
            => Task.FromResult(new AutomationWindowTarget(Id, profile, 1, 2, 3, 950, 600));
        public Task<SpeedMultiplier> ApplySpeedAsync(SpeedMultiplier speed, CancellationToken token = default) => Task.FromResult(SpeedMultiplier.Original);
    }

    private sealed class MenuVision : IScriptVision
    {
        public string ExitResultTitle { get; init; } = "胜利";
        public bool StartSettingsOnDisplay { get; init; }
        public int SystemTabSelections { get; private set; }
        private bool _systemTabSelected;
        public bool BagFull { get; init; }
        public bool GenesFull { get; init; }
        public bool NothingToDismantle { get; init; }
        public bool UnknownDismantleResult { get; init; }
        public bool ActualInventoryResult { get; init; }
        public bool HideInventoryDialogText { get; init; }
        public bool InventoryTooltips { get; init; }
        private bool _inventoryHoverCleared;
        public List<(int X, int Y)> InventoryHoverPoints { get; } = [];
        public int InventoryDialogOcrReads { get; private set; }
        public List<(int X, int Y)> InventoryDialogClicks { get; } = [];
        public bool DelayedInventoryResult { get; init; }
        private int _inventoryResultFrames;
        public bool BagTidied { get; private set; }
        public bool TidiedBeforeMovement { get; private set; } = true;
        public List<string> InventoryActions { get; } = [];
        public int HoverAppearsAfter { get; init; } = 1;
        public bool QuotaFull { get; init; }
        public bool SplitQuotaDigits { get; init; }
        public bool HideQuotaLabel { get; init; }
        public List<long> CounterSnapshots { get; } = [];
        public long LastQuotaSnapshot { get; private set; }
        public bool HideReplayLabel { get; init; }
        public (int X, int Y)? ReplayPoint { get; private set; }
        public (int X, int Y)? ReplayConfirmPoint { get; private set; }
        public int QuotaReads { get; private set; }
        public bool SupportsBackgroundHover { get; init; }
        public bool SupportsTextInput { get; init; }
        private string _helperReturnScene = "world";
        public string MapQuotaState { get; init; } = "missing";
        public int MapQuotaReads { get; private set; }
        public int MapQuotaClears { get; private set; }
        public int BackgroundBattleQuotaReads { get; private set; }
        public int LegacyBattleQuotaReads { get; private set; }
        public int BattleQuotaClears { get; private set; }
        public string? BattleHoverFailure { get; init; }
        public Action? OnBattleQuotaRead { get; init; }
        public Action? OnMapQuotaRead { get; init; }
        private bool _mapQuotaVisible;
        public Task HoverInBackgroundAsync(AutomationWindowTarget target, int x, int y, CancellationToken token)
        {
            if (State == "battle-system")
            {
                Assert.Equal((160, 488), (x, y));
                BackgroundBattleQuotaReads++; QuotaReads++;
                if (BattleHoverFailure is not null) throw SharedScriptVision.CreateFailure(BattleHoverFailure);
                _quotaVisible = QuotaReads >= HoverAppearsAfter;
                OnBattleQuotaRead?.Invoke();
                return Task.CompletedTask;
            }
            Assert.Equal((676, 444), (x, y));
            MapQuotaReads++;
            if (MapQuotaState == "old-host") throw SharedScriptVision.CreateFailure("background-hover-unavailable");
            if (MapQuotaState == "uncertain") throw SharedScriptVision.CreateFailure("input-uncertain");
            _mapQuotaVisible = MapQuotaState != "missing";
            OnMapQuotaRead?.Invoke();
            return Task.CompletedTask;
        }
        public Task ClearBackgroundHoverAsync(AutomationWindowTarget target, CancellationToken token)
        {
            if (State == "battle-system") { BattleQuotaClears++; _quotaVisible = false; }
            else { MapQuotaClears++; _mapQuotaVisible = false; }
            return Task.CompletedTask;
        }
        private bool _quotaVisible;
        public Task MovePointerAsync(AutomationWindowTarget target, int x, int y, CancellationToken token)
        {
            // 地图悬停框会遮住关卡名；离开卡片后才恢复识别，不把这次移鼠标算作限额查看。
            if (State.StartsWith("inventory-", StringComparison.Ordinal))
            {
                InventoryHoverPoints.Add((x, y));
                _inventoryHoverCleared = x == 720 && y == 32;
            }
            else if (State == "city") { _mapTooltipDismissed = true; _mapQuotaVisible = false; MapTooltipDismissals++; }
            else { LegacyBattleQuotaReads++; QuotaReads++; _quotaVisible = QuotaReads >= HoverAppearsAfter; }
            return Task.CompletedTask;
        }
        public bool MapTooltipCoversTitle { get; init; }
        public bool DifficultyTooltipCoversLabels { get; init; }
        public int DifficultyLabelReads { get; private set; }
        public (int X, int Y)? DifficultyClick { get; private set; }
        public int MapTooltipDismissals { get; private set; }
        public int MapTitleReads { get; private set; }
        public (int X, int Y)? LevelClick { get; private set; }
        private bool _mapTooltipDismissed;
        public Action? OnFirstRead { get; init; }
        public int[] FailureReads { get; init; } = [];
        public string FailureCode { get; init; } = "vision";
        public ScriptVisionTiming? FailureTiming { get; init; }
        public int ReadCount { get; private set; }
        public int Releases { get; private set; }
        public string? FarmMode { get; init; }
        public bool IgnoreFirstModeClick { get; init; }
        public int DelayDifficultyFrames { get; init; }
        public string? ExtraOcr { get; init; }
        private int _difficultyFrames;
        private int _modeClicks;
        public Action? OnDifficultySelected { get; init; }
        public bool MissingSecondArrow { get; init; }
        public bool HideAllArrows { get; init; }
        public bool VerifiedExitArrow { get; init; }
        public bool ShowRewardBanner { get; init; }
        public int RewardBannerAfterFrames { get; init; }
        public Func<int, string?>? BattleHudOverride { get; init; }
        public bool ShowRewardOnlyWithAi { get; init; }
        public int BattleLoadMilliseconds { get; init; }
        private long _battleEntryAt;
        private bool BattleLoading => BattleLoadMilliseconds > 0 && _battleEntryAt != 0
            && Stopwatch.GetElapsedTime(_battleEntryAt).TotalMilliseconds < BattleLoadMilliseconds;
        public string BattleWaveText { get; init; } = "7/7 01:35";
        public string[]? ReplayHud { get; init; }
        // 模拟原生回执与游戏画面切换之间的空白截图，取消由对应点击触发。
        public int ReplayLoadingFrames { get; init; }
        public int ReplayConfirmHoldFrames { get; init; }
        public Action? OnReplayOpened { get; init; }
        public Action? OnReplayConfirmed { get; set; }
        private int _replayConfirmHoldFrames;
        private int _replayLoadingFrames;
        public int Replays { get; private set; }
        public int ReplayHudReads { get; private set; }
        private string _replayHud = "";
        public int BattleFrames { get; private set; }
        public bool DropWaveDigitAfterClear { get; init; }
        public bool PlayerAtSurveyPoint { get; init; }
        public bool CornerMaterial { get; init; }
        public bool VisibleMaterialDuringRise { get; init; }
        public bool PartsPile { get; init; }
        public int BattleSidebarClicksToClose { get; init; }
        public int BattleSidebarClicks { get; private set; }
        public bool StartAtLeftEdge { get; init; }
        public bool FlickerFirstPickupReview { get; init; }
        public bool ExposeSecondMaterial { get; init; }
        public bool FirstCalibrationPressDropped { get; init; }
        public bool FirstCalibrationFrameDelayed { get; init; }
        private bool _firstCalibrationPressSeen;
        private int _calibrationFramesUntilMovement;
        public bool HideHealthUntilRight { get; init; }
        public bool SecondMaterialCollected { get; private set; }
        public bool EarlyMaterialCollected { get; private set; }
        public bool CornerMaterialCollected { get; private set; }
        public bool HidePickupHealth { get; init; }
        public bool ShowYellowMapDot { get; init; }
        public bool LevelBarAfterAiOff { get; init; }
        public string WaveAfterClear { get; init; } = "/7 01:35";
        public Action? OnMovement { get; init; }
        public Action? OnInitialSweepObservation { get; init; }
        private int _offFrames;
        public Action? MovementObserved { get; set; }
        public bool RoundTenHasMaterial { get; init; }
        public Action? OnBattleSystemOpened { get; init; }
        public int Movements { get; private set; }
        public List<char> MovementKeys { get; } = [];
        public List<int> MovementDurations { get; } = [];
        public bool SupportsBattleInput => FarmMode is not null;
        public bool SupportsDiagonalInput => SupportsBattleInput;
        public int IncompleteFrames { get; init; }
        public bool KeepSelectionAfterClick { get; init; }
        public string? SelectionName { get; init; }
        public int SaveNameReads { get; private set; }
        public int NameReadsBeforeSelection { get; private set; }
        public bool FastDaily { get; init; }
        public string[] DailyNames { get; init; } = ["日常操作复制"];
        public bool SplitDailyPrompt { get; init; }
        private string _dailyName = "日常操作复制";
        public bool AiEnabled { get; set; } = true;
        public List<bool> AiChanges { get; } = [];
        public Action? OnAiToggle { get; init; }
        public bool SupportsBattleAi => SupportsBattleInput;
        public bool SupportsBattleAiRise => SupportsBattleInput;
        public bool SupportsQuotaCounter => SupportsBattleInput;
        public int CombinedAiRiseCount { get; private set; }
        public Task ToggleBattleAiAsync(AutomationWindowTarget target, CancellationToken token)
        { AiEnabled = !AiEnabled; AiChanges.Add(AiEnabled); OnAiToggle?.Invoke(); return Task.CompletedTask; }
        public Task ToggleBattleAiAndRiseAsync(AutomationWindowTarget target, int milliseconds, CancellationToken token)
        {
            AiEnabled = !AiEnabled; AiChanges.Add(AiEnabled); CombinedAiRiseCount++;
            Move('W', milliseconds); return RecordMovement('W', milliseconds, token);
        }
        public bool RightFooterExit { get; init; }
        public bool SaveOnlyMenu { get; init; }
        public bool HideSystemOnFirstRead { get; init; }
        public bool SidebarExpanded { get; set; }
        public bool ExitHiddenBySidebar { get; init; }
        public int SidebarCollapseDelayFrames { get; init; }
        private int _sidebarClosing;
        private int _menuFrames;
        public string State { get; set; } = "home";
        public List<string> Actions { get; } = [];
        public int SelectedSave { get; private set; }
        private long _snapshot;
        private long _captured;
        private int _progress;
        private bool _dailySidebarCollapsed;
        private double _heroOffsetX, _heroOffsetY;
        private bool _battleHudRead;
        public Task BeginAsync(CancellationToken token) => Task.CompletedTask;
        public Task EndAsync() => Task.CompletedTask;
        public Task ReleaseTargetAsync(AutomationWindowTarget target) { Releases++; return Task.CompletedTask; }
        public Task<ScriptRect?> FindImageAsync(AutomationWindowTarget target, ScriptRect roi, byte[] image, CancellationToken token) => throw new NotSupportedException();

        public Task<ScriptVisionFrame> ReadAsync(AutomationWindowTarget target, ScriptRect roi, CancellationToken token, long snapshotId = 0, ScriptTextStyle style = ScriptTextStyle.Normal)
        {
            if (State.StartsWith("inventory-", StringComparison.Ordinal) && (roi == new ScriptRect(255, 135, 440, 155)
                || roi == new ScriptRect(360, 290, 240, 65))) InventoryDialogOcrReads++;
            if (State == "city" && roi == new ScriptRect(350, 150, 550, 400)) MapTitleReads++;
            if (State == "difficulty" && roi == new ScriptRect(250, 170, 450, 325)) DifficultyLabelReads++;
            if (++ReadCount == 1) OnFirstRead?.Invoke();
            if (FailureReads.Contains(ReadCount)) throw SharedScriptVision.CreateFailure(FailureCode, FailureTiming);
            if (snapshotId == 0) { _snapshot++; _captured = Stopwatch.GetTimestamp(); }
            if (State == "replay-accepted" && snapshotId == 0 && _replayConfirmHoldFrames-- == 0) State = "replay-loading";
            if (State == "replay-loading" && snapshotId == 0 && _replayLoadingFrames-- == 0) State = "battle";
            if (snapshotId == 0 && _sidebarClosing > 0 && --_sidebarClosing == 0) SidebarExpanded = false;
            var lines = new List<ScriptText>();
            if (ExtraOcr is not null) lines.Add(new(ExtraOcr, new(400, 20, 100, 20), 0.99));
            if (State == "difficulty" && snapshotId == 0 && ++_difficultyFrames <= DelayDifficultyFrames)
                return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
            if (State == "battle" && snapshotId == 0 && roi == new ScriptRect(800, 0, 150, 75)) _battleHudRead = true;
            if (HideSystemOnFirstRead && ReadCount == 1)
                return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
            void Add(string text, ScriptRect box) { if (style == ScriptTextStyle.Green || Intersects(roi, box)) lines.Add(new(text, box, 0.99)); }
            if (State == "saved" && SidebarExpanded) Add("√日常操作复制23/23", new(796, 171, 111, 14));
            if (style == ScriptTextStyle.Green) Add("保存存档", new(42, 9, 180, 42));
            else if (State == "home") Add("读取存档", new(410, 550, 100, 25));
            else if (State == "selection")
            {
                Add("读取存档", new(400, 150, 160, 30));
                if (roi.Width <= 182 && roi.Height <= 40)
                {
                    var row = (roi.Y - 198) / 61;
                    var number = row * 2 + (roi.X > 400 ? 2 : 1);
                    if (style != ScriptTextStyle.SaveName) Add("角色通关", new(roi.X + 130, roi.Y, 44, 12));
                    if (style == ScriptTextStyle.SaveName) { SaveNameReads++; if (SelectedSave == 0) NameReadsBeforeSelection++; }
                    var name = SelectionName ?? (number == 1 ? "123456" : "测试档" + number) + " 1v.99";
                    if (name.Length > 0) Add(name, new(roi.X + 5, roi.Y + 8, 110, 12));
                    if (style != ScriptTextStyle.SaveName) Add("2026-01-01 12:00:00", new(roi.X + 5, roi.Y + 30, 130, 8));
                }
            }
            else if (State == "world")
            {
                Add("助理", new(100, 45, 50, 24));
                if (SidebarExpanded) Add("√日常操作复制23/23", new(796, 171, 111, 14));
                else if (FarmMode is not null) Add("寒光市", new(780, 410, 60, 20));
            }
            else if (State == "city")
            {
                if (SupportsTextInput) Add("助理", new(100, 45, 50, 24));
                if (_mapQuotaVisible)
                {
                    Add("冷冻宝石 (208/208)", new(412, 332, 140, 20));
                    Add(MapQuotaState == "partial" ? "冥王图鉴 (3/28)" : "冥王图鉴 (28/28)", new(412, 366, 140, 20));
                }
                if (!MapTooltipCoversTitle || _mapTooltipDismissed) Add("天空顶", new(640, 430, 60, 20));
                else Add("正常模式", new(410, 295, 100, 20));
            }
            else if (State == "mode")
            {
                Add("天空顶", new(450, 119, 60, 20)); Add(FarmMode!, new(343, 174, 67, 24));
            }
            else if (State == "difficulty")
            {
                Add("选择难度", new(400, 135, 100, 25));
                if (!DifficultyTooltipCoversLabels) Add("地狱四", new(560, 390, 60, 25));
            }
            else if (State == "battle")
            {
                if (BattleLoading) return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
                if (BagFull && !BagTidied) Add("满", new(65, 524, 25, 25));
                if (Replays > 0 && snapshotId == 0 && roi == new ScriptRect(800, 0, 150, 75))
                    _replayHud = ReplayHud![Math.Min(ReplayHudReads++, ReplayHud.Length - 1)];
                var wave = BattleHudOverride?.Invoke(BattleFrames) ?? (Replays > 0 ? _replayHud : DropWaveDigitAfterClear && BattleFrames > 0 ? WaveAfterClear : BattleWaveText);
                Add(wave, new(830, 12, 90, 15));
                if (ShowRewardBanner && BattleFrames >= RewardBannerAfterFrames && (!ShowRewardOnlyWithAi || AiEnabled))
                    Add("通关抽奖获得", new(280, 17, 75, 17));
            }
            else if (State.StartsWith("inventory-", StringComparison.Ordinal))
            {
                Add("背包", new(700, 25, 60, 25));
                // 保留标题但遮住分类和拆解区，模拟现场大块详情框；每次操作后鼠标仍可能触发悬停。
                if (InventoryTooltips && !_inventoryHoverCleared)
                    return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
                if (State is "inventory-weapon" or "inventory-armor" or "inventory-genes")
                {
                    Add("武器", new(560, 59, 55, 25)); Add("装备", new(630, 59, 55, 25)); Add("基因体", new(752, 59, 70, 25));
                    Add(State == "inventory-genes" ? "一键分解" : "一键拆解", new(730, 472, 100, 25));
                    if (GenesFull) Add("满", new(770, 29, 25, 25));
                }
                else if (HideInventoryDialogText) { }
                else if (State.EndsWith("-confirm", StringComparison.Ordinal))
                {
                    Add(State == "inventory-genes-confirm" ? "你确定要一键分解基因体？" : "你确定要一键拆解指定条件的物品？", new(300, 240, 340, 24));
                    Add("确定", new(402, 305, 35, 24)); Add("取消", new(515, 305, 35, 24));
                }
                else if (DelayedInventoryResult && snapshotId == 0 && ++_inventoryResultFrames <= 2)
                {
                    Add("你确定要一键拆解指定条件的物品？", new(300, 240, 340, 24));
                    Add("确定", new(402, 305, 35, 24)); Add("取消", new(515, 305, 35, 24));
                }
                else if (!UnknownDismantleResult)
                {
                    if (NothingToDismantle) Add("没有可用于一键拆解的物品。", new(310, 200, 330, 25));
                    else if (ActualInventoryResult) { Add("拆解完成！", new(437, 193, 68, 21)); Add("已拆解物品85个。", new(409, 213, 124, 20)); }
                    else { Add("拆解成功", new(310, 200, 150, 25)); Add("获得零件", new(310, 230, 150, 25)); }
                    Add("确定", new(458, 305, 35, 24));
                }
            }
            else if (State == "battle-display")
            {
                Add("系统", new(453, 35, 38, 22)); Add("系统", new(262, 69, 33, 22));
                Add("显示", new(356, 67, 36, 24)); Add("声音", new(451, 68, 32, 22));
                Add("按键", new(547, 71, 32, 19)); Add("其他", new(642, 70, 32, 19));
            }
            else if (State == "battle-system")
            {
                // 故意不提供灰色“退出存档”，关卡菜单应以可用的重玩/退出项确认。
                if (!HideReplayLabel) Add("重玩关卡", new(400, 295, 120, 25));
                Add("退出关卡", new(400, 340, 120, 25));
                if (!HideQuotaLabel) Add("掉落查看", new(110, 475, 90, 20));
                if (_quotaVisible)
                {
                    Add(QuotaFull ? "冷冻宝石 205/205" : "冷冻宝石 22/205", new(100, 525, 140, 20));
                    LastQuotaSnapshot = _snapshot;
                    if (SplitQuotaDigits)
                    {
                        Add("冥王图鉴", new(100, 555, 70, 20));
                        if (style == ScriptTextStyle.QuotaCounter)
                        {
                            CounterSnapshots.Add(snapshotId);
                            Add(QuotaFull ? "(27/27]" : "(3/27]", new(175, 557, 55, 15));
                        }
                    }
                    else Add(QuotaFull ? "冥王图鉴 27/27" : "冥王图鉴 3/27", new(100, 555, 140, 20));
                }
            }
            else if (State == "battle-exit")
            {
                Add("是否退出关卡", new(300, 180, 200, 30)); Add("确定", new(380, 300, 60, 30));
            }
            else if (State is "battle-replay" or "replay-accepted")
            {
                Add("是否重玩关卡", new(300, 180, 200, 30)); Add("确定", new(380, 300, 60, 30));
            }
            else if (State == "level-result")
            {
                Add(ExitResultTitle, new(457, 57, 35, 20)); Add("综合评分：5星", new(427, 176, 92, 18));
            }
            else if (State == "assistant")
            {
                if (SupportsTextInput) Add("助理", new(455, 14, 35, 20));
                for (var i = 0; i < DailyNames.Length; i++) Add(DailyNames[i], new(130, 180 + i * 35, 140, 24));
            }
            else if (State == "selected")
            {
                Add(_dailyName, new(350, 130, 140, 24)); Add("运行", new(530, 490, 60, 24));
            }
            else if (State == "prompt")
            {
                // 实机白色提示与绿色名称会被OCR拆成同一行的两个片段。
                if (SplitDailyPrompt)
                {
                    Add("是否开始运行", new(391, 195, 85, 16));
                    Add(_dailyName + "？", new(470, 196, 84, 15));
                }
                else Add("是否开始运行《" + _dailyName + "》？", new(290, 180, 380, 40));
                Add("确定", new(350, 300, 60, 30));
            }
            else if (State is "running" or "saved")
            {
                if (roi == new ScriptRect(759, 154, 182, 420) && !_dailySidebarCollapsed)
                {
                    _progress++;
                    // 首次截图可能已经到22/23，只剩官方脚本等待保存冷却，然后直接完成。
                    var done = FastDaily ? _progress == 1 ? 22 : 23 : _progress < 3 ? _progress - 1 : 23;
                    Add((SplitDailyPrompt ? "w" : "√") + _dailyName + done + "/23", new(786, 170, 122, 17));
                    // 实际完成画面末行在侧栏视口外，只能看到标题23/23及左侧绿勾。
                    if (done == 23) State = "saved";
                }
                // 城镇现场按钮在系统菜单右下角，旧ROI的右边界760恰好将它排除。
                else if (SaveOnlyMenu && (!ExitHiddenBySidebar || SidebarExpanded))
                {
                    Add("系统", new(455, 38, 40, 20)); Add("保存存档", new(420, 225, 100, 25));
                    Add("单人模式", new(420, 275, 100, 25));
                }
                else Add("退出存档", RightFooterExit ? new(764, 435, 53, 18) : new(400, 300, 100, 25));
            }
            else if (State == "exit")
            {
                Add("是否退出存档", new(300, 180, 200, 30)); Add("确定", new(360, 300, 60, 30));
            }
            return Task.FromResult(new ScriptVisionFrame(_snapshot, _captured, lines));
        }

        public Task<ScriptPixels> PixelsAsync(AutomationWindowTarget target, ScriptRect roi, long snapshot, CancellationToken token)
        {
            using var bitmap = new Bitmap(roi.Width, roi.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Black);
                if (State == "city" && _mapQuotaVisible && MapQuotaState != "blue")
                {
                    graphics.FillRectangle(Brushes.Lime, 412, 332, 140, 20);
                    graphics.FillRectangle(Brushes.Lime, 412, 366, 140, 20);
                }
                if (State.StartsWith("inventory-", StringComparison.Ordinal))
                {
                    var confirmation = State.EndsWith("-confirm", StringComparison.Ordinal)
                        || DelayedInventoryResult && State.EndsWith("-result", StringComparison.Ordinal) && _inventoryResultFrames <= 2;
                    var result = State.EndsWith("-result", StringComparison.Ordinal) && !UnknownDismantleResult;
                    if (confirmation || result)
                    {
                        using var dialog = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                            confirmation ? "sky-top-inventory-confirm.png" : NothingToDismantle ? "sky-top-inventory-empty.png" : "sky-top-inventory-result.png"));
                        graphics.DrawImageUnscaled(dialog, 255 - roi.X, 135 - roi.Y);
                    }
                }
                if (State == "battle-system" && _quotaVisible && QuotaFull)
                { graphics.FillRectangle(Brushes.Lime, 100, 525, 140, 20); graphics.FillRectangle(Brushes.Lime, 100, 555, 140, 20); }
                if (State == "replay-accepted" || State == "battle" && !BattleLoading)
                {
                    // 第一张按键后截图仍显示原位置，下一张才呈现同一次输入的实际位移。
                    if (_calibrationFramesUntilMovement > 0 && --_calibrationFramesUntilMovement == 0) Move('S', 50);
                    graphics.Clear(Color.FromArgb(15, 23, 90));
                    graphics.FillRectangle(Brushes.Orange, 60, 10, 130, 10);
                    if (AiEnabled) graphics.FillRectangle(Brushes.Lime, 8, 8, 6, 10);
                    // 实机中角色飞到顶部后，绿色等级/血条会进入AI检测范围。
                    else if (LevelBarAfterAiOff) graphics.FillRectangle(Brushes.Lime, 8, 7, 8, 3);
                    if (!AiEnabled && ++_offFrames == 2) OnInitialSweepObservation?.Invoke();
                    if (RoundTenHasMaterial && Replays >= 9)
                    {
                        using var material = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "maps", "sky-top", "guard-gem.png"));
                        graphics.DrawImageUnscaled(material, 350, 250);
                    }
                    if (CornerMaterial && !CornerMaterialCollected)
                    {
                        using var material = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "maps", "sky-top", "guard-gem.png"));
                        graphics.DrawImageUnscaled(material, 838, 45);
                    }
                    if (VisibleMaterialDuringRise && !EarlyMaterialCollected && !(FlickerFirstPickupReview && _offFrames is 3 or 4))
                    {
                        using var material = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "maps", "sky-top", "hades-codex.png"));
                        graphics.DrawImageUnscaled(material, 480, 160);
                    }
                    // 侧栏故意不给OCR文字；首击不生效时，须再次看到箭头才允许发第二击。
                    if (BattleSidebarClicks < BattleSidebarClicksToClose)
                    {
                        using var sidebar = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sky-top-sidebar-expanded.png"));
                        graphics.DrawImage(sidebar, new Rectangle(768, 165, sidebar.Width, sidebar.Height),
                            0, 0, sidebar.Width, sidebar.Height, GraphicsUnit.Pixel);
                    }
                    else if (PartsPile)
                    {
                        using var gun = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "shared", "weapon-gun-battle.png"));
                        graphics.DrawImageUnscaled(gun, 470, 220);
                        graphics.DrawImageUnscaled(gun, 535, 220);
                        graphics.DrawImageUnscaled(gun, 600, 220);
                    }
                    if (ExposeSecondMaterial && EarlyMaterialCollected && !SecondMaterialCollected)
                    {
                        using var material = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "maps", "sky-top", "hades-codex.png"));
                        graphics.DrawImageUnscaled(material, 650, 240);
                    }
                    if (DropWaveDigitAfterClear && (!HidePickupHealth || AiEnabled)
                        && (!HideHealthUntilRight || AiEnabled || _heroOffsetX >= 400))
                    {
                        using var health = new SolidBrush(Color.Lime);
                        // 菜单回归提供已完整可见的无材料掉落区，不靠任意空白帧宣告拾取结束。
                        graphics.FillRectangle(health, (float)((StartAtLeftEdge ? 10 : PlayerAtSurveyPoint ? 554 : 300) + _heroOffsetX),
                            (float)((PlayerAtSurveyPoint ? 100 : 250) + _heroOffsetY), 40, 3);
                        if (PlayerAtSurveyPoint)
                        {
                            using var first = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "shared", "offhand-moon-spike.png"));
                            using var second = new Bitmap(Path.Combine(SkyTopDropVision.ResourceDirectory, "shared", "offhand-butcher.png"));
                            graphics.DrawImageUnscaled(first, 360, 200); graphics.DrawImageUnscaled(second, 430, 200);
                        }
                    }
                    if (ShowYellowMapDot)
                    {
                        var baseX = StartAtLeftEdge ? 30 : PlayerAtSurveyPoint ? 574 : 320; var baseY = PlayerAtSurveyPoint ? 148 : 298;
                        graphics.FillRectangle(Brushes.Yellow, (float)(831 + (baseX + _heroOffsetX) * 72 / 910),
                            (float)(20 + (baseY + _heroOffsetY - 60) * 40 / 390), 3, 3);
                        graphics.FillRectangle(Brushes.Lime, 850, 42, 3, 3);
                    }
                    if (_battleHudRead) { BattleFrames++; _battleHudRead = false; }
                    if (!HideAllArrows && (!MissingSecondArrow || BattleFrames != 2))
                    {
                        using var gold = new SolidBrush(Color.FromArgb(230, 160, 10));
                        if (VerifiedExitArrow)
                        {
                            using var outline = new SolidBrush(Color.FromArgb(220, 200, 160));
                            graphics.FillRectangle(outline, 548, 250, 1, 40);
                            for (var row = 0; row < 40; row++) graphics.FillRectangle(gold, 550, 250 + row, 40 - Math.Abs(row - 20), 1);
                        }
                        else
                        {
                            graphics.FillRectangle(gold, 650, 310, 25, 16);
                            for (var offset = 0; offset < 25; offset++) graphics.FillRectangle(gold, 674 + offset, 298 + offset / 2, 1, 40 - offset * 3 / 2);
                        }
                    }
                }
                else if (roi.Width == 950 && ++_menuFrames > IncompleteFrames)
                {
                    using var border = new Pen(Color.FromArgb(80, 80, 80));
                    for (var row = 0; row < 4; row++) for (var column = 0; column < 2; column++)
                        graphics.DrawRectangle(border, column == 0 ? 276 : 483, 191 + row * 61, 199, 54);
                }
                else
                {
                    using var check = new Pen(Color.Lime);
                    graphics.DrawLines(check, [new Point(29, 24), new Point(32, 28), new Point(38, 16)]);
                }
            }
            var data = bitmap.LockBits(new(0, 0, roi.Width, roi.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var pixels = new byte[roi.Width * roi.Height * 3];
            try { for (var y = 0; y < roi.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * roi.Width * 3, roi.Width * 3); }
            finally { bitmap.UnlockBits(data); }
            return Task.FromResult(new ScriptPixels(roi.Width, roi.Height, pixels));
        }

        public Task ClickAsync(AutomationWindowTarget target, int x, int y, CancellationToken token)
        {
            if (InventoryTooltips && State.StartsWith("inventory-", StringComparison.Ordinal))
            {
                if (!_inventoryHoverCleared) throw new InvalidOperationException("物品提示尚未清除，不能点击被遮挡的背包操作");
                _inventoryHoverCleared = false;
            }
            if (State.StartsWith("inventory-", StringComparison.Ordinal) && (State.EndsWith("-confirm", StringComparison.Ordinal)
                || State.EndsWith("-result", StringComparison.Ordinal))) InventoryDialogClicks.Add((x, y));
            switch (State)
            {
                case "home": Actions.Add("读取存档"); State = "selection"; break;
                case "selection":
                    SelectedSave = (y - 218) / 61 * 2 + (x > 480 ? 2 : 1); Actions.Add("存档" + SelectedSave); State = KeepSelectionAfterClick ? "selection" : "world"; break;
                case "world":
                    if (SidebarExpanded && x == 937 && y == 178)
                    {
                        Actions.Add("收起日常侧栏"); _sidebarClosing = SidebarCollapseDelayFrames;
                        if (_sidebarClosing == 0) SidebarExpanded = false;
                    }
                    else if (FarmMode is not null && (!SupportsTextInput || y >= 100)) { Actions.Add("寒光市"); State = "city"; }
                    else if (x == 742 && y == 565) { Actions.Add("系统"); State = "saved"; }
                    else { Actions.Add("助理"); State = "assistant"; }
                    break;
                case "city":
                    if (SupportsTextInput && x < 200 && y < 70) { _helperReturnScene = "city"; Actions.Add("助理"); State = "assistant"; break; }
                    LevelClick = (x, y); Actions.Add("天空顶"); State = "mode"; break;
                case "mode":
                    Actions.Add(FarmMode!);
                    if (!IgnoreFirstModeClick || ++_modeClicks > 1) State = "difficulty";
                    break;
                case "difficulty":
                    DifficultyClick = (x, y); Actions.Add("地狱四"); State = "battle";
                    _battleEntryAt = Stopwatch.GetTimestamp(); OnDifficultySelected?.Invoke(); break;
                case "battle":
                    if ((x, y) == (937, 178))
                    {
                        if (BattleSidebarClicks >= BattleSidebarClicksToClose) throw new InvalidOperationException("侧栏已收起，不能重复点击");
                        BattleSidebarClicks++;
                        break;
                    }
                    if (BagFull && !BagTidied && x == 80 && y == 575)
                    { InventoryActions.Add("打开背包"); State = "inventory-genes"; break; }
                    if (x != 29 || y != 574) throw new InvalidOperationException("战后必须点关卡齿轮，不能点城镇位置");
                    Actions.Add("关卡系统"); State = StartSettingsOnDisplay && !_systemTabSelected ? "battle-display" : "battle-system"; OnBattleSystemOpened?.Invoke(); break;
                case "assistant":
                    if (SupportsTextInput && (x, y) == (872, 27)) { Actions.Add("关闭助理"); State = _helperReturnScene; break; }
                    _dailyName = DailyNames[(y - 180) / 35]; Actions.Add(_dailyName); State = "selected"; break;
                case "battle-display":
                    if ((x, y) != (280, 80)) throw new InvalidOperationException("先选择系统页签才能重玩或退出");
                    SystemTabSelections++; _systemTabSelected = true; State = "battle-system"; break;
                case "battle-system":
                    if (x == 825 && y == 44) { Actions.Add("关闭关卡系统"); State = "battle"; _quotaVisible = false; }
                    else if (ReplayHud is not null && y is >= 295 and <= 325)
                    { ReplayPoint = (x, y); Actions.Add("重玩关卡"); State = "battle-replay"; OnReplayOpened?.Invoke(); }
                    else { Actions.Add("退出关卡"); State = "battle-exit"; }
                    break;
                case "battle-replay":
                    Assert.Equal((420, 315), (x, y));
                    ReplayConfirmPoint = (x, y); Actions.Add("确定重玩关卡"); Replays++; _heroOffsetX = _heroOffsetY = 0;
                    _replayLoadingFrames = ReplayLoadingFrames;
                    _replayConfirmHoldFrames = ReplayConfirmHoldFrames;
                    State = ReplayConfirmHoldFrames > 0 ? "replay-accepted" : ReplayLoadingFrames > 0 ? "replay-loading" : "battle";
                    OnReplayConfirmed?.Invoke(); break;
                case "replay-accepted": throw new InvalidOperationException("确认已发送，不应再次点击旧弹框。");
                case "battle-exit": Actions.Add("确定退出关卡"); State = "level-result"; break;
                case "level-result":
                    if (x != 691 || y != 60) throw new InvalidOperationException("只关闭已识别的评价右上角");
                    Actions.Add("关闭评价"); State = "world"; break;
                case "selected": Actions.Add("运行"); State = "prompt"; break;
                case "prompt": Actions.Add("确定运行"); _dailySidebarCollapsed = false; State = "running"; break;
                case "saved":
                    if (x == 937 && y == 178) { Actions.Add("收起日常侧栏"); SidebarExpanded = false; _dailySidebarCollapsed = true; }
                    else if (x == 825 && y == 44) { Actions.Add("关闭系统"); State = _helperReturnScene; }
                    else { Actions.Add("退出存档"); State = "exit"; }
                    break;
                case "exit": Actions.Add("确定退出"); State = "home"; break;
                case "inventory-weapon":
                case "inventory-armor":
                case "inventory-genes":
                    if (x == 880 && y == 32) { InventoryActions.Add("关闭背包"); BagTidied = true; State = "battle"; }
                    else if (y < 100)
                    {
                        State = x < 620 ? "inventory-weapon" : x < 710 ? "inventory-armor" : "inventory-genes";
                        InventoryActions.Add(State == "inventory-weapon" ? "武器" : State == "inventory-armor" ? "装备" : "基因体");
                    }
                    else { InventoryActions.Add(State == "inventory-weapon" ? "一键拆解武器" : State == "inventory-armor" ? "一键拆解装备" : "一键分解"); State += "-confirm"; }
                    break;
                case "inventory-weapon-confirm": InventoryActions.Add("确认拆解武器"); State = "inventory-weapon-result"; break;
                case "inventory-armor-confirm": InventoryActions.Add("确认拆解装备"); State = "inventory-armor-result"; break;
                case "inventory-genes-confirm": InventoryActions.Add("确认分解"); State = "inventory-genes"; break;
                case "inventory-weapon-result": InventoryActions.Add("确认武器结果"); State = "inventory-weapon"; break;
                case "inventory-armor-result": InventoryActions.Add("确认装备结果"); State = "inventory-armor"; break;
                default: throw new InvalidOperationException("合成状态不应重复点击");
            }
            return Task.CompletedTask;
        }
        public Task HoldKeyAsync(AutomationWindowTarget target, char key, int milliseconds, CancellationToken token)
        {
            if (!_firstCalibrationPressSeen && key == 'S' && milliseconds == 50)
            {
                _firstCalibrationPressSeen = true;
                if (FirstCalibrationFrameDelayed) _calibrationFramesUntilMovement = 2;
                if (FirstCalibrationFrameDelayed || FirstCalibrationPressDropped) return RecordMovement(key, milliseconds, token);
            }
            Move(key, milliseconds);
            return RecordMovement(key, milliseconds, token);
        }
        public Task HoldKeysAsync(AutomationWindowTarget target, char first, char second, int milliseconds, CancellationToken token)
        { Move(first, milliseconds, second); return RecordMovement(first, milliseconds, token); }
        private void Move(char key, int milliseconds, char? second = null)
        {
            var baseX = StartAtLeftEdge ? 30 : PlayerAtSurveyPoint ? 574 : 320; var baseY = PlayerAtSurveyPoint ? 148 : 298;
            var beforeX = baseX + _heroOffsetX; var beforeY = baseY + _heroOffsetY;
            _heroOffsetX += key == 'D' ? milliseconds * .5 : key == 'A' ? -milliseconds * .5 : 0;
            _heroOffsetY += key == 'S' ? milliseconds * .5 : key == 'W' ? -milliseconds * .5 : 0;
            _heroOffsetX += second == 'D' ? milliseconds * .5 : second == 'A' ? -milliseconds * .5 : 0;
            _heroOffsetY += second == 'S' ? milliseconds * .5 : second == 'W' ? -milliseconds * .5 : 0;
            // 独立场景夹具：按键持续到地图边界后不再移动，跟随角色出生点而非固定出口矩形。
            _heroOffsetX = Math.Clamp(baseX + _heroOffsetX, 30, 910) - baseX;
            _heroOffsetY = Math.Clamp(baseY + _heroOffsetY, 60, 450) - baseY;
            if (CornerMaterial)
            {
                // 靠近材料才真正移除图案，防止只跑完动作、实际没有拾取的实现通过回归。
                if (Passed(850, 60))
                    CornerMaterialCollected = true;
            }
            if (VisibleMaterialDuringRise)
            {
                if (Passed(492, 174))
                    EarlyMaterialCollected = true;
            }
            if (ExposeSecondMaterial && EarlyMaterialCollected)
            {
                if (Passed(662, 254))
                    SecondMaterialCollected = true;
            }
            // 斜向输入按真实线段计算拾取，不能把线段外接矩形里的物品都当成已捡。
            bool Passed(double targetX, double targetY)
            {
                var dx = baseX + _heroOffsetX - beforeX; var dy = baseY + _heroOffsetY - beforeY;
                var length = dx * dx + dy * dy;
                var t = length == 0 ? 0 : Math.Clamp(((targetX - beforeX) * dx + (targetY - beforeY) * dy) / length, 0, 1);
                return Math.Pow(beforeX + t * dx - targetX, 2) + Math.Pow(beforeY + t * dy - targetY, 2) <= 24 * 24;
            }
        }
        private Task RecordMovement(char key, int milliseconds, CancellationToken token)
        { if (BagFull && !BagTidied) TidiedBeforeMovement = false; Movements++; MovementKeys.Add(key); MovementDurations.Add(milliseconds); OnMovement?.Invoke(); MovementObserved?.Invoke(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        private static bool Intersects(ScriptRect a, ScriptRect b) => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
    }
}
