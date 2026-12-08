using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>苍木道默认向右扫地形，找到稀零箱时转入附近台面的局部拾取。</summary>
internal sealed class CangMuLootNavigation(SkyTopDropVision.Catalog catalog, decimal speed,
    CangMuLootNavigation.Progress? retained = null)
{
    internal readonly record struct Point(int X, int Y);
    internal sealed record Map(Point? Player, Point[] Friends, ScriptRect? Platforms, ScriptRect[] Surfaces, Point[] Ground);
    internal readonly record struct PickupSweep(Point RelativeTarget, int Direction);
    internal enum DownhillPhase { None, Approached, Descended, Finished }
    internal sealed record Step(char? Key, int Milliseconds, string Stage, bool Checkpoint = false,
        bool Finished = false, int ReservedInput = 0, bool TargetMove = false, bool UpperMove = false,
        DownhillPhase NextDownhillPhase = DownhillPhase.None);
    /// <summary>同一战场中断后保留已扫平台、当前拾取范围和预算。</summary>
    internal sealed class Progress
    {
        internal int UsedInput;
        internal int Covered;
        internal int EdgeFrames;
        internal readonly List<ScriptRect> UpperViews = [];
        internal ScriptRect? UpperPlatform;
        internal int UpperInput;
        internal bool UpperAligned;
        internal PickupSweep? Pickup;
        internal Point DownhillFoot;
        internal DownhillPhase Downhill;
        internal bool Finished;
        internal TimeSpan ActiveTime;
    }
    // 战后搜索按等效1倍累计输入，边界可提前结束；20秒仅限拾取，不替代战斗30分钟规则。
    internal const int MaximumInputAtOneSpeed = 6000;
    internal static readonly TimeSpan MaximumActiveTime = TimeSpan.FromSeconds(20);
    private readonly Progress _progress = retained ?? new();
    private readonly SkyTopDropVision.Catalog _boxes = catalog with
    {
        Patterns = catalog.Patterns.Where(pattern => pattern.Kind == SkyTopDropVision.DropKind.Material && pattern.Pickup).ToArray()
    };
    // 仅换算同一帧的人物与掉落相对距离；跨帧不能把小地图坐标当作固定世界坐标。
    private const double WorldScale = 15;
    private const int SurfaceClearance = 3;
    private const double MovementPerMillisecond = .04;
    private const int MaximumPulseMilliseconds = 150;
    private const int MaximumUpperInputAtOneSpeed = 1500;
    private const int GroundPickupSweepDistance = 6;
    internal bool LookingUp => _progress.UpperPlatform is not null;
    // 950×600视口内的两种准星位置；移动高度仍由小地图决定。
    internal (int X, int Y) ViewAim => (475, LookingUp ? 100 : 520);
    internal const int CameraSettleMilliseconds = 320;

    internal Step Next(ScriptPixels pixels, Map? map = null)
    {
        if (_progress.Finished || _progress.UsedInput >= MaximumInputAtOneSpeed
            || _progress.ActiveTime >= MaximumActiveTime) return Finish("本轮搜索预算已用完，检查实际拾取量");
        map ??= ReadMap(pixels);
        if (map.Player is null && map.Platforms is not null && map.Friends.Length > 0 && _progress.Covered < 2)
        {
            // 黄点被队友遮住时，重复同一短按可能仍挤在一起。逐次拉开距离，每次移动后重新定位。
            var durationAtOneSpeed = _progress.Covered++ == 0 ? 120 : 180;
            var duration = Math.Clamp((int)Math.Ceiling(durationAtOneSpeed / speed), 20, 150);
            return Reserve(new('W', duration, "向上拉开与队友的距离，再确认P1黄点"));
        }
        if (map.Player is not { } player || map.Platforms is not { } platforms)
            throw new InvalidOperationException("未确认P1黄点或平台范围，已保留窗口，不继续盲移。");
        _progress.Covered = 0;
        var top = platforms.Y - 4; var bottom = platforms.Y + platforms.Height - 3;
        var edge = platforms.X + platforms.Width - 4;
        if (player.Y < top || player.Y > bottom)
            return Reserve(Towards(player, new(player.X, Math.Clamp(player.Y, top, bottom)), "回到平台扫取范围"));

        // 每帧先处理可定位的稀零箱，优先级高于地面扫取和正在执行的斜坡补扫。
        var boxes = SkyTopDropVision.Find(pixels, null, null, _boxes, 550);
        if (boxes.Count > 0)
        {
            // 箱体匹配独立于角色身份：队友重叠时用可确认的落点台面引导拾取。
            var bodies = SkyTopSceneVision.FindPlayerCandidates(pixels, 540);
            var target = MatchHero(map, bodies) is { } hero
                ? FindPickupTarget(map, platforms, player, hero, boxes)
                : FindPickupBesideTeam(map, player, bodies, boxes);
            if (target is { } pickup)
            {
                if (_progress.Downhill is DownhillPhase.Approached or DownhillPhase.Descended)
                    _progress.Downhill = DownhillPhase.Finished;
                var direction = StartPickupSweep(platforms, player, pickup.Position, pickup.Surface);
                return Reserve(ApproachMaterial(map, player, pickup.Position, direction) with { TargetMove = true, UpperMove = LookingUp });
            }
        }

        if (_progress.Pickup is { } focused)
            return SweepPickupArea(map, platforms, player, edge, focused);
        if (_progress.UpperPlatform is { } upper)
            return InspectUpperPlatform(map, platforms, upper, player, edge);
        var slopeStep = _progress.Downhill is DownhillPhase.Approached or DownhillPhase.Descended
            ? ContinueDownhill(player, platforms)
            : TryStartDownhill(map, platforms, player, edge);
        if (slopeStep is { } downhill)
            return Reserve(downhill);
        if (NearbyUpperPlatform(map, platforms, player, edge) is { } nextSurface)
        {
            StartUpperView(nextSurface, platforms);
            return new(null, 0, "切到前方平台的视角");
        }
        // 贴前方几格中最高的地面，沿坡面升降，避免在两段台面之间回到固定的地图中段。
        if (GroundHeightAhead(map, player.X, edge) is { } ground)
        {
            var height = Math.Clamp(ground - SurfaceClearance, top, bottom);
            if (Math.Abs(player.Y - height) > 2)
                return Reserve(Towards(player, new(player.X, height), "对齐前方地面平台的拾取高度"));
        }
        if (edge - player.X <= 3)
        {
            if (++_progress.EdgeFrames >= 2) return Finish("已横穿到另一侧，检查实际拾取量");
            return new(null, 0, "确认已到另一侧边界");
        }
        _progress.EdgeFrames = 0;
        return Reserve(Towards(player, new(edge, player.Y), "沿当前台面向前扫取稀零箱"));
    }

    /// <summary>记录箱子所在区域的相对位置和扫取方向，用于遮挡后继续当前区段。</summary>
    private int StartPickupSweep(ScriptRect bounds, Point player, Point target, ScriptRect? surface)
    {
        var relative = new Point(target.X - bounds.X, target.Y - bounds.Y);
        var direction = target.X < player.X ? -1 : 1;
        if (_progress.Pickup is { } current && Math.Abs(target.X - player.X) <= 2)
        {
            // 人物已经贴近箱子时延续原方向，避免中心点抖动导致来回横移。
            var sameArea = surface is { } upper
                ? _progress.UpperPlatform is { } previous && SameUpperPlatform(previous, RelativeTo(upper, bounds))
                : _progress.UpperPlatform is null && Distance(current.RelativeTarget, relative) <= GroundPickupSweepDistance;
            if (sameArea) direction = current.Direction;
        }
        if (surface is { } platform) StartUpperView(platform, bounds);
        else _progress.UpperPlatform = null;
        _progress.Pickup = new(relative, direction);
        _progress.EdgeFrames = 0;
        return direction;
    }

    /// <summary>箱子暂时不可见时继续扫它所在的台面或地面坡段，扫完再找其他平台。</summary>
    private Step SweepPickupArea(Map map, ScriptRect bounds, Point player, int edge, PickupSweep pickup)
    {
        var anchor = new Point(bounds.X + pickup.RelativeTarget.X, bounds.Y + pickup.RelativeTarget.Y);
        Point end;
        if (_progress.UpperPlatform is { } upper)
        {
            var surface = map.Surfaces.FirstOrDefault(candidate => SameUpperPlatform(upper, RelativeTo(candidate, bounds)));
            if (surface.Width == 0) surface = upper with { X = bounds.X + upper.X, Y = bounds.Y + upper.Y };
            var surfaceEnd = pickup.Direction < 0 ? surface.X + 1 : surface.X + surface.Width - 2;
            end = new(Math.Clamp(surfaceEnd, bounds.X, edge), surface.Y - SurfaceClearance);
            anchor = anchor with { Y = end.Y };
        }
        else
        {
            // 地面坡段先穿过上次看到箱子的位置，再顺原方向扫货堆旁的一小段。
            var endX = Math.Clamp(anchor.X + pickup.Direction * GroundPickupSweepDistance, bounds.X, edge);
            var floor = GroundHeightAhead(map, endX, endX);
            end = new(endX, floor is { } height ? height - SurfaceClearance : anchor.Y);
        }

        var stage = LookingUp ? "沿箱子所在的台面继续扫取" : "沿箱子所在的地面或坡段继续扫取";
        var approachingBox = pickup.Direction * (anchor.X - player.X) > 1
            || Math.Abs(anchor.X - player.X) <= 1 && Math.Abs(anchor.Y - player.Y) > 2;
        if (!approachingBox && pickup.Direction * (end.X - player.X) <= 1)
        {
            if (Math.Abs(end.X - player.X) <= 1 && Math.Abs(end.Y - player.Y) > 2)
                return Reserve(Towards(player, new(player.X, end.Y), stage) with { TargetMove = true, UpperMove = LookingUp });
            const string complete = "已扫过箱子所在区段，接回原路线";
            _progress.Pickup = null;
            return LookingUp ? EndUpperView(complete) : new(null, 0, complete);
        }

        var aim = approachingBox ? anchor : end;
        var step = ApproachMaterial(map, player, aim, pickup.Direction);
        return Reserve(step with { Stage = stage, TargetMove = true, UpperMove = LookingUp });
    }

    /// <summary>识别轮廓短暂断开的下坡，保留原路线的右移，再按坡脚高度补扫一次。</summary>
    private Step? TryStartDownhill(Map map, ScriptRect bounds, Point player, int edge)
    {
        var ahead = player.X + (int)Math.Ceiling(MaximumPulseMilliseconds * MovementPerMillisecond * (double)speed);
        Point? previous = null;
        foreach (var foot in map.Ground.OrderBy(point => point.X))
        {
            if (previous is { } crest && crest.X <= ahead && player.X < foot.X && foot.X <= edge)
            {
                var width = foot.X - crest.X;
                var descent = foot.Y - crest.Y;
                // 现场的小地图在坡顶和坡脚之间漏读了一段轮廓。两端距离和落差符合短下坡才进入补扫。
                if (width is >= 4 and <= 18 && descent >= 4 && descent <= width)
                {
                    var relativeFoot = new Point(foot.X - bounds.X, foot.Y - bounds.Y);
                    if (_progress.Downhill == DownhillPhase.Finished && Distance(relativeFoot, _progress.DownhillFoot) <= 2)
                        return null;
                    _progress.DownhillFoot = relativeFoot;
                    return new('D', MaximumPulseMilliseconds, "沿原路线向右经过斜坡", NextDownhillPhase: DownhillPhase.Approached);
                }
            }
            previous = foot;
        }
        return null;
    }

    /// <summary>从当前站位直接下降到坡脚的拾取高度，随后短距离向右接回正常路线。</summary>
    private Step ContinueDownhill(Point player, ScriptRect bounds)
    {
        if (_progress.Downhill == DownhillPhase.Approached)
        {
            var lowerBy = bounds.Y + _progress.DownhillFoot.Y - SurfaceClearance - player.Y;
            if (lowerBy > 2)
            {
                var duration = MoveDuration(lowerBy, 500);
                return new('S', duration, "直接下降到坡脚拾取高度", NextDownhillPhase: DownhillPhase.Descended);
            }
            // 已经落到坡脚高度时直接补最后一段横移。
            _progress.Downhill = DownhillPhase.Descended;
        }
        var shortRight = Math.Clamp((int)Math.Ceiling(100 / speed), 25, 100);
        return new('D', shortRight, "短距离向右扫过坡脚", NextDownhillPhase: DownhillPhase.Finished);
    }

    /// <summary>对齐一次后从当前位置向右扫，轻微的高度读数抖动不打断横穿。</summary>
    private Step InspectUpperPlatform(Map map, ScriptRect bounds, ScriptRect upper, Point player, int edge)
    {
        var surface = map.Surfaces.FirstOrDefault(candidate => SameUpperPlatform(upper, RelativeTo(candidate, bounds)));
        if (surface.Width == 0 || player.X >= Math.Min(surface.X + surface.Width - 3, edge))
            return EndUpperView("继续向右，寻找下一个平台");
        var height = surface.Y - SurfaceClearance;
        if (!_progress.UpperAligned && Math.Abs(player.Y - height) > 2)
            return Reserve(Towards(player, new(player.X, height), "飞到上层平台的拾取高度") with { UpperMove = true });
        _progress.UpperAligned = true;
        return Reserve(Towards(player, new(edge, player.Y), "沿上层台面向右搜索稀零箱") with { UpperMove = true });
    }

    private void StartUpperView(ScriptRect surface, ScriptRect bounds)
    {
        var relative = RelativeTo(surface, bounds);
        if (_progress.UpperPlatform is { } current && SameUpperPlatform(current, relative)) return;
        _progress.UpperPlatform = relative;
        _progress.UpperInput = 0;
        _progress.UpperAligned = false;
    }

    private Step EndUpperView(string stage)
    {
        if (_progress.UpperPlatform is { } platform) _progress.UpperViews.Add(platform);
        _progress.UpperPlatform = null;
        _progress.Pickup = null;
        return new(null, 0, stage);
    }

    /// <summary>在本次横穿方向的附近寻找悬空台面，可识别人物等高或稍低处的平台。</summary>
    private ScriptRect? NearbyUpperPlatform(Map map, ScriptRect bounds, Point player, int edge)
    {
        var ahead = Math.Min(edge, player.X + 7);
        return map.Surfaces.Where(surface => surface.X <= ahead + 2 && surface.X + surface.Width > player.X + 3
            && _progress.UpperViews.All(visited => !SameUpperPlatform(visited, RelativeTo(surface, bounds)))
            && IsUpper(surface)).OrderBy(surface => surface.Y).Select(surface => (ScriptRect?)surface).FirstOrDefault();

        bool IsUpper(ScriptRect surface)
        {
            var probeX = Math.Clamp(player.X, surface.X, surface.X + surface.Width - 1);
            var floor = GroundHeightAhead(map, probeX, probeX);
            return floor is { } ground ? ground - surface.Y >= 8 : surface.Y <= player.Y - 11;
        }
    }

    private static ScriptRect RelativeTo(ScriptRect surface, ScriptRect bounds)
        => surface with { X = surface.X - bounds.X, Y = surface.Y - bounds.Y };

    private static bool SameUpperPlatform(ScriptRect first, ScriptRect second)
        => Math.Abs(first.Y - second.Y) <= 3 && first.X < second.X + second.Width && second.X < first.X + first.Width;

    /// <summary>有当前台面的箱子时先拾取同一处，附近清完后才转去别处。</summary>
    private (Point Position, ScriptRect? Surface)? FindPickupTarget(Map map, ScriptRect bounds, Point player, ScriptRect body,
        IReadOnlyList<SkyTopDropVision.Drop> boxes)
    {
        (Point Position, ScriptRect? Surface)? nearest = null;
        var onCurrentPlatform = false;
        foreach (var drop in boxes)
        {
            if (ProjectBox(map, player, body, drop.Bounds) is not { } target) continue;
            var samePlatform = _progress.UpperPlatform is { } current && target.Surface is { } surface
                && SameUpperPlatform(current, RelativeTo(surface, bounds));
            if (nearest is not null && (samePlatform == onCurrentPlatform
                ? Distance(player, target.Position) >= Distance(player, nearest.Value.Position) : onCurrentPlatform)) continue;
            nearest = target;
            onCurrentPlatform = samePlatform;
        }
        return nearest;
    }

    /// <summary>无法区分P1时，箱子须在队伍同一侧，并且所有有效投影都落在地面或同一块台面。</summary>
    private static (Point Position, ScriptRect? Surface)? FindPickupBesideTeam(Map map, Point player,
        IReadOnlyList<ScriptRect> bodies, IReadOnlyList<SkyTopDropVision.Drop> boxes)
    {
        if (map.Friends.Length == 0 || bodies.Count == 0) return null;
        var left = bodies.Min(CenterX);
        var right = bodies.Max(CenterX);
        (Point Position, ScriptRect? Surface)? nearest = null;
        foreach (var drop in boxes)
        {
            var x = CenterX(drop.Bounds);
            if (x >= left - 12 && x <= right + 12) continue;
            var targets = bodies.Select(body => ProjectBox(map, player, body, drop.Bounds))
                .Where(target => target.HasValue).Select(target => target.GetValueOrDefault()).ToArray();
            // 投影落到不同层时继续观察，同一层则可以先向它的拾取高度靠近。
            if (targets.Length == 0 || targets.Any(target => target.Surface != targets[0].Surface)) continue;
            var candidate = targets.MinBy(target => Distance(player, target.Position));
            if (nearest is null || Distance(player, candidate.Position) < Distance(player, nearest.Value.Position)) nearest = candidate;
        }
        return nearest;
    }

    /// <summary>用同帧角色和箱子的相对位置估算小地图落点，再对齐附近的台面高度。</summary>
    private static (Point Position, ScriptRect? Surface)? ProjectBox(Map map, Point player, ScriptRect body, ScriptRect box)
    {
        const int heightTolerance = 5; // 血条与箱体中心的画面高度和实际拾取点略有差异。
        var x = player.X + (int)Math.Round((CenterX(box) - CenterX(body)) / WorldScale);
        var y = player.Y + (int)Math.Round((box.Y + box.Height / 2d - body.Y - body.Height / 2d) / WorldScale);
        var surface = map.Surfaces.Where(candidate => x >= candidate.X - 2 && x <= candidate.X + candidate.Width + 1)
            .OrderBy(candidate => Math.Abs(y - (candidate.Y - SurfaceClearance))).FirstOrDefault();
        var upperError = surface.Width > 0 ? Math.Abs(y - (surface.Y - SurfaceClearance)) : int.MaxValue;
        var ground = GroundHeightAhead(map, x, x);
        var groundError = ground is { } floor ? Math.Abs(y - (floor - SurfaceClearance)) : int.MaxValue;
        if (upperError <= heightTolerance && upperError <= groundError)
            return (new(Math.Clamp(x, surface.X + 1, surface.X + surface.Width - 2), surface.Y - SurfaceClearance), surface);
        return ground is { } height && groundError <= heightTolerance ? (new(x, height - SurfaceClearance), null) : null;
    }

    private static double CenterX(ScriptRect area) => area.X + area.Width / 2d;

    private Step ApproachMaterial(Map map, Point player, Point target, int direction)
    {
        // 下坡时先沿当前地面向前，经过坡面后才能飞到更低的目标高度。
        var height = GroundHeightAhead(map, player.X, player.X) is { } floor
            ? Math.Min(target.Y, floor - SurfaceClearance) : target.Y;
        if (Math.Abs(height - player.Y) > 2)
            return Towards(player, new(player.X, height), "对齐可见稀零箱所在台面的拾取高度");
        if (Math.Abs(target.X - player.X) <= 1)
        {
            var side = target.X == player.X ? direction : target.X - player.X;
            return new(side < 0 ? 'A' : 'D', 25, "短按穿过稀零箱位置，下一帧复查");
        }
        return Move(map, player, new(target.X, player.Y), "沿台面靠近可见的稀零箱");
    }

    private Step Finish(string stage) { _progress.Finished = true; return new(null, 0, stage, Finished: true); }

    private Step Reserve(Step step)
    {
        if (step.Key is null) return step;
        var remaining = MaximumInputAtOneSpeed - _progress.UsedInput;
        var upperScan = step.UpperMove && !step.TargetMove;
        if (upperScan) remaining = Math.Min(remaining, MaximumUpperInputAtOneSpeed - _progress.UpperInput);
        var milliseconds = Math.Min(step.Milliseconds, (int)(remaining / speed));
        if (milliseconds < 20 && upperScan)
            return EndUpperView("平台拾取时间已用完，继续横穿");
        if (milliseconds < 20) return Finish("本轮搜索预算已用完，检查实际拾取量");
        var cost = (int)Math.Ceiling(milliseconds * speed);
        _progress.UsedInput += cost;
        if (upperScan) _progress.UpperInput += cost;
        if (step.NextDownhillPhase != DownhillPhase.None) _progress.Downhill = step.NextDownhillPhase;
        return step with { Milliseconds = milliseconds, ReservedInput = cost };
    }

    /// <summary>只撤回原生端明确未发出的输入；停止或回执不确定时保留预算，避免继续后重跑。</summary>
    internal void InputWasNotSent(Step step)
    {
        _progress.UsedInput -= step.ReservedInput;
        if (step.UpperMove && !step.TargetMove) _progress.UpperInput -= step.ReservedInput;
        _progress.Downhill = step.NextDownhillPhase switch
        {
            DownhillPhase.Approached => DownhillPhase.None,
            DownhillPhase.Descended => DownhillPhase.Approached,
            DownhillPhase.Finished => DownhillPhase.Descended,
            _ => _progress.Downhill
        };
    }

    /// <summary>横移前参考前方地形轮廓抬高，避免穿过坡面后在地下继续飞行。</summary>
    private Step Move(Map map, Point player, Point target, string stage)
    {
        if (GroundHeightAhead(map, player.X, target.X) is { } ground)
        {
            var ceiling = ground - SurfaceClearance;
            if (player.Y > ceiling + 1) return Towards(player, new(player.X, ceiling), "贴近地形表面，避免进入地板下方");
            target = target with { Y = Math.Min(target.Y, ceiling) };
        }
        return Towards(player, target, stage);
    }

    /// <summary>只用小地图上实心地形轮廓定高度，悬空台面及屏幕下边缘不能当作地面。</summary>
    private static int? GroundHeightAhead(Map map, int playerX, int targetX)
    {
        var ahead = playerX + Math.Clamp(targetX - playerX, -5, 5);
        return map.Ground.Where(point => point.X >= Math.Min(playerX, ahead) - 2 && point.X <= Math.Max(playerX, ahead) + 2)
            .Min(point => (int?)point.Y);
    }

    private Step Towards(Point current, Point target, string stage)
    {
        var dx = target.X - current.X; var dy = target.Y - current.Y;
        if (dx == 0 && dy == 0) return new(null, 0, stage, Checkpoint: true);
        var vertical = Math.Abs(dy) >= Math.Abs(dx);
        var delta = vertical ? dy : dx;
        var duration = MoveDuration(Math.Abs(delta), MaximumPulseMilliseconds);
        return new(vertical ? delta > 0 ? 'S' : 'W' : delta > 0 ? 'D' : 'A', duration, stage);
    }

    private int MoveDuration(int distance, int maximum)
        => Math.Clamp((int)Math.Ceiling(distance / (MovementPerMillisecond * (double)speed)), 25, maximum);

    private static int Distance(Point first, Point second) => Math.Max(Math.Abs(first.X - second.X), Math.Abs(first.Y - second.Y));

    internal static ScriptRect? FindHero(ScriptPixels pixels, Map map)
        => MatchHero(map, SkyTopSceneVision.FindPlayerCandidates(pixels, 540));

    private static ScriptRect? MatchHero(Map map, IReadOnlyList<ScriptRect> bodies)
    {
        if (map.Friends.Length == 0) return bodies.Count == 1 ? bodies[0] : null;
        if (map.Player is not { } player || bodies.Count != map.Friends.Length + 1
            || map.Friends.Any(friend => Math.Abs(friend.X - player.X) < 3)) return null;
        // 载具血条高度不同，仅以同一帧水平间距核对完整队伍；重叠、缺人或多解均只走有限横穿。
        var matches = bodies.Where(body =>
        {
            var available = bodies.Where(other => other != body).ToList();
            foreach (var friend in map.Friends.OrderBy(dot => dot.X))
            {
                var expected = body.X + body.Width / 2d + (friend.X - player.X) * WorldScale;
                var candidates = available.Where(other => Math.Abs(other.X + other.Width / 2d - expected) <= 22).ToArray();
                if (candidates.Length != 1) return false;
                available.Remove(candidates[0]);
            }
            return true;
        }).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>黄点可能覆盖波次数字上方；取3×3纯色中心，避免把10/10字形当作P1或漏掉地图外的黄点。</summary>
    internal static Map ReadMap(ScriptPixels pixels)
    {
        var yellow = new List<Point>(); var green = new List<Point>(); var platforms = new List<Point>(); var groundEdges = new List<Point>();
        bool Color(int x, int y, bool player)
        {
            var at = (y * pixels.Width + x) * 3;
            return player ? pixels.Bgr[at + 2] >= 245 && pixels.Bgr[at + 1] >= 245 && pixels.Bgr[at] < 30
                : pixels.Bgr[at + 1] >= 245 && pixels.Bgr[at + 2] < 30 && pixels.Bgr[at] < 30;
        }
        bool Gray(int x, int y)
        {
            var at = (y * pixels.Width + x) * 3;
            var low = Math.Min(pixels.Bgr[at], Math.Min(pixels.Bgr[at + 1], pixels.Bgr[at + 2]));
            var high = Math.Max(pixels.Bgr[at], Math.Max(pixels.Bgr[at + 1], pixels.Bgr[at + 2]));
            // 台面为半透明灰色，随背后场景变亮；用相对色差排除透出的树枝和远景。
            return low >= 55 && high <= 190 && high - low <= high * .28;
        }
        for (var y = 1; y < 95; y++) for (var x = 811; x < 929; x++)
        {
            for (var kind = 0; kind < 2; kind++)
            {
                var player = kind == 0;
                var coveredMarker = player && y >= 20 && Color(x, y, true)
                    && Color(x - 1, y - 1, true) && Color(x, y - 1, true) && Color(x + 1, y - 1, true)
                    && Color(x - 1, y, true) && Color(x + 1, y, true)
                    && (Color(x - 1, y + 1, true) || Color(x, y + 1, true) || Color(x + 1, y + 1, true));
                if (!coveredMarker && (!Color(x, y, player) || !Color(x - 1, y - 1, player) || !Color(x, y - 1, player)
                    || !Color(x + 1, y - 1, player) || !Color(x - 1, y, player) || !Color(x + 1, y, player)
                    || !Color(x - 1, y + 1, player) || !Color(x, y + 1, player) || !Color(x + 1, y + 1, player))) continue;
                var points = player ? yellow : green;
                if (!points.Any(point => Distance(point, new(x, y)) <= (player ? 2 : 8))) points.Add(new(x, y));
            }
            if (y is < 23 or > 62 || x < 814 || x > 924) continue;
            if (Gray(x, y) && !Gray(x, y - 1) && Gray(x + 1, y) && Gray(x + 2, y) && Gray(x + 3, y))
            {
                platforms.Add(new(x, y));
                // 悬空平台只有薄条，地面下方持续填灰；只用后者限制地下位置，不能把悬空平台当作地面。
                if (Enumerable.Range(1, 7).Count(offset => Gray(x, y + offset)) >= 5) groundEdges.Add(new(x, y));
            }
        }
        ScriptRect? bounds = platforms.Count > 0 ? new(platforms.Min(point => point.X), platforms.Min(point => point.Y),
            platforms.Max(point => point.X) - platforms.Min(point => point.X) + 4, platforms.Max(point => point.Y) - platforms.Min(point => point.Y) + 1) : null;
        // 同高度的两段悬空台面可能中间有空隙，保留局部连续段以免整排都触发抬镜头。
        var surfaces = new List<ScriptRect>();
        foreach (var row in platforms.Except(groundEdges).GroupBy(point => point.Y))
        {
            var start = row.First().X;
            var end = start;
            foreach (var point in row.Skip(1))
            {
                if (point.X - end > 3)
                {
                    if (end - start + 4 >= 9) surfaces.Add(new(start, row.Key, end - start + 4, 1));
                    start = point.X;
                }
                end = point.X;
            }
            if (end - start + 4 >= 9) surfaces.Add(new(start, row.Key, end - start + 4, 1));
        }
        // 背景透过半透明小地图时，同一平台的边缘会在相邻像素行断开。合并相接的短段，保留实际间隔。
        for (var index = 0; index < surfaces.Count; index++)
        {
            var surface = surfaces[index];
            for (var next = index + 1; next < surfaces.Count && surfaces[next].Y <= surface.Y + 1;)
            {
                var other = surfaces[next];
                if (other.Y == surface.Y || surface.X > other.X + other.Width || other.X > surface.X + surface.Width)
                { next++; continue; }
                var left = Math.Min(surface.X, other.X);
                var right = Math.Max(surface.X + surface.Width, other.X + other.Width);
                surface = surfaces[index] = new(left, surface.Y, right - left, 1);
                surfaces.RemoveAt(next);
            }
        }
        if (yellow.Count == 0)
        {
            var dots = SkyTopMiniMap.Find(pixels, new(810, 21, 120, 74), red: false, yellow: true);
            if (dots.Length == 1) yellow.Add(new(dots[0].X, dots[0].Y));
        }
        if (yellow.Count == 0)
        {
            // 波次字样只到第20行。下方露出的黄色仍可定位被绿点遮去一角的P1，整点被遮挡时不签发位置。
            var fragments = new List<Point>();
            for (var y = 21; y < 95; y++) for (var x = 811; x < 929; x++)
                if (Color(x, y, true)) fragments.Add(new(x, y));
            if (fragments.Count is > 0 and <= 9 && fragments.Max(point => point.X) - fragments.Min(point => point.X) <= 2
                && fragments.Max(point => point.Y) - fragments.Min(point => point.Y) <= 2)
                yellow.Add(new((int)Math.Round(fragments.Average(point => point.X)), (int)Math.Round(fragments.Average(point => point.Y))));
        }
        var ground = groundEdges.GroupBy(point => point.X).Select(column => new Point(column.Key, column.Max(point => point.Y))).ToArray();
        return new(yellow.Count == 1 ? yellow[0] : null, green.ToArray(), bounds, surfaces.ToArray(), ground);
    }
}
