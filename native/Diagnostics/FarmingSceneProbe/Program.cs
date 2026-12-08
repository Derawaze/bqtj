using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;
using BqtjLauncher.Runtime.Flash;

/// <summary>授权现场的像素校准；显式指定容器及原生PID，战后限额模式复用执行器，不访问生产账号库。</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
    private static async Task<int> Main(string[] args)
    {
        // 与原生视觉进程一致使用物理像素，避免150%桌面缩放把950×600误读为633×400。
        SetProcessDPIAware();
        try { await RunAsync(args); return 0; }
        catch (Exception error)
        {
            // 无交互桌面或目标已关闭是诊断失败，不应触发Windows应用程序崩溃弹窗。
            // 仅回报视觉层白名单错误码，不输出可能包含用户路径或OCR正文的异常消息。
            var code = error.Data["ScriptVisionCode"] as string;
            if (args.Contains("--shura-plan-verify") && error.Message.StartsWith("未能确认", StringComparison.Ordinal)) Console.Error.WriteLine(error.Message);
            Console.Error.WriteLine($"现场诊断未完成（{error.GetType().Name}{(code is null ? string.Empty : "/" + code)}），请确认目标窗口、进程和桌面会话。");
            return 1;
        }
    }

    private static async Task RunAsync(string[] args)
    {
        if (args.Length == 2 && args[0] == "--sky-top-parts-offline")
        {
            // 只回放游戏画面，比较人物、出口、装备命中与最终选中的拾取区。
            var pixels = LoadPixels(args[1]);
            var player = SkyTopSceneVision.FindPlayer(pixels);
            var arrow = SkyTopSceneVision.FindExitArrow(pixels) ?? SkyTopSceneVision.FindBattleExitArrow(pixels);
            var catalog = SkyTopDropVision.Load("天空顶", SkyTopDropVision.PartsPurpose);
            var drops = SkyTopDropVision.Find(pixels, player, arrow, catalog, sceneHeight: 545);
            var area = SkyTopFixedSweep.PartsPickupArea(drops, player);
            Console.WriteLine(JsonSerializer.Serialize(new { player, arrow, area, drops, sidebarExpanded = OfficialScriptExecutor.HasBattleSidebar(pixels) }, JsonOptions));
            if (player is null || arrow is null || area is null)
                throw new InvalidOperationException("装备堆未进入拾取路线。");
            return;
        }
        if (args.Length is 2 or 3 && args[0] == "--cangmu-offline")
        {
            var pixels = LoadPixels(args[1]);
            var map = CangMuLootNavigation.ReadMap(pixels);
            var catalog = SkyTopDropVision.Load("苍木道");
            var speed = args.Length == 3 ? decimal.Parse(args[2], CultureInfo.InvariantCulture) : 1m;
            var canMove = map.Platforms is not null && (map.Player is not null || map.Friends.Length > 0);
            Console.WriteLine(JsonSerializer.Serialize(new { ai = SkyTopSceneVision.ReadBattleAi(pixels), blocking = SkyTopSceneVision.HasBlockingPanel(pixels), map, hero = CangMuLootNavigation.FindHero(pixels, map),
                bodies = SkyTopSceneVision.FindPlayerCandidates(pixels, 540),
                drops = SkyTopDropVision.Find(pixels, null, null, catalog, 550),
                next = canMove ? new CangMuLootNavigation(catalog, SpeedMultiplier.Create(speed).Value).Next(pixels, map) : null }, JsonOptions));
            return;
        }
        if (args.Length == 6 && args[0] == "--scores")
        {
            // 只读比较指定区域的本体图案与锚点误差，区分资源样式不匹配和天气覆盖，不调整生产阈值。
            var image = LoadPixels(args[1]);
            var region = args.Skip(2).Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            var scoreMethod = typeof(SkyTopDropVision).GetMethod("Score", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            foreach (var pattern in SkyTopDropVision.Load("天空顶").Patterns.Where(item => item.Kind is SkyTopDropVision.DropKind.ColdGem or SkyTopDropVision.DropKind.HadesCodex or SkyTopDropVision.DropKind.GuardGem))
            {
                var best = (score: double.MinValue, x: 0, y: 0, error: 0);
                for (var y = region[1]; y < region[1] + region[3] && y < image.Height - pattern.Height; y++)
                    for (var x = region[0]; x < region[0] + region[2] && x < image.Width - pattern.Width; x++)
                    {
                        var score = (double)scoreMethod.Invoke(null, [image, x, y, pattern])!;
                        if (score <= best.score) continue;
                        var anchor = pattern.Anchor; var offset = ((y + anchor.Y) * image.Width + x + anchor.X) * 3;
                        best = (score, x, y, Math.Abs(image.Bgr[offset] - anchor.B) + Math.Abs(image.Bgr[offset + 1] - anchor.G) + Math.Abs(image.Bgr[offset + 2] - anchor.R));
                    }
                Console.WriteLine(JsonSerializer.Serialize(new { pattern.Name, pattern.Width, pattern.Height, best.score, best.x, best.y, anchorError = best.error }, JsonOptions));
            }
            return;
        }
        if (args.Length == 3 && args[0] == "--shura-offline")
        {
            // 回放已保存的列表截图核对跳关前后周记录，不重新打开面板或干扰正在运行的脚本。
            var pixels = LoadPixels(args[1]);
            var text = JsonSerializer.Deserialize<ScriptText[]>(File.ReadAllText(Path.GetFullPath(args[2])))!;
            var records = ShuraSceneVision.LoadStages().Select(stage => new
            { stage.Name, record = ShuraSceneVision.ReadRecord(text, stage, pixels) });
            Console.WriteLine(JsonSerializer.Serialize(records, JsonOptions));
            return;
        }
        if (args.Length == 3 && args[0] == "--quota-offline")
        {
            var text = JsonSerializer.Deserialize<ScriptText[]>(File.ReadAllText(Path.GetFullPath(args[2])))!;
            Console.WriteLine(JsonSerializer.Serialize(SkyTopSceneVision.ReadQuota(LoadPixels(args[1]), text), JsonOptions));
            return;
        }
        if (args.Length >= 2 && args[0] == "--mini")
        {
            foreach (var path in args.Skip(1))
            {
                var pixels = LoadPixels(path); var region = new ScriptRect(810, 25, 116, 41);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ai = SkyTopSceneVision.ReadBattleAi(pixels),
                    green = SkyTopMiniMap.Find(pixels, region, false),
                    red = SkyTopMiniMap.Find(pixels, region, true)
                }, JsonOptions));
            }
            return;
        }
        if (args.Length == 3 && args[0] == "--motion")
        {
            var motion = new SkyTopSceneMotion();
            foreach (var path in args.Skip(1))
            {
                var pixels = LoadPixels(path);
                var player = SkyTopSceneVision.FindPlayer(pixels); var arrow = SkyTopSceneVision.FindExitArrow(pixels);
                var drops = SkyTopDropVision.Find(pixels, player, arrow);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var offset = motion.Observe(pixels, drops, player, arrow);
                Console.WriteLine(JsonSerializer.Serialize(new { player, offset, motion.HasEstimate, motion.Registration, milliseconds = elapsed.Elapsed.TotalMilliseconds }, JsonOptions));
            }
            return;
        }
        if (args.Length == 3 && args[0] == "--offline")
        {
            using var original = new System.Drawing.Bitmap(Path.GetFullPath(args[1]));
            using var bitmap = new System.Drawing.Bitmap(original.Width, original.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) graphics.DrawImageUnscaled(original, 0, 0);
            var data = bitmap.LockBits(new(0, 0, bitmap.Width, bitmap.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var bytes = new byte[bitmap.Width * bitmap.Height * 3];
            try { for (var row = 0; row < bitmap.Height; row++) Marshal.Copy(data.Scan0 + row * data.Stride, bytes, row * bitmap.Width * 3, bitmap.Width * 3); }
            finally { bitmap.UnlockBits(data); }
            var pixels = new ScriptPixels(bitmap.Width, bitmap.Height, bytes);
            var text = JsonSerializer.Deserialize<ScriptText[]>(File.ReadAllText(Path.GetFullPath(args[2])))!;
            var arrow = SkyTopSceneVision.FindExitArrow(pixels, out var shapes);
            var player = SkyTopSceneVision.FindPlayer(pixels);
            var scan = System.Diagnostics.Stopwatch.StartNew();
            var drops = SkyTopDropVision.Find(pixels, player, arrow);
            var scanMilliseconds = scan.Elapsed.TotalMilliseconds;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                round = SkyTopSceneVision.ReadRound(text),
                clockSeconds = BattleTimeLimit.ReadSeconds(text),
                battleTimedOut = BattleTimeLimit.IsExpired(text),
                player,
                arrow,
                shuraArrow = SkyTopSceneVision.FindBattleExitArrow(pixels),
                blockingPanel = SkyTopSceneVision.HasBlockingPanel(pixels),
                shuraBlockingPanel = SkyTopSceneVision.HasShuraBlockingPanel(pixels, SkyTopSceneVision.HasClearBanner(text)),
                shapes,
                scanMilliseconds,
                drops
            }, JsonOptions));
            // 分类图仅供本地核验；不发送走位，也不把整幅用户画面加入源码。
            using var annotated = new System.Drawing.Bitmap(bitmap.Width + 330, Math.Max(bitmap.Height, 90 + drops.Count * 52));
            using (var graphics = System.Drawing.Graphics.FromImage(annotated))
            using (var font = new System.Drawing.Font("Microsoft YaHei", 11))
            {
                graphics.Clear(System.Drawing.Color.FromArgb(15, 23, 35));
                graphics.DrawImageUnscaled(bitmap, 0, 0);
                graphics.DrawString("物品分类（只观察，不拾取）", font, System.Drawing.Brushes.White, 960, 15);
                for (var index = 0; index < drops.Count; index++)
                {
                    var drop = drops[index];
                    var color = drop.Required ? System.Drawing.Color.Lime : System.Drawing.Color.Orange;
                    using var pen = new System.Drawing.Pen(color, 2);
                    using var brush = new System.Drawing.SolidBrush(color);
                    graphics.DrawRectangle(pen, drop.Bounds.X, drop.Bounds.Y, drop.Bounds.Width, drop.Bounds.Height);
                    graphics.DrawString((index + 1).ToString(CultureInfo.InvariantCulture), font, brush, drop.Bounds.X, Math.Max(0, drop.Bounds.Y - 20));
                    graphics.DrawString($"{index + 1}. {drop.Name}{(drop.Overlapping ? "（重叠区域）" : "")}\n    {(drop.Required ? "优先材料" : "顺带 / 不绕路")}", font, brush, 960, 55 + index * 52);
                }
            }
            annotated.Save(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "classified.png"), System.Drawing.Imaging.ImageFormat.Png);
            return;
        }
        if (args.Length == 4 && args[0] == "--daily-offline")
        {
            // 回放日常标题的真实OCR和同帧像素，同时检查进度与绿色状态标记，不连接游戏。
            using var image = new System.Drawing.Bitmap(Path.GetFullPath(args[1]));
            using var document = JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(args[2])));
            var lines = document.RootElement.GetProperty("filtered").EnumerateArray().Select(line =>
            {
                var box = line.GetProperty("box").EnumerateArray().Select(value => value.GetInt32()).ToArray();
                return new OcrLine(line.GetProperty("text").GetString()!, new(box[0], box[1], box[2], box[3]), line.GetProperty("score").GetDouble());
            }).ToArray();
            var progress = BqtjLauncher.Domain.DailyScriptProgressParser.Parse(lines.Select(line => line.Text), args[3]);
            var completed = GreenScriptVision.FindCompletedHeader(image, lines, out var diagnostic, args[3]) is not null;
            Console.WriteLine(JsonSerializer.Serialize(new { progress, completed, diagnostic }, JsonOptions));
            if (progress is null || !completed) throw new InvalidOperationException("日常完成标题未匹配。");
            return;
        }
        if (args.Length is < 4 or > 6) throw new ArgumentException("containerPid nativePid output componentDirectory [templates] [features]");
        var container = int.Parse(args[0], CultureInfo.InvariantCulture); var native = int.Parse(args[1], CultureInfo.InvariantCulture);
        var output = Path.GetFullPath(args[2]); Directory.CreateDirectory(output);
        var watching = args.Length == 6 && args[4] == "--watch";
        var daily = args.Length == 5 && args[4] == "--daily";
        var system = args.Length == 5 && args[4] == "--system";
        var mode = args.Length == 5 && args[4] == "--mode";
        var quota = args.Length == 5 && args[4] == "--quota";
        var mapQuota = args.Length == 5 && args[4] is "--map-quota" or "--map-quota-jitter" or "--map-quota-state";
        var mapQuotaJitter = mapQuota && args[4] == "--map-quota-jitter";
        var saveTitle = args.Length == 5 && args[4] == "--save-title";
        var shura = args.Length == 5 && args[4] == "--shura";
        var frames = watching ? int.Parse(args[5], CultureInfo.InvariantCulture) : daily ? 4 : 1;
        if (frames is < 1 or > 60) throw new ArgumentException("只读连续采样帧数为1～60。");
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
        if (found.Count != 1)
        {
            Console.Error.WriteLine($"指定Flash窗口数：{found.Count}");
            throw new InvalidOperationException("没有唯一的指定Flash窗口。");
        }
        var target = new AutomationWindowTarget(Guid.NewGuid(), Guid.NewGuid(), container, native, found[0].ToInt64(), 950, 600);
        if (mapQuota)
        {
            GetClientRect(found[0], out var size);
            Console.WriteLine($"目标画面：{size.Right}×{size.Bottom}");
            if (size.Right != 950 || size.Bottom != 600) throw new InvalidOperationException("请先将游戏画面设为100%。");
            if (args[4] == "--map-quota-state")
            {
                // 只读核对测试前提，不启动视觉工作进程，不发送任何窗口消息。
                if (!GetCursorPos(out var point)) throw new InvalidOperationException("无法读取系统鼠标位置。");
                ScreenToClient(found[0], ref point);
                var foreground = GetForegroundWindow();
                if (GetWindowThreadProcessId(foreground, out var owner) == 0)
                    throw new InvalidOperationException("无法确认前台窗口。");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    cursorOutside = point.X < 0 || point.X >= 950 || point.Y < 0 || point.Y >= 600,
                    backgroundWindow = owner != container,
                    visible = IsWindowVisible(found[0])
                }));
                return;
            }
        }
        await using var vision = new SharedScriptVision(Path.GetFullPath(args[3]));
        await vision.BeginAsync(default);
        try
        {
            if (args.Length == 5 && args[4] == "--capture-frame")
            {
                // 只保存指定窗口的原始游戏区，用于离线复查掉落与站位。
                var frame = await vision.CaptureAsync(target, default);
                using var bitmap = OfficialScriptExecutor.ToBitmap(frame.Pixels);
                bitmap.Save(Path.Combine(output, "scene.png"), System.Drawing.Imaging.ImageFormat.Png);
                return;
            }
            if (args.Length == 5 && args[4] == "--material-editor-read")
            {
                // 同帧比较编辑器默认标题的旧裁剪和带周围背景的裁剪，不操作编辑器。
                var regions = new ScriptRect[] { new(330, 115, 310, 40), new(310, 100, 340, 180), new(0, 0, 950, 600) };
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    long snapshot = 0;
                    foreach (var region in regions)
                    {
                        var frame = await vision.ReadAsync(target, region, default, snapshot);
                        snapshot = frame.SnapshotId;
                        var title = frame.Text.Where(line => line.Bounds.X is >= 330 and < 630 && line.Bounds.Y is >= 115 and < 155)
                            .Where(line => line.Text.Contains("脚本", StringComparison.Ordinal) || line.Text.Contains('《'));
                        Console.WriteLine(JsonSerializer.Serialize(new { attempt, region, title }));
                    }
                }
                return;
            }
            if (args.Length == 5 && args[4] == "--material-editor-save")
            {
                // 只续接现场的单行默认草稿或已写好的预设，保存后留在助理面板，不运行脚本。
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var initial = await vision.ReadAsync(target, new(0, 0, 950, 600), timeout.Token);
                if ((OfficialScriptExecutor.FindBlankMaterialDraftTitle(initial) is null && OfficialScriptExecutor.FindMaterialPresetTitle(initial) is null)
                    || !initial.Text.Any(line => line.Text == "完成编辑" && line.Bounds.X is >= 550 and < 650 && line.Bounds.Y is >= 70 and < 115))
                    throw new InvalidOperationException("现场不是可续接的辅助脚本草稿。");
                var executor = new OfficialScriptExecutor(vision);
                var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                var create = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                void Stage(string stage, ScriptRunState state) => Console.WriteLine(stage);
                var context = create.Invoke(executor, [session, (Action<string, ScriptRunState>)Stage, timeout.Token]);
                var save = typeof(OfficialScriptExecutor).GetMethod("CompleteMaterialHelperEditorAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                await (Task)save.Invoke(executor, [context])!;
                var list = await vision.ReadAsync(target, new(90, 70, 210, 340), timeout.Token);
                if (!list.Text.Any(line => line.Text == MaterialPreparationScript.Name))
                    throw new InvalidOperationException("完成编辑后，列表未核对到辅助脚本。");
                Console.WriteLine("辅助刷材料脚本已保存并出现在列表。");
                return;
            }
            if (args.Length == 5 && args[4] == "--battle-clock-series")
            {
                // 同帧比较完整HUD与旧数字补读裁剪；只读，不发按键或切换游戏页面。
                var rows = new List<object>();
                for (var index = 0; index < 8; index++)
                {
                    var hud = await vision.ReadAsync(target, new(800, 0, 150, 75), default);
                    var small = await vision.ReadAsync(target, new(840, 0, 80, 30), default, hud.SnapshotId, ScriptTextStyle.QuotaCounter);
                    var wide = await vision.ReadAsync(target, BattleTimeLimit.ClockRegion, default, hud.SnapshotId, ScriptTextStyle.QuotaCounter);
                    var row = new { index, hud = hud.Text.Where(line => line.Text.Any(char.IsDigit)), small = small.Text, wide = wide.Text,
                        hudSeconds = BattleTimeLimit.ReadSeconds(hud.Text), smallSeconds = BattleTimeLimit.ReadSeconds(small.Text), wideSeconds = BattleTimeLimit.ReadSeconds(wide.Text) };
                    rows.Add(row); Console.WriteLine(JsonSerializer.Serialize(row, JsonOptions));
                }
                File.WriteAllText(Path.Combine(output, "clock-comparison.json"), JsonSerializer.Serialize(rows, JsonOptions));
                return;
            }
            if (args.Length == 5 && args[4] is "--shura-plan-verify" or "--shura-plan-read")
            {
                // 只读模式复核本轮名称与周记录；校验模式另逐项开关难度页，不选择难度、不进入战斗。
                var executor = new OfficialScriptExecutor(vision);
                var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var initial = await vision.ReadAsync(target, ShuraSceneVision.DifficultyMenu, limit.Token);
                if (ShuraSceneVision.HasDifficulty(initial))
                {
                    if (args[4] == "--shura-plan-read") throw new InvalidOperationException("只读计划要求当前停在修罗列表。");
                    await vision.ClickAsync(target, 680, 126, limit.Token); await Task.Delay(250, limit.Token);
                }
                var context = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(executor, [session, (Action<string, ScriptRunState>)((_, _) => { }), limit.Token]);
                if (args[4] == "--shura-plan-verify")
                {
                    var list = await vision.ReadAsync(target, ShuraSceneVision.Menu, limit.Token);
                    if (!ShuraSceneVision.HasList(list)) throw new InvalidOperationException("校验要求当前停在修罗列表。");
                    var ensure = typeof(OfficialScriptExecutor).GetMethod("EnsureShuraListAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                    await (Task)ensure.Invoke(null, [context, false, false])!;
                }
                var source = ShuraSceneVision.LoadStages();
                var read = typeof(OfficialScriptExecutor).GetMethod("ReadShuraPlanAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var plan = await (Task<(ShuraSceneVision.Stage Map, ShuraSceneVision.WeeklyRecord Record)[]>)read.Invoke(executor, [context, source, ShuraSceneVision.LoadRecordIcons()])!;
                File.WriteAllText(Path.Combine(output, "plan.json"), JsonSerializer.Serialize(plan.Select(item => new { current = item.Map.DisplayName, item.Map.X, item.Map.Y, item.Record.Difficulty, item.Record.Seconds }), JsonOptions));
                if (args[4] == "--shura-plan-read") { Console.WriteLine($"同帧计划读取完成：{plan.Length}关。"); return; }
                var verify = typeof(OfficialScriptExecutor).GetMethod("WaitShuraDifficultyAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                foreach (var item in plan)
                {
                    await vision.CaptureAsync(target, limit.Token);
                    await vision.ClickAsync(target, item.Map.X, item.Map.Y, limit.Token);
                    var frame = await (Task<ScriptVisionFrame>)verify.Invoke(null, [context, item.Map])!;
                    Console.WriteLine(ShuraSceneVision.ReadDifficultyStageName(frame) + "：标题确认通过");
                    await vision.ClickAsync(target, 680, 126, limit.Token); await Task.Delay(250, limit.Token);
                }
                return;
            }
            if (args.Length == 5 && args[4] is "--shura-title-cycle" or "--shura-title-verify")
            {
                // 只开关同一关的难度面板，保留早期帧标题，不选择难度或进入战斗。
                var stage = ShuraSceneVision.LoadStages().Single(stage => stage.Name == "白鹭镇");
                for (var cycle = 0; cycle < 5; cycle++)
                {
                    var current = await vision.ReadAsync(target, ShuraSceneVision.DifficultyMenu, default);
                    if (!ShuraSceneVision.HasDifficulty(current)) throw new InvalidOperationException("未确认难度页。");
                    await vision.ClickAsync(target, 680, 126, default); await Task.Delay(300);
                    var list = await vision.ReadAsync(target, new(400, 0, 150, 65), default);
                    if (!ShuraSceneVision.HasList(list)) throw new InvalidOperationException("未确认修罗列表。");
                    await vision.ClickAsync(target, stage.X, stage.Y, default);
                    var frame = await vision.ReadAsync(target, ShuraSceneVision.DifficultyMenu, default);
                    if (args[4] == "--shura-title-verify")
                    {
                        var executor = new OfficialScriptExecutor(vision);
                        var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                        var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                        var context = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .Invoke(executor, [session, (Action<string, ScriptRunState>)((_, _) => { }), CancellationToken.None]);
                        var verify = typeof(OfficialScriptExecutor).GetMethod("WaitShuraDifficultyAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                        frame = await (Task<ScriptVisionFrame>)verify.Invoke(null, [context, stage])!;
                    }
                    var pixels = await vision.PixelsAsync(target, ShuraSceneVision.Full, frame.SnapshotId, default);
                    using (var bitmap = OfficialScriptExecutor.ToBitmap(pixels)) bitmap.Save(Path.Combine(output, $"{cycle}.png"));
                    var result = new { cycle, difficulty = ShuraSceneVision.HasDifficulty(frame), titles = frame.Text.Where(line => line.Bounds.Y < 145).ToArray() };
                    var json = JsonSerializer.Serialize(result, JsonOptions); File.WriteAllText(Path.Combine(output, $"{cycle}.json"), json); Console.WriteLine(json);
                    await Task.Delay(300);
                }
                return;
            }
            if (args.Length == 5 && args[4] is "--shura-difficulty-read" or "--shura-difficulty-verify")
            {
                // 原样回放生产难度页ROI，再同帧补读标题；只观察，不点击或继续任务。
                var frame = await vision.ReadAsync(target, ShuraSceneVision.DifficultyMenu, default);
                var productionVerified = args[4] == "--shura-difficulty-verify";
                if (productionVerified)
                {
                    // 只调用生产菜单到位判断，不选择难度；目标完全来自显式PID，不访问真实账号库。
                    var expectedName = ShuraSceneVision.ReadDifficultyStageName(frame) ?? "";
                    var executor = new OfficialScriptExecutor(vision);
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                    var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                    var context = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(executor, [session, (Action<string, ScriptRunState>)((_, _) => { }), deadline.Token]);
                    var verify = typeof(OfficialScriptExecutor).GetMethod("WaitShuraDifficultyAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                    frame = await (Task<ScriptVisionFrame>)verify.Invoke(null, [context, new ShuraSceneVision.Stage(expectedName, 0, 0)])!;
                }
                var title = await vision.ReadAsync(target, new(380, 110, 250, 34), default, frame.SnapshotId);
                var pixels = await vision.PixelsAsync(target, ShuraSceneVision.Full, frame.SnapshotId, default);
                using (var bitmap = OfficialScriptExecutor.ToBitmap(pixels)) bitmap.Save(Path.Combine(output, "scene.png"));
                var result = JsonSerializer.Serialize(new { menu = frame.Text, title = title.Text,
                    hasDifficulty = ShuraSceneVision.HasDifficulty(frame), fixedLayoutReady = ShuraSceneVision.IsDifficultyLayoutReady(frame),
                    selectedNineEnabled = ShuraSceneVision.IsDifficultyEnabled(pixels, 9), productionVerified }, JsonOptions);
                File.WriteAllText(Path.Combine(output, "difficulty.json"), result); Console.WriteLine(result);
                return;
            }
            if (args.Length == 5 && args[4] == "--cangmu-navigate")
            {
                // 分段验收路线：每段最多12次短按，保留每次前后位置；停止文件可随时结束，不长时间盲跑。
                var navigation = new CangMuLootNavigation(SkyTopDropVision.Load("苍木道"), 1m);
                var records = new List<object>();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var initial = await vision.CaptureAsync(target, deadline.Token);
                if (SkyTopSceneVision.ReadBattleAi(initial.Pixels) != false || SkyTopSceneVision.HasBlockingPanel(initial.Pixels))
                    throw new InvalidOperationException("导航校准需要AI关闭且无面板遮挡。");
                try
                {
                    for (var index = 0; index <= 12; index++)
                    {
                        if (File.Exists(Path.Combine(output, "stop"))) break;
                        var aim = navigation.ViewAim;
                        await vision.HoverInBackgroundAsync(target, aim.X, aim.Y, deadline.Token);
                        await Task.Delay(CangMuLootNavigation.CameraSettleMilliseconds, deadline.Token);
                        var frame = await vision.CaptureAsync(target, deadline.Token);
                        if (SkyTopSceneVision.ReadBattleAi(frame.Pixels) != false || SkyTopSceneVision.HasBlockingPanel(frame.Pixels))
                            throw new InvalidOperationException("导航校准需要AI关闭且无面板遮挡。");
                        using (var bitmap = OfficialScriptExecutor.ToBitmap(frame.Pixels)) bitmap.Save(Path.Combine(output, $"{index:D2}.png"));
                        var map = CangMuLootNavigation.ReadMap(frame.Pixels);
                        if (map.Player is null) { Console.WriteLine("黄点被队友遮挡，等待重读"); continue; }
                        var step = navigation.Next(frame.Pixels, map);
                        records.Add(new { index, aim, map, step });
                        File.WriteAllText(Path.Combine(output, "navigation.json"), JsonSerializer.Serialize(records, JsonOptions));
                        Console.WriteLine(JsonSerializer.Serialize(new { index, aim, map.Player, step.Key, step.Milliseconds, step.Stage }));
                        if (index == 12 || step.Finished) break;
                        if (step.Key is { } key) await vision.HoldKeyAsync(target, key, step.Milliseconds, deadline.Token);
                        await Task.Delay(200, deadline.Token);
                    }
                }
                finally { await vision.ClearBackgroundHoverAsync(target, default); }
                return;
            }
            if (args.Length == 5 && args[4].StartsWith("--move=", StringComparison.Ordinal))
            {
                var values = args[4][7..].Split(',');
                var key = values[0].Single(); var milliseconds = int.Parse(values[1], CultureInfo.InvariantCulture);
                var before = await vision.CaptureAsync(target, default);
                if (SkyTopSceneVision.ReadBattleAi(before.Pixels) != false) throw new InvalidOperationException("移动校准前须确认AI已关闭。");
                using (var image = OfficialScriptExecutor.ToBitmap(before.Pixels)) image.Save(Path.Combine(output, "before.png"));
                await vision.HoldKeyAsync(target, key, milliseconds, default);
                await Task.Delay(150);
                var after = await vision.CaptureAsync(target, default);
                using (var image = OfficialScriptExecutor.ToBitmap(after.Pixels)) image.Save(Path.Combine(output, "after.png"));
                var region = new ScriptRect(810, 0, 120, 100);
                Console.WriteLine(JsonSerializer.Serialize(new {
                    before = new { player = SkyTopMiniMap.Find(before.Pixels, region, false, true), friends = SkyTopMiniMap.Find(before.Pixels, region, false) },
                    after = new { player = SkyTopMiniMap.Find(after.Pixels, region, false, true), friends = SkyTopMiniMap.Find(after.Pixels, region, false) }
                }, JsonOptions));
                return;
            }
            if (args.Length == 5 && args[4] == "--cangmu-camera")
            {
                // 同一战后位置只改变窗口内准星；保留镜头对照和鼠标/前台是否变化，不按键或拾取。
                GetCursorPos(out var cursor); var foreground = GetForegroundWindow();
                var initial = await vision.CaptureAsync(target, default);
                if (SkyTopSceneVision.ReadBattleAi(initial.Pixels) != false || SkyTopSceneVision.HasBlockingPanel(initial.Pixels))
                    throw new InvalidOperationException("镜头校准要求当前战场无面板且自动战斗已关闭。");
                using (var image = OfficialScriptExecutor.ToBitmap(initial.Pixels)) image.Save(Path.Combine(output, "initial.png"));
                try
                {
                    foreach (var (name, x, y) in new[] { ("upper", 850, 100), ("lower", 850, 520), ("lower-center", 475, 520) })
                    {
                        await vision.HoverInBackgroundAsync(target, x, y, default);
                        await Task.Delay(320);
                        var frame = await vision.CaptureAsync(target, default);
                        using var image = OfficialScriptExecutor.ToBitmap(frame.Pixels);
                        image.Save(Path.Combine(output, name + ".png"));
                    }
                }
                finally { await vision.ClearBackgroundHoverAsync(target, default); }
                await Task.Delay(350);
                var released = await vision.CaptureAsync(target, default);
                using (var image = OfficialScriptExecutor.ToBitmap(released.Pixels)) image.Save(Path.Combine(output, "released.png"));
                GetCursorPos(out var finalCursor);
                Console.WriteLine(JsonSerializer.Serialize(new { cursorUnchanged = cursor == finalCursor, foregroundUnchanged = foreground == GetForegroundWindow() }, JsonOptions));
                return;
            }
            if (args.Length == 5 && args[4].StartsWith("--hover=", StringComparison.Ordinal))
            {
                var point = args[4][8..].Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                try
                {
                    await vision.HoverInBackgroundAsync(target, point[0], point[1], default);
                    await Task.Delay(80);
                    var frame = await vision.ReadAsync(target, new(0, 0, 950, 600), default);
                    using var image = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, new(0, 0, 950, 600), frame.SnapshotId, default));
                    image.Save(Path.Combine(output, "hover.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(output, "ocr.json"), JsonSerializer.Serialize(frame.Text, JsonOptions));
                }
                finally { await vision.ClearBackgroundHoverAsync(target, default); }
                return;
            }
            if (args.Length == 5 && args[4] == "--sky-top-pickup")
            {
                // 只接管已通关且关闭AI的天空顶现场，复用生产拾取，不重玩或退出关卡。
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var ready = await vision.CaptureAsync(target, timeout.Token);
                var player = SkyTopSceneVision.FindPlayer(ready.Pixels);
                var arrow = SkyTopSceneVision.FindExitArrow(ready.Pixels);
                if (SkyTopSceneVision.ReadBattleAi(ready.Pixels) != false || SkyTopSceneVision.HasBlockingPanel(ready.Pixels)
                    || player is null || arrow is null || SkyTopSceneVision.FindLootGroups(ready.Pixels, player, arrow).Count == 0)
                    throw new InvalidOperationException("未确认已关闭自动战斗的天空顶拾取现场。");
                var banner = await vision.ReadAsync(target, SkyTopSceneVision.RewardOverlay, timeout.Token, ready.Frame.SnapshotId);
                if (!SkyTopSceneVision.HasClearBanner(banner.Text)) throw new InvalidOperationException("未确认通关抽奖栏。");

                var traces = new List<ScriptTraceEvent>();
                var executor = new OfficialScriptExecutor(vision, trace: traces.Add);
                var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                var create = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                void Stage(string stage, ScriptRunState state) => Console.WriteLine(stage);
                var context = create.Invoke(executor, [session, (Action<string, ScriptRunState>)Stage, timeout.Token]);
                var battleType = typeof(OfficialScriptExecutor).GetNestedType("SkyTopBattle", System.Reflection.BindingFlags.NonPublic)!;
                var battle = Activator.CreateInstance(battleType, [context, vision, "天空顶", false, new DailyMaterialFarmProgress()])!;
                var collect = battleType.GetMethod("CollectAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                try
                {
                    var saw = await (Task<bool>)collect.Invoke(battle, [timeout.Token, null])!;
                    var after = await vision.CaptureAsync(target, timeout.Token);
                    var remaining = SkyTopSceneVision.FindLootGroups(after.Pixels, SkyTopSceneVision.FindPlayer(after.Pixels), SkyTopSceneVision.FindExitArrow(after.Pixels));
                    Console.WriteLine(JsonSerializer.Serialize(new { saw, remaining = remaining.Count }, JsonOptions));
                }
                finally { File.WriteAllText(Path.Combine(output, "execution.json"), JsonSerializer.Serialize(traces, JsonOptions)); }
                return;
            }
            var cangMuPickupOnly = args.Length == 5 && args[4].StartsWith("--cangmu-pickup=", StringComparison.Ordinal);
            if (args.Length == 5 && (cangMuPickupOnly || args[4] is "--cangmu-farm" or "--cangmu-preparation" or "--cangmu-battle" or "--cangmu-replay"))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
                using var stopWatcher = new FileSystemWatcher(output, "stop") { EnableRaisingEvents = true };
                stopWatcher.Created += (_, _) => timeout.Cancel();
                var stages = new List<string>(); var traces = new List<ScriptTraceEvent>();
                var executor = new OfficialScriptExecutor(vision, trace: traces.Add);
                var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
                var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
                void Stage(string stage, ScriptRunState state) { if (stages.LastOrDefault() != stage) { stages.Add(stage); Console.WriteLine(stage); } }
                try
                {
                    if (args[4] == "--cangmu-farm")
                        await executor.FarmDailyMaterialsAsync(session, new DailyMaterialFarmOptions("苍木道", "地狱三", null) { Speed = 1m }, Stage, timeout.Token);
                    else
                    {
                        var create = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                        var context = create.Invoke(executor, [session, (Action<string, ScriptRunState>)Stage, timeout.Token]);
                        if (args[4] == "--cangmu-preparation")
                        {
                            var prepare = typeof(OfficialScriptExecutor).GetMethod("PrepareMaterialScriptAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                            await (Task)prepare.Invoke(executor, [context])!;
                        }
                        else
                        {
                            var battleType = typeof(OfficialScriptExecutor).GetNestedType("SkyTopBattle", System.Reflection.BindingFlags.NonPublic)!;
                            var battle = (IDailyMaterialBattle)Activator.CreateInstance(battleType, [context, vision, "苍木道", false, new DailyMaterialFarmProgress()])!;
                            battleType.GetProperty("MovementSpeed")!.SetValue(battle, cangMuPickupOnly
                                ? SpeedMultiplier.Create(decimal.Parse(args[4]["--cangmu-pickup=".Length..], CultureInfo.InvariantCulture)).Value : 1m);
                            if (cangMuPickupOnly)
                            {
                                // 单轮诊断只拾取已通关的苍木道，完成后保留原战场和AI状态。
                                var initial = await vision.CaptureAsync(target, timeout.Token);
                                var banner = await vision.ReadAsync(target, SkyTopSceneVision.RewardOverlay, timeout.Token, initial.Frame.SnapshotId);
                                var ai = SkyTopSceneVision.ReadBattleAi(initial.Pixels);
                                if (ai is null || SkyTopSceneVision.HasBlockingPanel(initial.Pixels) || !SkyTopSceneVision.HasClearBanner(banner.Text))
                                    throw new InvalidOperationException("未确认已通关的苍木道战场。");
                                var capture = context!.GetType().GetMethod("CaptureAsync")!;
                                await (Task)capture.Invoke(context, [])!;
                                var pickupType = typeof(OfficialScriptExecutor).GetNestedType("CangMuPickupProgress", System.Reflection.BindingFlags.NonPublic)!;
                                var pickup = Activator.CreateInstance(pickupType, nonPublic: true)!;
                                var collect = battleType.GetMethod("CollectPlatformDropsAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                                await (Task)collect.Invoke(battle, [pickup, timeout.Token])!;
                                var ensureAi = battleType.GetMethod("EnsureBattleAiAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                                await (Task)ensureAi.Invoke(battle, [ai.Value, 0])!;
                                return;
                            }
                            if (args[4] == "--cangmu-replay") await battle.ReplayAsync(timeout.Token);
                            var result = await battle.FightAndCollectAsync(true, timeout.Token);
                            Stage("战后结果：" + result, ScriptRunState.Running);
                            if (result == DailyMaterialRoundResult.QuotaFull) await battle.ExitAsync(timeout.Token);
                        }
                    }
                }
                finally { File.WriteAllText(Path.Combine(output, "execution.json"), JsonSerializer.Serialize(new { stages, traces }, JsonOptions)); }
                return;
            }
            if (args.Length == 5 && args[4] == "--helper-text")
            {
                // 仅用于已由操作者定位的新建空白编辑框；不替换现有官方脚本。
                await vision.TypeTextAsync(target, new string('\b', 32) + MaterialPreparationScript.Source, default);
                Console.WriteLine("已定向输入用户提供的辅助材料脚本，请核对后保存。");
                return;
            }
            if (args.Length == 5 && args[4] == "--material-search")
            {
                await vision.TypeTextAsync(target, "稀零箱", default);
                return;
            }
            if (args.Length == 5 && args[4] == "--cangmu-map-quota")
            {
                GetCursorPos(out var before); var foreground = GetForegroundWindow();
                var relative = before; ScreenToClient(found[0], ref relative);
                _ = GetWindowThreadProcessId(foreground, out var foregroundOwner);
                try
                {
                    await vision.HoverInBackgroundAsync(target, 292, 415, default);
                    await Task.Delay(80);
                    var frame = await vision.ReadAsync(target, new(0, 0, 950, 600), default);
                    var pixels = await vision.PixelsAsync(target, new(0, 0, 950, 600), frame.SnapshotId, default);
                    using var image = OfficialScriptExecutor.ToBitmap(pixels);
                    image.Save(Path.Combine(output, "quota.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(output, "ocr.json"), JsonSerializer.Serialize(frame.Text, JsonOptions));
                    GetCursorPos(out var after);
                    var result = new { quota = SkyTopSceneVision.ReadPickupQuota(pixels, frame.Text, "稀零箱"),
                        cursorUnchanged = before == after, foregroundUnchanged = foreground == GetForegroundWindow(),
                        cursorOutside = relative.X < 0 || relative.X >= 950 || relative.Y < 0 || relative.Y >= 600,
                        backgroundWindow = foregroundOwner != container };
                    File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, JsonOptions));
                    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
                }
                finally { await vision.ClearBackgroundHoverAsync(target, default); }
                return;
            }
            if (args.Length == 5 && args[4] == "--battle-quota")
            {
                await ReadBattleQuotaSeriesAsync(vision, target, found[0], output);
                return;
            }
            if (args.Length == 6 && args[4] == "--map-quota-pair")
            {
                // 两个真实账号共用一个视觉进程，交错捕获以检查悬停和快照是否串窗。
                var second = args[5].Split(':').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                if (second.Length != 2) throw new ArgumentException("第二窗口格式为containerPid:nativePid。");
                var secondFlash = FindFlashWindow(second[0], second[1]);
                var secondTarget = new AutomationWindowTarget(Guid.NewGuid(), Guid.NewGuid(), second[0], second[1], secondFlash.ToInt64(), 950, 600);
                try
                {
                    var outcomes = await Task.WhenAll(
                        ReadMapQuotaSeriesAsync(vision, target, found[0], Path.Combine(output, "00")),
                        ReadMapQuotaSeriesAsync(vision, secondTarget, secondFlash, Path.Combine(output, "01")));
                    File.WriteAllText(Path.Combine(output, "pair-result.json"), JsonSerializer.Serialize(new { passed = outcomes.All(value => value), attemptsPerTarget = 8 }, JsonOptions));
                    if (outcomes.Any(value => !value)) throw new InvalidOperationException("双窗口后台限额验证未通过。");
                }
                finally { await vision.ReleaseTargetAsync(secondTarget); }
                return;
            }
            // 默认连续采样只观察几何和截图；地图预检分支单独发送后台悬停。
            for (var sample = 0; sample < frames; sample++)
            {
                var frameOutput = watching || daily ? Path.Combine(output, sample.ToString("D3", CultureInfo.InvariantCulture)) : output;
                Directory.CreateDirectory(frameOutput);
                if (mapQuota)
                {
                    // 只发送产品现有的后台悬停消息，记录真实鼠标及前台窗口是否发生变化。
                    if (!GetCursorPos(out var before)) throw new InvalidOperationException("无法读取系统鼠标位置。");
                    var relative = before;
                    ScreenToClient(found[0], ref relative);
                    if (relative.X is >= 0 and < 950 && relative.Y is >= 0 and < 600)
                        throw new InvalidOperationException("后台验证要求系统鼠标位于游戏画面外。");
                    var foreground = GetForegroundWindow();
                    if (GetWindowThreadProcessId(foreground, out var foregroundOwner) == 0)
                        throw new InvalidOperationException("无法确认前台窗口。");
                    var results = new List<object>();
                    var allReadable = true;
                    for (var attempt = 0; attempt < 8; attempt++)
                    {
                        if (mapQuotaJitter)
                        {
                            // 仅改变窗口内部悬停点，验证Flash是否忽略与上次完全相同的移动消息。
                            await vision.MovePointerAsync(target, 675, 444, default);
                            await Task.Delay(30);
                        }
                        if (vision.SupportsBackgroundHover) await vision.HoverInBackgroundAsync(target, 676, 444, default);
                        else await vision.MovePointerAsync(target, 676, 444, default);
                        await Task.Delay(80);
                        var mapFrame = await vision.ReadAsync(target, new(390, 300, 300, 105), default);
                        var mapPixels = await vision.PixelsAsync(target, new(0, 0, 950, 600), mapFrame.SnapshotId, default);
                        var lines = mapFrame.Text.Where(line => line.Text.Contains("宝石", StringComparison.Ordinal)
                            || line.Text.Contains("图鉴", StringComparison.Ordinal) || line.Text.Contains("天空顶", StringComparison.Ordinal)
                            || System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\d+\s*/\s*\d+")).ToArray();
                        var quotaRead = await ReadMapQuotaAsync(vision, target, mapFrame, mapPixels);
                        using var image = OfficialScriptExecutor.ToBitmap(mapPixels);
                        image.Save(Path.Combine(frameOutput, $"map-quota-{attempt:D2}.png"), System.Drawing.Imaging.ImageFormat.Png);
                        GetCursorPos(out var after);
                        var result = new
                        {
                            attempt,
                            cursorUnchanged = before == after,
                            foregroundUnchanged = foreground == GetForegroundWindow(),
                            backgroundWindow = foregroundOwner != container,
                            quota = quotaRead,
                            lines,
                            diagnostic = new
                            {
                                cursorCalls = GetPropW(found[0], "Bqtj.PointerCursorCalls").ToInt64(),
                                hitCalls = GetPropW(found[0], "Bqtj.PointerHitCalls").ToInt64(),
                                leaveCalls = GetPropW(found[0], "Bqtj.PointerLeaveCalls").ToInt64(),
                                clientWidth = GetPropW(found[0], "Bqtj.PointerClientWidth").ToInt64()
                            }
                        };
                        allReadable &= quotaRead is not null && result.cursorUnchanged && result.foregroundUnchanged;
                        results.Add(result);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            attempt,
                            readable = quotaRead is not null,
                            result.cursorUnchanged,
                            result.foregroundUnchanged,
                            result.backgroundWindow,
                            materialLines = lines.Length,
                            result.diagnostic
                        }));
                    }
                    File.WriteAllText(Path.Combine(frameOutput, "map-quota-result.json"), JsonSerializer.Serialize(results, JsonOptions));
                    if (!allReadable) throw new InvalidOperationException("地图限额后台读取验证未通过。");
                    continue;
                }
                if (args.Length == 5 && args[4] == "--daily-prompt")
                {
                    // 复用日常执行器的弹窗区域与名称判定，定位默认日常在窄区OCR下的漏字。
                    var prompt = await vision.ReadAsync(target, new(260, 170, 450, 100), default);
                    var buttons = await vision.ReadAsync(target, new(345, 295, 100, 60), default, prompt.SnapshotId);
                    var matched = DailyRunPrompt.FindExpected(prompt.Text, "日常操作") is not null;
                    var confirmed = buttons.Text.Count(line => line.Text == "确定") == 1;
                    using var promptImage = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, new(260, 170, 450, 100), prompt.SnapshotId, default));
                    promptImage.Save(Path.Combine(frameOutput, "daily-prompt.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(frameOutput, "daily-prompt.json"), JsonSerializer.Serialize(new { matched, confirmed, prompt.Text, buttonText = buttons.Text }, JsonOptions));
                    Console.WriteLine(JsonSerializer.Serialize(new { matched, confirmed, prompt.Text, buttonText = buttons.Text }, JsonOptions));
                    if (!matched || !confirmed) throw new InvalidOperationException("日常确认弹窗未匹配。");
                    continue;
                }
                if (args.Length == 5 && args[4] == "--battle-clock")
                {
                    // 与产品共用HUD、同帧数字补读及超时规则；仅保存计时区域，避免输出账号画面。
                    var hud = await vision.ReadAsync(target, new(800, 0, 150, 75), default);
                    var clock = await vision.ReadAsync(target, BattleTimeLimit.ClockRegion, default, hud.SnapshotId, ScriptTextStyle.QuotaCounter);
                    var seconds = BattleTimeLimit.ReadSeconds(hud.Text) ?? BattleTimeLimit.ReadSeconds(clock.Text);
                    var result = new { seconds, timedOut = seconds > BattleTimeLimit.Maximum.TotalSeconds, hud.Text, numericText = clock.Text };
                    using var clockImage = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, BattleTimeLimit.ClockRegion, hud.SnapshotId, default));
                    clockImage.Save(Path.Combine(frameOutput, "clock.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(frameOutput, "clock-result.json"), JsonSerializer.Serialize(result, JsonOptions));
                    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
                    continue;
                }
                if (args.Length == 5 && args[4] == "--shura-panels")
                {
                    var header = await vision.ReadAsync(target, new(0, 0, 950, 100), default);
                    var comparisons = new List<object>();
                    foreach (var roi in new[] { new ScriptRect(320, 425, 170, 65), new ScriptRect(90, 425, 760, 90) })
                    {
                        var panel = await vision.ReadAsync(target, roi, default, header.SnapshotId);
                        comparisons.Add(new { roi, result = ShuraSceneVision.HasResult(panel), panel.Text });
                        Console.WriteLine($"按钮区宽{roi.Width}：结算={ShuraSceneVision.HasResult(panel)}，文字数={panel.Text.Count}");
                    }
                    File.WriteAllText(Path.Combine(frameOutput, "panel-comparison.json"), JsonSerializer.Serialize(comparisons, JsonOptions));
                    continue;
                }
                if (args.Length == 5 && args[4] == "--shura-exit-evidence")
                {
                    // 精确复用退关时的四块OCR区域，比较全图文字，避免用整图识别掩盖局部漏读。
                    var top = await vision.ReadAsync(target, new(0, 0, 950, 100), default);
                    var center = await vision.ReadAsync(target, new(255, 110, 440, 315), default, top.SnapshotId);
                    var footer = await vision.ReadAsync(target, new(90, 425, 760, 90), default, top.SnapshotId);
                    var sidebar = await vision.ReadAsync(target, new(759, 154, 182, 45), default, top.SnapshotId);
                    var full = await vision.ReadAsync(target, ShuraSceneVision.Full, default, top.SnapshotId);
                    var exitPixels = await vision.PixelsAsync(target, ShuraSceneVision.Full, top.SnapshotId, default);
                    var composite = top with { Text = top.Text.Concat(center.Text).Concat(footer.Text).Concat(sidebar.Text).ToArray() };
                    var evidence = new
                    {
                        arrow = SkyTopSceneVision.FindBattleExitArrow(exitPixels),
                        dark = SkyTopSceneVision.HasBlockingPanel(exitPixels),
                        compositeBanner = SkyTopSceneVision.HasClearBanner(composite.Text),
                        fullBanner = SkyTopSceneVision.HasClearBanner(full.Text),
                        blockedComposite = SkyTopSceneVision.HasShuraBlockingPanel(exitPixels, SkyTopSceneVision.HasClearBanner(composite.Text)),
                        blockedFull = SkyTopSceneVision.HasShuraBlockingPanel(exitPixels, SkyTopSceneVision.HasClearBanner(full.Text)),
                    };
                    File.WriteAllText(Path.Combine(frameOutput, "exit-evidence.json"), JsonSerializer.Serialize(evidence, JsonOptions));
                    File.WriteAllText(Path.Combine(frameOutput, "exit-panel-ocr.json"), JsonSerializer.Serialize(composite.Text, JsonOptions));
                    using var picture = OfficialScriptExecutor.ToBitmap(exitPixels);
                    picture.Save(Path.Combine(frameOutput, "scene.png"), System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine(JsonSerializer.Serialize(evidence, JsonOptions));
                    // 此开关用于已通关现场：有出口却被退关遮挡条件拦住，直接给出失败信号。
                    if (evidence.arrow is not null && evidence.blockedComposite)
                        throw new InvalidOperationException("出口可见但退关遮挡检查未通过。");
                    continue;
                }
                if (args.Length == 5 && args[4] == "--shura-row-ocr")
                {
                    // 同帧比较卡住的匿名记录区域及已有小字预处理，不改变游戏或放宽周记录判定。
                    var header = await vision.ReadAsync(target, new(0, 0, 950, 100), default);
                    var comparisons = new List<object>();
                    foreach (var (roi, style) in new[] {
                        (new ScriptRect(767, 201, 80, 34), ScriptTextStyle.Normal),
                        (new ScriptRect(802, 201, 45, 34), ScriptTextStyle.Normal),
                        (new ScriptRect(762, 197, 90, 42), ScriptTextStyle.Normal),
                        (new ScriptRect(767, 201, 80, 34), ScriptTextStyle.SaveName),
                        (new ScriptRect(802, 201, 45, 34), ScriptTextStyle.QuotaCounter) })
                    {
                        var row = await vision.ReadAsync(target, roi, default, header.SnapshotId, style);
                        comparisons.Add(new { roi, style, row.Text });
                        Console.WriteLine($"{style} {roi.Width}x{roi.Height}: " + string.Join(" / ", row.Text.Select(line => line.Text)));
                    }
                    File.WriteAllText(Path.Combine(frameOutput, "row-ocr-comparison.json"), JsonSerializer.Serialize(comparisons, JsonOptions));
                    continue;
                }
                if (shura)
                {
                    // 只读取本周关卡记录，输出固定关卡名及解析值；不输出整页OCR，也不发送输入。
                    var menu = await vision.ReadAsync(target, ShuraSceneVision.Menu, default);
                    var shuraPixels = await vision.PixelsAsync(target, ShuraSceneVision.Full, menu.SnapshotId, default);
                    var records = new List<object>();
                    var rowText = new List<object>();
                    foreach (var stage in ShuraSceneVision.LoadStages())
                    {
                        var row = await vision.ReadAsync(target, ShuraSceneVision.RecordRegion(stage), default, menu.SnapshotId);
                        records.Add(new { stage.Name, record = ShuraSceneVision.ReadRecord(row.Text, stage, shuraPixels) });
                        rowText.Add(new { stage.Name, row.Text });
                    }
                    var result = JsonSerializer.Serialize(new { list = ShuraSceneVision.HasList(menu) && !ShuraSceneVision.HasDifficulty(menu), records }, JsonOptions);
                    File.WriteAllText(Path.Combine(frameOutput, "shura-records.json"), result);
                    // 窄行识别证据仅留本地校准目录，不送入产品日志或控制台。
                    File.WriteAllText(Path.Combine(frameOutput, "shura-record-text.json"), JsonSerializer.Serialize(rowText, JsonOptions));
                    Console.WriteLine(result);
                    continue;
                }
                if (saveTitle)
                {
                    // 分开验证截图与选档标题OCR；首页没有标题时也应正常返回空结果。
                    var region = new ScriptRect(240, 135, 480, 65);
                    var captured = await vision.CaptureAsync(target, default);
                    using var titleBitmap = OfficialScriptExecutor.ToBitmap(captured.Pixels);
                    using var title = titleBitmap.Clone(new System.Drawing.Rectangle(region.X, region.Y, region.Width, region.Height), titleBitmap.PixelFormat);
                    title.Save(Path.Combine(frameOutput, "save-title.png"), System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine("save-title-capture-ok");
                    try
                    {
                        var result = await vision.ReadAsync(target, region, default, captured.Frame.SnapshotId);
                        File.WriteAllText(Path.Combine(frameOutput, "save-title-ocr.json"), JsonSerializer.Serialize(result.Text, JsonOptions));
                        Console.WriteLine($"save-title-ocr-ok: {result.Text.Count}");
                    }
                    catch (InvalidOperationException error)
                    {
                        Console.WriteLine($"save-title-ocr-error: {error.Data["ScriptVisionCode"]}");
                        throw;
                    }
                    continue;
                }
                if (quota)
                {
                    // 与执行器使用相同ROI和同帧像素，只保留弹层里的材料及计数，不输出整页OCR。
                    var quotaFrame = await vision.ReadAsync(target, new(0, 0, 600, 600), default);
                    var quotaPixels = await vision.PixelsAsync(target, new(0, 0, 950, 600), quotaFrame.SnapshotId, default);
                    // 与整页同一截图的小计数行对照，区分弹层未显示与蓝色数字被整页OCR漏读。
                    var labels = quotaFrame.Text.Where(line => line.Text.Contains("冥王图鉴", StringComparison.Ordinal)).ToArray();
                    IReadOnlyList<ScriptText> counters = [];
                    // 无弹层本身就是有效对照，必须保存空样本，不能因Single抛错而误报为视觉启动失败。
                    if (labels.Length == 1)
                    {
                        var label = labels[0].Bounds;
                        var counterRegion = new ScriptRect(Math.Max(0, label.X + label.Width - 8), Math.Max(0, label.Y - 3), 110,
                            Math.Min(label.Height + 6, 600 - Math.Max(0, label.Y - 3)));
                        var counterFrame = await vision.ReadAsync(target, counterRegion, default, quotaFrame.SnapshotId, ScriptTextStyle.QuotaCounter);
                        counters = counterFrame.Text.Where(line => System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\d")).ToArray();
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { counters, labelCount = labels.Length }, JsonOptions));
                    var lines = quotaFrame.Text.Where(line => line.Bounds.Y >= 495 && line.Bounds.X < 450
                        && (line.Text.Contains("宝石", StringComparison.Ordinal) || line.Text.Contains("图鉴", StringComparison.Ordinal)
                            || System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\d+\s*/\s*\d+"))).ToArray();
                    using var quotaBitmap = OfficialScriptExecutor.ToBitmap(quotaPixels);
                    quotaBitmap.Save(Path.Combine(frameOutput, "quota.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(frameOutput, "quota-ocr.json"), JsonSerializer.Serialize(lines, JsonOptions));
                    Console.WriteLine(JsonSerializer.Serialize(new { result = SkyTopSceneVision.ReadQuota(quotaPixels, lines.Concat(counters).ToArray()), lines }, JsonOptions));
                    continue;
                }
                if (system || mode)
                {
                    // 精确复用执行器的菜单ROI和OCR倍率，避免全图识别掩盖局部识别差异。
                    var region = mode ? new ScriptRect(260, 140, 440, 140) : new ScriptRect(90, 20, 760, 510);
                    var systemFrame = await vision.ReadAsync(target, region, default);
                    using var menu = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, region, systemFrame.SnapshotId, default));
                    var name = mode ? "mode" : "system";
                    menu.Save(Path.Combine(frameOutput, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(frameOutput, name + "-ocr.json"), JsonSerializer.Serialize(systemFrame.Text, JsonOptions));
                    Console.WriteLine(JsonSerializer.Serialize(systemFrame.Text, JsonOptions));
                    continue;
                }
                if (daily)
                {
                    // 与实际日常执行器使用完全相同的ROI及同帧像素，只输出标题和形状诊断。
                    var region = new ScriptRect(759, 154, 182, 420);
                    var sidebarFrame = await vision.ReadAsync(target, region, default);
                    using var sidebar = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, region, sidebarFrame.SnapshotId, default));
                    var lines = sidebarFrame.Text.Select(line => new OcrLine(line.Text,
                        new(line.Bounds.X - region.X, line.Bounds.Y - region.Y, line.Bounds.Width, line.Bounds.Height), line.Confidence)).ToArray();
                    sidebar.Save(Path.Combine(frameOutput, "sidebar.png"), System.Drawing.Imaging.ImageFormat.Png);
                    File.WriteAllText(Path.Combine(frameOutput, "sidebar-ocr.json"), JsonSerializer.Serialize(new
                    { filtered = lines.Select(line => new { text = line.Text, box = new[] { line.Bounds.X, line.Bounds.Y, line.Bounds.Width, line.Bounds.Height }, score = line.Confidence }) }, JsonOptions));
                    var completed = GreenScriptVision.FindCompletedHeader(sidebar, lines, out var diagnostic);
                    Console.WriteLine(JsonSerializer.Serialize(new { sample, header = lines.Where(line => line.Text.Contains("日常操作", StringComparison.Ordinal)), completed = completed is not null, diagnostic }, JsonOptions));
                    if (sample + 1 < frames) await Task.Delay(1000);
                    continue;
                }
                var frame = await vision.ReadAsync(target, new(0, 0, 950, 600), default);
                var pixels = await vision.PixelsAsync(target, new(0, 0, 950, 600), frame.SnapshotId, default);
                using var bitmap = OfficialScriptExecutor.ToBitmap(pixels);
                bitmap.Save(Path.Combine(frameOutput, "scene.png"), System.Drawing.Imaging.ImageFormat.Png);
                File.WriteAllText(Path.Combine(frameOutput, "ocr.json"), JsonSerializer.Serialize(frame.Text, JsonOptions));
                var player = SkyTopSceneVision.FindPlayer(pixels); var arrow = SkyTopSceneVision.FindExitArrow(pixels);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    sample,
                    round = SkyTopSceneVision.ReadRound(frame.Text),
                    player,
                    arrow,
                    groups = SkyTopSceneVision.FindLootGroups(pixels, player, arrow)
                }, JsonOptions));
                if (args.Length >= 5 && !watching)
                    foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(args[4]), "*.png"))
                    {
                        var matches = await vision.FindImagesAsync(target, new(0, 75, 940, 420), File.ReadAllBytes(file), frame.SnapshotId, default,
                            args.Length == 6 && args[5] == "features" ? ScriptImageAlgorithm.Features : ScriptImageAlgorithm.Template);
                        Console.WriteLine(JsonSerializer.Serialize(new { template = Path.GetFileName(file), matches }, JsonOptions));
                    }
                if (sample + 1 < frames) await Task.Delay(200);
            }
        }
        finally { await vision.ReleaseTargetAsync(target); await vision.EndAsync(); }
    }

    /// <summary>连续调用生产战后查询，验证系统页、后台坐标、同帧补读和每轮清理的完整链。</summary>
    private static async Task ReadBattleQuotaSeriesAsync(SharedScriptVision vision, AutomationWindowTarget target, nint flash, string output)
    {
        GetClientRect(flash, out var size);
        GetCursorPos(out var before);
        var relative = before; ScreenToClient(flash, ref relative);
        var foreground = GetForegroundWindow(); _ = GetWindowThreadProcessId(foreground, out var owner);
        if (size.Right != 950 || size.Bottom != 600 || !IsWindowVisible(flash) || owner == target.ContainerProcessId
            || relative.X is >= 0 and < 950 && relative.Y is >= 0 and < 600)
            throw new InvalidOperationException("战后限额验证要求100%后台画面且鼠标位于游戏外。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var stages = new List<string>();
        var traces = new List<ScriptTraceEvent>();
        var executor = new OfficialScriptExecutor(vision, trace: traces.Add);
        // 只借用显式目标，不建立账号库；反射调用私有查询，避免为诊断增加生产API。
        var constructor = typeof(AutomationGameSession).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
        var session = (AutomationGameSession)constructor.Invoke([new BoundQuotaSession(target), (Func<CancellationToken, Task<bool>>)(_ => Task.FromResult(false)), null, null, true]);
        var create = typeof(OfficialScriptExecutor).GetMethod("Create", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var context = create.Invoke(executor, [session, (Action<string, ScriptRunState>)((stage, _) => stages.Add(stage)), timeout.Token]);
        var battleType = typeof(OfficialScriptExecutor).GetNestedType("SkyTopBattle", System.Reflection.BindingFlags.NonPublic)!;
        var battle = Activator.CreateInstance(battleType, [context, vision, "天空顶", false])!;
        var query = battleType.GetMethod("ReadQuotaAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var samples = new List<object>();
        var passed = true;
        try
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var quota = await (Task<DailyMaterialQuota?>)query.Invoke(battle, [timeout.Token])!;
                // Flash按帧更新弹层；归还坐标后等一帧，再单独观察，不把该帧拼入限额读数。
                await Task.Delay(100, timeout.Token);
                var cleared = await vision.ReadAsync(target, new(0, 500, 600, 100), timeout.Token);
                var tooltipCleared = !cleared.Text.Any(line => line.Text.Contains("冷冻宝石", StringComparison.Ordinal) || line.Text.Contains("冥王图鉴", StringComparison.Ordinal));
                using var bitmap = OfficialScriptExecutor.ToBitmap(await vision.PixelsAsync(target, new(0, 0, 950, 600), cleared.SnapshotId, timeout.Token));
                bitmap.Save(Path.Combine(output, $"cleared-{attempt:D2}.png"), System.Drawing.Imaging.ImageFormat.Png);
                GetCursorPos(out var after);
                var result = new
                {
                    attempt,
                    readable = quota is not null,
                    quota,
                    tooltipCleared,
                    cursorUnchanged = before == after,
                    foregroundUnchanged = foreground == GetForegroundWindow(),
                    backgroundWindow = owner != target.ContainerProcessId
                };
                passed &= result.readable && tooltipCleared && result.cursorUnchanged && result.foregroundUnchanged;
                samples.Add(result);
                Console.WriteLine(JsonSerializer.Serialize(result));
            }
        }
        finally { await executor.ReleaseAsync(session); }
        File.WriteAllText(Path.Combine(output, "battle-quota-result.json"), JsonSerializer.Serialize(new { passed, samples, stages, traces }, JsonOptions));
        if (!passed) throw new InvalidOperationException("战后后台限额读取未通过。");
    }

    /// <summary>诊断只绑定现有窗口；释放不关闭实际游戏，也不更改倍率或账号配置。</summary>
    private sealed class BoundQuotaSession(AutomationWindowTarget target) : IAutomationGameSession
    {
        public Guid Id => target.SessionId;
        public Guid ProfileId => target.ProfileId;
        public Task Completion { get; } = new TaskCompletionSource().Task;
        public void Activate() { }
        public Task CloseAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task AcquireWindowLockAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task ReleaseWindowLockAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task<SpeedMultiplier> ApplySpeedAsync(SpeedMultiplier speed, CancellationToken token = default) => Task.FromResult(SpeedMultiplier.Original);
        public Task<AutomationWindowTarget> GetTargetAsync(CancellationToken token = default) => Task.FromResult(target);
    }

    /// <summary>按显式容器和宿主PID查找唯一Flash，避免相同标题或多开账号串窗。</summary>
    private static nint FindFlashWindow(int container, int native)
    {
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
        return found.Count == 1 ? found[0] : throw new InvalidOperationException("没有唯一的指定Flash窗口。");
    }

    /// <summary>复用产品80ms等待和预检区域，每个窗口连续八次记录限额及真实鼠标、前台稳定性。</summary>
    private static async Task<bool> ReadMapQuotaSeriesAsync(SharedScriptVision vision, AutomationWindowTarget target, nint flash, string output)
    {
        Directory.CreateDirectory(output);
        GetClientRect(flash, out var size);
        GetCursorPos(out var before);
        var relative = before; ScreenToClient(flash, ref relative);
        var foreground = GetForegroundWindow(); _ = GetWindowThreadProcessId(foreground, out var owner);
        if (size.Right != 950 || size.Bottom != 600 || !IsWindowVisible(flash)
            || relative.X is >= 0 and < 950 && relative.Y is >= 0 and < 600
            || owner == target.ContainerProcessId)
            throw new InvalidOperationException("双窗口验证要求100%后台画面且鼠标位于游戏外。");
        var results = new List<object>();
        var passed = true;
        try
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                await vision.HoverInBackgroundAsync(target, 676, 444, default);
                await Task.Delay(80);
                var frame = await vision.ReadAsync(target, new(390, 300, 300, 105), default);
                var pixels = await vision.PixelsAsync(target, new(0, 0, 950, 600), frame.SnapshotId, default);
                var quota = await ReadMapQuotaAsync(vision, target, frame, pixels);
                using var bitmap = OfficialScriptExecutor.ToBitmap(pixels);
                bitmap.Save(Path.Combine(output, $"map-quota-{attempt:D2}.png"), System.Drawing.Imaging.ImageFormat.Png);
                GetCursorPos(out var after);
                var result = new
                {
                    attempt,
                    readable = quota is not null,
                    quota,
                    cursorUnchanged = before == after,
                    foregroundUnchanged = foreground == GetForegroundWindow(),
                    backgroundWindow = owner != target.ContainerProcessId,
                    frame.Text
                };
                results.Add(result);
                passed &= result.readable && result.cursorUnchanged && result.foregroundUnchanged && result.backgroundWindow;
                Console.WriteLine(JsonSerializer.Serialize(new { target = Path.GetFileName(output), attempt, result.readable, result.cursorUnchanged, result.foregroundUnchanged, result.backgroundWindow }));
            }
        }
        finally { await vision.ClearBackgroundHoverAsync(target, default); }
        File.WriteAllText(Path.Combine(output, "map-quota-result.json"), JsonSerializer.Serialize(results, JsonOptions));
        return passed;
    }

    /// <summary>与生产预检一致，名称缺少数字时在同一快照补读计数，不能另截一帧拼接。</summary>
    private static async Task<DailyMaterialQuota?> ReadMapQuotaAsync(SharedScriptVision vision, AutomationWindowTarget target, ScriptVisionFrame frame, ScriptPixels pixels)
    {
        var text = frame.Text.ToList();
        var quota = SkyTopSceneVision.ReadQuota(pixels, text);
        if (quota is not null) return quota;
        foreach (var label in frame.Text.Where(line => (line.Text.Contains("冷冻宝石", StringComparison.Ordinal)
            || line.Text.Contains("冥王图鉴", StringComparison.Ordinal))
            && !System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\d+\s*/\s*\d+")))
        {
            var box = label.Bounds;
            var region = new ScriptRect(Math.Max(0, box.X + box.Width - 8), Math.Max(0, box.Y - 3), 110,
                Math.Min(box.Height + 6, 600 - Math.Max(0, box.Y - 3)));
            var numbers = await vision.ReadAsync(target, region, default, frame.SnapshotId, ScriptTextStyle.QuotaCounter);
            text.AddRange(numbers.Text.Where(line => System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"^[\s({（\[]*\d+\s*/\s*\d+[\s)}）\]]*$")));
        }
        return SkyTopSceneVision.ReadQuota(pixels, text);
    }

    /// <summary>只读取指定本地图片，供镜头配准的离线回放，不绑定或操作窗口。</summary>
    private static ScriptPixels LoadPixels(string path)
    {
        using var image = new System.Drawing.Bitmap(path);
        var bytes = new byte[image.Width * image.Height * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var color = image.GetPixel(x, y); var at = (y * image.Width + x) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        return new(image.Width, image.Height, bytes);
    }

    private delegate bool WindowCallback(nint window, nint argument);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint argument);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint argument);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int capacity);
    private record struct NativePoint(int X, int Y);
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetPropW(nint window, string name);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
}
