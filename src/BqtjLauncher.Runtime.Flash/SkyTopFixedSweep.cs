using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>天空顶先向上再沿顶向右，另为可见剩余材料生成一次补捡路线，避免在错误的出口矩形内空扫。</summary>
internal static class SkyTopFixedSweep
{
    internal sealed record Settings(int MaxRiseMilliseconds, int MaxRightMilliseconds, int RowSpacing, int PulseMilliseconds,
        ScriptRect? MiniMap = null);
    internal sealed record Pulse(char Key, char? Second, int Milliseconds);

    /// <summary>目标材料确定拾取区域；40px内的血石帮助覆盖同一小堆，远处或单独血石不引起绕路。</summary>
    internal static ScriptRect? PickupArea(IReadOnlyList<SkyTopDropVision.Drop> visible)
    {
        var targets = visible.Where(item => item.Required).Select(item => item.Bounds).ToArray();
        if (targets.Length == 0) return null;
        var hints = visible.Where(item => item.Kind == SkyTopDropVision.DropKind.BloodStone
            && targets.Any(target => item.Bounds.X <= target.X + target.Width + 40 && item.Bounds.X + item.Bounds.Width >= target.X - 40
                && item.Bounds.Y <= target.Y + target.Height + 40 && item.Bounds.Y + item.Bounds.Height >= target.Y - 40))
            .Select(item => item.Bounds);
        var boxes = targets.Concat(hints).ToArray();
        var left = boxes.Min(box => box.X) - 20; var top = boxes.Min(box => box.Y) - 20;
        return new(left, top, boxes.Max(box => box.X + box.Width) - left + 20,
            boxes.Max(box => box.Y + box.Height) - top + 20);
    }

    /// <summary>从相邻武器和装备中选画面范围最大的一堆；同样大时选离人物近的，零散单件不绕路。</summary>
    internal static ScriptRect? PartsPickupArea(IReadOnlyList<SkyTopDropVision.Drop> visible, ScriptRect? player)
    {
        var remaining = visible.Where(drop => drop.Kind is SkyTopDropVision.DropKind.Weapon or SkyTopDropVision.DropKind.Equipment)
            .Select(drop => drop.Bounds).ToList();
        ScriptRect? best = null;
        var bestSize = 0;
        var bestDistance = int.MaxValue;
        while (remaining.Count > 0)
        {
            var group = new List<ScriptRect> { remaining[^1] };
            remaining.RemoveAt(remaining.Count - 1);
            for (var next = 0; next < group.Count; next++)
            {
                var box = group[next];
                var nearby = new ScriptRect(box.X - 48, box.Y - 26, box.Width + 96, box.Height + 52);
                for (var index = remaining.Count - 1; index >= 0; index--)
                {
                    if (!SkyTopSceneVision.Intersects(nearby, remaining[index])) continue;
                    group.Add(remaining[index]);
                    remaining.RemoveAt(index);
                }
            }
            if (group.Count == 1) continue;
            var left = group.Min(box => box.X); var top = group.Min(box => box.Y);
            var area = new ScriptRect(left, top, group.Max(box => box.X + box.Width) - left,
                group.Max(box => box.Y + box.Height) - top);
            var size = area.Width * area.Height;
            var distance = player is { } hero
                ? Math.Abs(area.X + area.Width / 2 - hero.X - hero.Width / 2)
                    + Math.Abs(area.Y + area.Height / 2 - hero.Y - hero.Height / 2)
                : 0;
            if (size < bestSize || size == bestSize && distance >= bestDistance) continue;
            best = area; bestSize = size; bestDistance = distance;
        }
        return best is { } pile ? new(pile.X - 12, pile.Y - 12, pile.Width + 24, pile.Height + 24) : null;
    }

    /// <summary>必须靠近画面边缘，且一次已确认短按后人物不再移动；出口仍平移时不能把镜头跟随误当碰壁。</summary>
    internal static bool AtBoundary(ScriptRect? before, ScriptRect? oldExit, ScriptRect? after, ScriptRect? newExit, bool horizontal)
    {
        if (before is not { } first || after is not { } last) return false;
        if (horizontal ? last.X + last.Width < 910 : last.Y > 60) return false;
        if (Math.Abs(horizontal ? last.X - first.X : last.Y - first.Y) > 2) return false;
        if (oldExit is { } old && newExit is { } current
            && Math.Abs(horizontal ? current.X + current.Width / 2 - old.X - old.Width / 2
                : current.Y + current.Height / 2 - old.Y - old.Height / 2) > 4) return false;
        return true;
    }

    /// <summary>人物相对出口中心的位移消除镜头平移。只接受与本次按键方向一致的位移，排除箭头旋转抖动。</summary>
    internal static double? MeasuredSpeed(ScriptRect before, ScriptRect oldExit, ScriptRect after, ScriptRect newExit, char key, int milliseconds)
    {
        var horizontal = key is 'A' or 'D';
        var delta = Center(after) - Center(newExit) - Center(before) + Center(oldExit);
        var forward = key is 'W' or 'A' ? -delta : delta;
        return forward >= 5 ? Math.Clamp(forward / milliseconds, .15, 2) : null;

        double Center(ScriptRect rect) => horizontal ? rect.X + rect.Width / 2d : rect.Y + rect.Height / 2d;
    }

    /// <summary>靠近掉落区左上侧，再扫右、下、左一轮。每日材料横向多扫一段，装备堆只扫本身的宽度。</summary>
    internal static IReadOnlyList<Pulse> Build(ScriptRect hero, Settings settings, double speedX, double speedY, ScriptRect area,
        double horizontalCoverage = 2.4)
    {
        var x = hero.X + hero.Width / 2d; var y = hero.Y + hero.Height / 2d;
        var left = area.X; var right = area.X + area.Width * horizontalCoverage;
        var steps = new List<Pulse>();
        var rows = Math.Max(1, (int)Math.Ceiling(area.Height / (double)settings.RowSpacing));
        var lower = area.Y + area.Height / (double)rows;
        Move(left, area.Y);
        Move(right, area.Y); Move(right, lower); Move(left, lower);
        return steps;

        void Move(double targetX, double targetY)
        {
            var dx = targetX - x; var dy = targetY - y;
            var horizontal = Math.Abs(dx) / speedX; var vertical = Math.Abs(dy) / speedY;
            var diagonal = Math.Min(horizontal, vertical);
            if (diagonal < 10) diagonal = 0;
            if (diagonal >= 10) Add(dy > 0 ? 'S' : 'W', dx > 0 ? 'D' : 'A', diagonal);
            if (horizontal - diagonal >= 10) Add(dx > 0 ? 'D' : 'A', null, horizontal - diagonal);
            if (vertical - diagonal >= 10) Add(dy > 0 ? 'S' : 'W', null, vertical - diagonal);
            x = targetX; y = targetY;
        }
        void Add(char key, char? second, double duration)
        {
            var remaining = (int)Math.Round(duration);
            while (remaining > 0)
            {
                var milliseconds = Math.Min(settings.PulseMilliseconds, remaining);
                steps.Add(new(key, second, milliseconds)); remaining -= milliseconds;
            }
        }
    }

}
