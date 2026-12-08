using System.Globalization;
using System.Runtime.InteropServices;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;

/// <summary>指定窗口验收；全跳过、八档战斗、末关九档复查和当前关卡退关分别运行，不关闭账号。</summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try { await RunAsync(args); return 0; }
        catch (Exception error)
        {
            Console.Error.WriteLine("修罗验收未完成：" + error.GetType().Name);
            var method = new System.Diagnostics.StackTrace(error).GetFrame(0)?.GetMethod();
            Console.Error.WriteLine(method?.DeclaringType?.Name + "." + method?.Name);
            if (error.Data["ScriptVisionCode"] is string code) Console.Error.WriteLine(code);
            // 只补充执行器的固定失败原因，不回显任意视觉文本或外部异常正文。
            if (error.Message.StartsWith("所选修罗难度", StringComparison.Ordinal)
                || error.Message.StartsWith("修罗难度页或关卡", StringComparison.Ordinal)
                || error.Message.StartsWith("修罗难度已", StringComparison.Ordinal)
                || error.Message.StartsWith("验收拒绝", StringComparison.Ordinal)
                || error.Message.StartsWith("未能确认", StringComparison.Ordinal)
                || error.Message.StartsWith("输入前截图", StringComparison.Ordinal)
                || error.Message.StartsWith("识别到多个", StringComparison.Ordinal)
                || error.Message.StartsWith("未确认城镇", StringComparison.Ordinal)) Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static async Task RunAsync(string[] args)
    {
        // 与后台视觉组件使用相同物理像素，避免150%桌面缩放下尺寸诊断被虚拟化。
        SetProcessDPIAware();
        if (args.Length != 4 && !(args.Length == 5 && args[4] is "--battle-eight" or "--cancel-revive-once" or "--exit-only" or "--last-stage-nine" or "--bailu-retry"))
            throw new ArgumentException("containerPid nativePid output componentDirectory [--battle-eight|--cancel-revive-once|--exit-only|--last-stage-nine|--bailu-retry]");
        var battleEight = args.Length == 5 && args[4] == "--battle-eight";
        var cancelOnly = args.Length == 5 && args[4] == "--cancel-revive-once";
        var exitOnly = args.Length == 5 && args[4] == "--exit-only";
        var lastStageNine = args.Length == 5 && args[4] == "--last-stage-nine";
        var bailuRetry = args.Length == 5 && args[4] == "--bailu-retry";
        var container = int.Parse(args[0], CultureInfo.InvariantCulture);
        var native = int.Parse(args[1], CultureInfo.InvariantCulture);
        var output = Path.GetFullPath(args[2]); Directory.CreateDirectory(output);
        var found = new List<nint>();
        EnumWindows((root, argument) =>
        {
            _ = GetWindowThreadProcessId(root, out var owner);
            if (owner != container) return true;
            EnumChildWindows(root, (child, childArgument) =>
            {
                _ = GetWindowThreadProcessId(child, out var pid);
                var name = new char[128]; var length = GetClassNameW(child, name, name.Length);
                if (pid == native && new string(name, 0, length) == "MacromediaFlashPlayerActiveX") found.Add(child);
                return true;
            }, 0);
            return true;
        }, 0);
        Console.WriteLine("指定Flash窗口数：" + found.Count);
        if (found.Count != 1 || !GetClientRect(found[0], out var rect))
            throw new InvalidOperationException("未找到唯一的目标。");
        Console.WriteLine($"目标尺寸：{rect.Right}×{rect.Bottom}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(battleEight ? 40 : 4));
        var stopPath = Path.Combine(output, "stop");
        var watchStop = WatchStopAsync(stopPath, timeout);
        // 只用诊断目录内的虚构账号签发会话，不接触真实账号库；释放时不关闭实际窗口。
        await using var launcher = new LauncherModule(new SqliteGameProfileRepository(Path.Combine(output, "fake.db")), new BoundRuntime(container, native, found[0]));
        await launcher.InitializeAsync(timeout.Token);
        var profile = await launcher.CreateProfileAsync("虚构诊断会话", timeout.Token);
        var session = (await launcher.StartAutomationSessionAsync(profile.Id, timeout.Token))!;
        await using var shared = new SharedScriptVision(Path.GetFullPath(args[3]));
        var executor = new OfficialScriptExecutor(new AcceptanceVision(shared, battleEight, exitOnly, lastStageNine, bailuRetry, output), trace: item =>
            File.AppendAllText(Path.Combine(output, "trace.jsonl"), System.Text.Json.JsonSerializer.Serialize(item) + Environment.NewLine));
        var reportPath = Path.Combine(output, battleEight ? "eight-result.txt" : "skip-result.txt");
        string? lastStage = null;
        await executor.BeginAsync(timeout.Token);
        try
        {
            if (bailuRetry)
            {
                await VerifyBailuRetryAsync(executor, shared, session, timeout.Token);
                return;
            }
            if (exitOnly)
            {
                // 先只读确认已通关，再调用同一生产退关方法；不遍历地图、不选难度、不开战。
                var target = await session.GetTargetAsync(timeout.Token);
                var frame = await shared.ReadAsync(target, new(0, 0, 950, 600), timeout.Token);
                var pixels = await shared.PixelsAsync(target, new(0, 0, 950, 600), frame.SnapshotId, timeout.Token);
                if (SkyTopSceneVision.FindBattleExitArrow(pixels) is null
                    || SkyTopSceneVision.HasShuraBlockingPanel(pixels, SkyTopSceneVision.HasClearBanner(frame.Text))
                    || ShuraSceneVision.HasRevive(frame)) throw new InvalidOperationException("未能确认已通关战场。");
                var create = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var context = create.Invoke(executor, [session, (Action<string, ScriptRunState>)((stage, _) => Console.WriteLine(stage)), timeout.Token]);
                var exit = typeof(OfficialScriptExecutor).GetMethod("ExitShuraBattleAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var cleared = await (Task<bool>)exit.Invoke(executor, [context])!;
                File.WriteAllText(Path.Combine(output, "exit-result.txt"), cleared ? "已退出关卡并返回修罗列表。" : "退关期间战败，已取消复活。");
                if (!cleared) throw new InvalidOperationException("未能确认成功退关。");
                Console.WriteLine("已退出关卡并返回修罗列表。");
                return;
            }
            if (cancelOnly)
            {
                var target = await session.GetTargetAsync(timeout.Token);
                var frame = await shared.ReadAsync(target, new(255, 135, 440, 220), timeout.Token);
                if (!frame.Text.Any(line => line.Text.Contains("重生石", StringComparison.Ordinal) && line.Text.Contains("复活主角", StringComparison.Ordinal))
                    || !frame.Text.Any(line => line.Text == "取消" && line.Bounds.X is >= 480 and <= 570 && line.Bounds.Y is >= 290 and <= 340))
                    throw new InvalidOperationException("未能确认复活取消弹窗。");
                await shared.ClickAsync(target, 530, 315, timeout.Token);
                await shared.ReleaseTargetAsync(target);
                Console.WriteLine("已取消本次复活，未使用重生石。");
                return;
            }
            await executor.FarmShuraAsync(session, new(battleEight ? 8 : lastStageNine ? 9 : null), (stage, _) =>
            {
                if (stage == lastStage) return;
                lastStage = stage;
                File.AppendAllText(reportPath, stage + Environment.NewLine);
                Console.WriteLine(stage);
            }, timeout.Token);
        }
        finally { await executor.ReleaseAsync(session); await executor.EndAsync(); await timeout.CancelAsync(); await watchStop; }
    }

    /// <summary>按当前列表确认白鹭镇，只执行九档一败一重进，第二场有战斗画面即交还。</summary>
    private static async Task VerifyBailuRetryAsync(OfficialScriptExecutor executor, SharedScriptVision vision,
        AutomationGameSession session, CancellationToken token)
    {
        const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(OfficialScriptExecutor);
        var context = type.GetMethod("Create", Instance)!.Invoke(executor,
            [session, (Action<string, ScriptRunState>)((stage, _) => Console.WriteLine(stage)), token]);
        var ensure = type.GetMethod("EnsureShuraListAsync", Static)!;
        Task EnsureAsync(bool cancelled) => (Task)ensure.Invoke(null, [context, false, cancelled])!;
        var target = await session.GetTargetAsync(token);
        var slot = ShuraSceneVision.LoadStages().Single(stage => (stage.X, stage.Y) == (451, 294));
        var map = slot with { Name = "白鹭镇" };
        var revive = await vision.ReadAsync(target, ShuraSceneVision.ReviveMenu, token);
        if (!ShuraSceneVision.HasRevive(revive)) await EnsureAsync(false);
        var enter = type.GetMethod("EnterShuraAsync", Instance)!;
        var click = type.GetMethod("ClickShuraDifficultyAsync", Instance)!;
        async Task StartBattleAsync()
        {
            var menu = await vision.ReadAsync(target, ShuraSceneVision.Menu, token);
            if (!ShuraSceneVision.HasList(menu) || ShuraSceneVision.ReadStageName(menu.Text, slot) != map.Name)
                throw new InvalidOperationException("未能确认当前白鹭镇入口。");
            await (Task<(int Difficulty, string Name)>)enter.Invoke(executor, [context, map, new ShuraFarmOptions(9)])!;
            await (Task)click.Invoke(executor, [context, map, 9])!;
            Console.WriteLine("已点击白鹭镇修罗九。");
        }
        if (!ShuraSceneVision.HasRevive(revive)) await StartBattleAsync();
        var fight = (Task)type.GetMethod("FightShuraAsync", Instance)!.Invoke(executor, [context])!;
        await fight;
        if (fight.GetType().GetProperty("Result")?.GetValue(fight)?.ToString() != "Defeated")
            throw new InvalidOperationException("未能确认白鹭镇战败并取消复活。");
        await EnsureAsync(true);
        await StartBattleAsync();
        for (var observation = 0; observation < 20; observation++)
        {
            var frame = await vision.ReadAsync(target, SkyTopSceneVision.BattleHud, token);
            if (BattleTimeLimit.ReadSeconds(frame.Text) is not null)
            { Console.WriteLine("已确认第二次进入白鹭镇修罗九战场。"); return; }
            await Task.Delay(200, token);
        }
        throw new InvalidOperationException("未能确认第二次进入白鹭镇战场。");
    }

    /// <summary>验收可通过本次输出目录的stop文件停止，不依赖关闭用户游戏进程。</summary>
    private static async Task WatchStopAsync(string path, CancellationTokenSource stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (File.Exists(path)) { await stop.CancelAsync(); return; }
                await Task.Delay(300, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    /// <summary>按验收模式限制入口、难度与收尾坐标；末关复查保留同帧战斗证据，不读取真实账号库。</summary>
    private sealed class AcceptanceVision(IScriptVision inner, bool battleEight, bool exitOnly, bool lastStageNine, bool bailuRetry, string output) : IScriptVision
    {
        private ScriptVisionFrame? _hud;
        private long _lastEvidenceSnapshot;
        private int _evidenceFrames;
        private int _unfinishedCandidates;
        private int _afterCancelFrames;
        private bool _cancelled;
        public bool SupportsBattleAi => inner.SupportsBattleAi;
        public Task BeginAsync(CancellationToken token) => inner.BeginAsync(token);
        public Task EndAsync() => inner.EndAsync();
        public Task ReleaseTargetAsync(AutomationWindowTarget target) => inner.ReleaseTargetAsync(target);
        public async Task<ScriptVisionFrame> ReadAsync(AutomationWindowTarget target, ScriptRect region, CancellationToken token,
            long snapshotId = 0, ScriptTextStyle style = ScriptTextStyle.Normal)
        {
            var frame = await inner.ReadAsync(target, region, token, snapshotId, style);
            if ((lastStageNine || bailuRetry) && region == SkyTopSceneVision.BattleHud) _hud = frame;
            if (bailuRetry && _cancelled && snapshotId == 0 && _afterCancelFrames++ < 12)
                Console.WriteLine($"取消后第{_afterCancelFrames}帧 城镇={ShuraSceneVision.HasTownEntry(frame)} 战斗计时={BattleTimeLimit.ReadSeconds(frame.Text)}");
            return frame;
        }
        public async Task<ScriptPixels> PixelsAsync(AutomationWindowTarget target, ScriptRect region, long snapshotId, CancellationToken token)
        {
            var pixels = await inner.PixelsAsync(target, region, snapshotId, token);
            if ((!lastStageNine && !bailuRetry) || region != ShuraSceneVision.Full || _hud?.SnapshotId != snapshotId || _lastEvidenceSnapshot == snapshotId) return pixels;
            _lastEvidenceSnapshot = snapshotId;
            var arrow = SkyTopSceneVision.FindBattleExitArrow(pixels);
            var boss = BossHealthVision.IsVisible(pixels);
            var round = SkyTopSceneVision.ReadRound(_hud.Text);
            var conflict = arrow is not null && (boss || round is not null && round.Finished < round.Total);
            _unfinishedCandidates = conflict ? _unfinishedCandidates + 1 : 0;
            var evidence = new { frame = ++_evidenceFrames, arrow, boss, round, conflict };
            File.AppendAllText(Path.Combine(output, "battle-evidence.jsonl"), System.Text.Json.JsonSerializer.Serialize(evidence) + Environment.NewLine);
            if (arrow is not null || _evidenceFrames <= 2)
            {
                using var image = OfficialScriptExecutor.ToBitmap(pixels);
                image.Save(Path.Combine(output, $"battle-{_evidenceFrames:D3}.png"), System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(evidence));
            }
            // 冲突持续两帧时先保留现场，避免把尚在战斗中的诊断关卡提前退出。
            if (lastStageNine && _unfinishedCandidates >= 2) throw new InvalidOperationException("未能确认出口：首领或波次仍未结束，已保留现场。");
            return pixels;
        }
        public Task<ScriptRect?> FindImageAsync(AutomationWindowTarget target, ScriptRect region, byte[] image, CancellationToken token)
            => throw new InvalidOperationException("跳过验证不应匹配掉落。");
        public Task ClickAsync(AutomationWindowTarget target, int x, int y, CancellationToken token)
        {
            if (bailuRetry)
            {
                var allowedRetry = (x, y) is (226, 45) or (451, 294) or (530, 315) or (405, 456) or (691, 60)
                    || (x, y) == ShuraSceneVision.DifficultyPoint(9);
                if (!allowedRetry) throw new InvalidOperationException($"验收拒绝同关重进以外的坐标 {x},{y}。");
                if ((x, y) == (530, 315)) _cancelled = true;
                return inner.ClickAsync(target, x, y, token);
            }
            if (lastStageNine)
            {
                // 当前仅补查右列最后一关；其他入口、其他难度和拾取操作均拒绝。
                var lastAllowed = (x, y) is (861, 446) or (370, 402) or (680, 126) or (872, 27) or (226, 45)
                    or (29, 574) or (280, 80) or (470, 356) or (420, 315) or (405, 456) or (530, 315)
                    or (742, 565) or (825, 44) or (790, 55)
                    || x is >= 390 and <= 550 && y is >= 210 and <= 270
                    || x is >= 350 and <= 600 && y is >= 290 and <= 350;
                return lastAllowed ? inner.ClickAsync(target, x, y, token) : throw new InvalidOperationException("验收拒绝最后一关以外的坐标。");
            }
            if (exitOnly)
            {
                // 只允许本关退出链；即使执行器改动，也不能选择下一关或消费道具。
                var exitAllowed = (x, y) is (29, 574) or (280, 80) or (470, 356) or (420, 315)
                    or (405, 456) or (226, 45) or (530, 315);
                return exitAllowed ? inner.ClickAsync(target, x, y, token) : throw new InvalidOperationException("验收拒绝退关以外的坐标。");
            }
            var allowed = (x, y) is (680, 126) or (872, 27) or (226, 45) or (790, 55) or (742, 565) or (280, 80) or (825, 44)
                || x is >= 390 and <= 550 && y is >= 210 and <= 270
                || x is >= 350 and <= 600 && y is >= 290 and <= 350
                || battleEight && ((x, y) is (226, 45) or (584, 347) or (530, 315) or (280, 80) or (825, 44) or (405, 456) or (29, 574) or (470, 356) or (420, 315)
                    || x is 370 or 584 && y >= 182 && y <= 347 && (y - 182) % 55 == 0
                    || x is 451 or 861 && y >= 104 && y <= 446 && (y - 104) % 38 == 0);
            return allowed ? inner.ClickAsync(target, x, y, token) : throw new InvalidOperationException("验收拒绝未授权的坐标。");
        }
        public Task ToggleBattleAiAsync(AutomationWindowTarget target, CancellationToken token)
            => battleEight || lastStageNine || bailuRetry ? inner.ToggleBattleAiAsync(target, token) : throw new InvalidOperationException("跳过验收不能切换AI。");
    }

    private sealed class BoundRuntime(int container, int native, nint handle) : IAutomationGameRuntime
    {
        public Task<GamePageResolution> ResolveGamePageAsync() => throw new NotSupportedException();
        public Task<IGameSession> StartAsync(GameProfile profile, CancellationToken token = default)
            => Task.FromResult<IGameSession>(new BoundSession(profile.Id, container, native, handle));
        public Task<IGameSession> StartAutomationAsync(GameProfile profile, CancellationToken token = default) => StartAsync(profile, token);
    }

    /// <summary>诊断只借用目标句柄，不调整倍率、窗口或实际进程的生命周期。</summary>
    private sealed class BoundSession(Guid profile, int container, int native, nint handle) : IAutomationGameSession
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
        public Task<AutomationWindowTarget> GetTargetAsync(CancellationToken token = default)
            => Task.FromResult(new AutomationWindowTarget(Id, profile, container, native, handle.ToInt64(), 950, 600));
    }

    private delegate bool WindowCallback(nint window, nint argument);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint argument);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint argument);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int capacity);
}
