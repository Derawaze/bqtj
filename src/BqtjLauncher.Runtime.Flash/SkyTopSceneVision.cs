using System.Text.RegularExpressions;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>天空顶战斗HUD及少量几何锚点；只处理950×600同帧像素，不读取桌面或猜账号身份。</summary>
internal static class SkyTopSceneVision
{
    // 各关卡共用小地图上方的波次、计时区域；数字补读只能在该范围内裁剪，不能截断波次。
    internal static readonly ScriptRect BattleHud = new(800, 0, 150, 75);
    internal sealed record Round(int Finished, int Total, int Seconds);
    internal sealed record LootGroup(ScriptRect Bounds, bool TouchesRewardOverlay, string Name = "");
    // 抽奖栏是游戏自身的固定遮挡，不是可关闭的弹窗；其下沿附近的部分图案仍可能属于被遮挡物品。
    internal static readonly ScriptRect RewardOverlay = new(260, 0, 425, 73);

    /// <summary>先确认生命HUD，再检查绿色AI字样的纵向范围；顶部角色的薄血条不能冒充AI标记。</summary>
    internal static bool? ReadBattleAi(ScriptPixels image)
    {
        var orange = 0; var green = 0; var firstGreenRow = 23; var lastGreenRow = -1;
        for (var y = 10; y < 24; y++) for (var x = 60; x < 190; x++)
        {
            var i = (y * image.Width + x) * 3;
            if (image.Bgr[i + 2] > 180 && image.Bgr[i + 1] is > 70 and < 220 && image.Bgr[i] < 80) orange++;
        }
        if (orange < 80) return null;
        for (var y = 6; y < 23; y++) for (var x = 6; x < 23; x++)
        {
            var i = (y * image.Width + x) * 3;
            if (image.Bgr[i + 1] > 150 && image.Bgr[i + 1] - image.Bgr[i + 2] > 70 && image.Bgr[i + 1] - image.Bgr[i] > 70)
            {
                green++; firstGreenRow = Math.Min(firstGreenRow, y); lastGreenRow = Math.Max(lastGreenRow, y);
            }
        }
        // 真实AI字样高约10px，现场误判的等级/血条只有3px；不靠绿色像素总量推断开关。
        return green >= 8 && lastGreenRow - firstGreenRow + 1 >= 7;
    }

    /// <summary>只接受画面上方抽奖栏的完整通关提示。每日40次用完后仍可通关，缺少提示不说明战斗未结束。</summary>
    internal static bool HasClearBanner(IReadOnlyList<ScriptText> text)
        => text.Any(line => line.Confidence >= .8 && Intersects(line.Bounds, RewardOverlay)
            && string.Concat(line.Text.Where(character => !char.IsWhiteSpace(character))) == "通关抽奖获得");

    /// <summary>确认场景中的出口且无弹层遮挡；修罗可直接使用，材料仍额外核对末波。</summary>
    internal static bool HasVisibleExit(ScriptRect? arrow, ScriptPixels pixels)
        => arrow is not null && !HasBlockingPanel(pixels);

    /// <summary>材料战斗核对末波和场景出口，不能仅凭末波数字开始拾取。</summary>
    internal static bool HasCompletedWavesAndExit(Round? round, ScriptRect? arrow, ScriptPixels pixels)
        => round is { Total: > 0 } value && value.Finished == value.Total && HasVisibleExit(arrow, pixels);

    internal static Round? ReadRound(IReadOnlyList<ScriptText> text)
    {
        var lines = text.Where(line => line.Bounds.X >= 800 && line.Bounds.Y < 75).OrderBy(line => line.Bounds.X);
        var value = string.Join(" ", lines.Select(line => line.Text));
        // OCR有时把“7/7 05:32”连成“7/705:32”；分钟固定两位，避免把705误作总波数。
        var match = Regex.Match(value, @"(?<!\d)(\d{1,2})\s*/\s*(\d{1,2}?)\s*(\d{2})\s*[:：]([0-5]\d)(?!\d)");
        if (!match.Success) return null;
        var done = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var total = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
        return total > 0 && done <= total && seconds < 60 ? new(done, total, minutes * 60 + seconds) : null;
    }

    /// <summary>战后角色由场景内唯一的绿色横向生命条定位；HUD固定血条及掉落小色块不参与。</summary>
    internal static ScriptRect? FindPlayer(ScriptPixels image)
        => FindPlayer(image, 490);

    /// <summary>上沿移动只查最上方23像素：角色到顶时血条落在此处，下方绿色宝石不参与边界判断。</summary>
    internal static ScriptRect? FindTopEdgePlayer(ScriptPixels image)
        => FindPlayer(image, 23);

    private static ScriptRect? FindPlayer(ScriptPixels image, int scanHeight)
    {
        var bodies = FindPlayerCandidates(image, scanHeight);
        return bodies.Count switch
        {
            0 => FindPlayerBehindReward(image, scanHeight),
            1 => bodies[0],
            _ => null
        };
    }

    /// <summary>抽奖栏压暗整条血条时，只在栏内按双层绿色和黑边补定位。</summary>
    private static ScriptRect? FindPlayerBehindReward(ScriptPixels image, int scanHeight)
    {
        ScriptRect? player = null;
        var endX = Math.Min(image.Width - 1, RewardOverlay.X + RewardOverlay.Width - 1);
        var endY = Math.Min(scanHeight, Math.Min(image.Height, RewardOverlay.Height) - 5);
        for (var y = RewardOverlay.Y + 1; y < endY; y++)
        {
            var start = -1;
            for (var x = RewardOverlay.X + 1; x <= endX; x++)
            {
                var green = x < endX && IsRewardHealth(image, x, y);
                if (green && start < 0) start = x;
                if (green || start < 0) continue;
                var width = x - start;
                var center = start + width / 2;
                // 上层两行和下层暗绿在同一位置，上下还有黑边；奖励图案上的绿色细线不能当血条。
                if (width is >= 23 and <= 85 && IsRewardHealth(image, center, y + 1)
                    && IsRewardHealth(image, center, y + 2, lower: true)
                    && IsRewardHealth(image, center, y + 3, lower: true)
                    && IsRewardHealthBorder(image, center, y - 1) && IsRewardHealthBorder(image, center, y + 5))
                {
                    if (player is not null) return null;
                    player = new(center - 6, y + 38, 12, 20);
                }
                start = -1;
            }
        }
        return player;
    }

    private static bool IsRewardHealth(ScriptPixels image, int x, int y, bool lower = false)
    {
        var at = (y * image.Width + x) * 3;
        var (blue, green, red) = (image.Bgr[at], image.Bgr[at + 1], image.Bgr[at + 2]);
        return lower ? green is >= 46 and <= 58 && red is >= 10 and <= 21 && blue <= 5
            : green is >= 65 and <= 78 && red <= 5 && blue is >= 4 and <= 16;
    }

    private static bool IsRewardHealthBorder(ScriptPixels image, int x, int y)
    {
        var at = (y * image.Width + x) * 3;
        return image.Bgr[at] <= 4 && image.Bgr[at + 1] <= 4 && image.Bgr[at + 2] <= 4;
    }

    /// <summary>保留所有有效血条候选，供小地图已确认P1方向的关卡选择对应角色；旧入口仍要求唯一。</summary>
    internal static IReadOnlyList<ScriptRect> FindPlayerCandidates(ScriptPixels image, int scanHeight = 490)
    {
        var bars = new List<ScriptRect>();
        for (var y = 0; y < scanHeight; y++)
        {
            var start = -1;
            for (var x = 0; x <= image.Width; x++)
            {
                var green = x < image.Width && IsHealth(image, x, y);
                if (green && start < 0) start = x;
                if (green || start < 0) continue;
                var width = x - start;
                // 生命条是薄横条；弹药箱和品质光团也会出现绿色长段，纵向厚度必须排除。
                var center = start + width / 2;
                var thick = y >= 4 && IsHealth(image, center, y - 4) || y + 4 < image.Height && IsHealth(image, center, y + 4);
                // 小地图压暗血条时，连续亮绿可缩到22px。仅在右上角同时看到下一行暗绿条时接纳这类短条。
                var dimmed = width == 22 && y < 23 && start >= image.Width - 70 && IsDimHealth(image, center, y + 1);
                if ((dimmed || width is >= 23 and <= 85) && !thick && !bars.Any(bar => Math.Abs(bar.Y - y) <= 5 && Math.Abs(bar.X - start) <= 8))
                    bars.Add(new(start, y, width, 3));
                start = -1;
            }
        }
        return bars.Select(found => new ScriptRect(found.X + found.Width / 2 - 6, found.Y + 38, 12, 20)).ToArray();
    }

    /// <summary>只把关卡优先材料交给路线；宝箱和装备可顺带拾取，不阻挡完成。</summary>
    internal static IReadOnlyList<LootGroup> FindLootGroups(ScriptPixels image, ScriptRect? player, ScriptRect? exit, SkyTopDropVision.Catalog? catalog = null)
        => SkyTopDropVision.Find(image, player, exit, catalog).Where(item => item.Required).Select(item => new LootGroup(item.Bounds, Intersects(Expand(item.Bounds, 12), RewardOverlay), item.Name)).ToArray();

    internal static bool Intersects(ScriptRect a, ScriptRect b)
        => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
    private static ScriptRect Expand(ScriptRect box, int amount) => new(box.X - amount, box.Y - amount, box.Width + amount * 2, box.Height + amount * 2);

    /// <summary>拾取期间不在大块游戏面板上发移动；固定抽奖栏仅占上沿，不属于阻挡面板。</summary>
    internal static bool HasBlockingPanel(ScriptPixels image)
    {
        var dark = 0; var total = 0;
        for (var y = 100; y < 460; y += 10) for (var x = 150; x < 800; x += 10)
        {
            var offset = (y * image.Width + x) * 3; total++;
            if (Math.Max(image.Bgr[offset], Math.Max(image.Bgr[offset + 1], image.Bgr[offset + 2])) < 45) dark++;
        }
        return dark > total * .6;
    }

    /// <summary>用连续平坦背景区分修罗的黑色地形与遮挡面板，抽奖栏消失后同样适用。</summary>
    internal static bool HasShuraBlockingPanel(ScriptPixels image)
    {
        if (!HasBlockingPanel(image)) return false;
        Span<int> tones = stackalloc int[512];
        var flatRows = 0;
        for (var y = 100; y < 460; y += 10)
        {
            tones.Clear();
            var dominant = 0;
            for (var x = 150; x < 800; x += 10)
            {
                var at = (y * image.Width + x) * 3;
                var b = image.Bgr[at]; var g = image.Bgr[at + 1]; var r = image.Bgr[at + 2];
                if (Math.Max(r, Math.Max(g, b)) >= 45) continue;
                var tone = (r / 6 * 8 + g / 6) * 8 + b / 6;
                dominant = Math.Max(dominant, ++tones[tone]);
            }
            flatRows = dominant >= 53 ? flatRows + 1 : 0;
            // 洞穴横沟可连续约70像素纯黑，不能凭50像素暗带认定弹窗。
            // 大面板需要至少150像素的连续平坦背景；有标题或确认按钮的面板仍优先由OCR处理。
            if (flatRows >= 15) return true;
        }
        return false;
    }

    /// <summary>末波结束的金色出口箭头是大面积连通图形；不把金色卷轴或HUD文字当成完成。</summary>
    internal static ScriptRect? FindExitArrow(ScriptPixels image)
        => FindExitArrow(image, out _);

    /// <summary>修罗和材料共用战斗出口识别。暗金主体、浅色描边和尖端用于排除相近的战斗特效。</summary>
    internal static ScriptRect? FindBattleExitArrow(ScriptPixels image)
        => FindExitArrow(image, edgeOnly: false, out _, verified: true)
            ?? FindExitArrow(image, edgeOnly: true, out _, verified: true);

    /// <summary>诊断只返回候选形状数值，便于回放现场图片，不包含角色名或OCR正文。</summary>
    internal static ScriptRect? FindExitArrow(ScriptPixels image, out string diagnostic)
        => FindExitArrow(image, edgeOnly: false, out diagnostic);

    private static ScriptRect? FindExitArrow(ScriptPixels image, bool edgeOnly, out string diagnostic, bool verified = false)
    {
        var minX = edgeOnly ? 44 : 100;
        var minY = edgeOnly ? 48 : 100;
        var maxX = image.Width - (edgeOnly ? 0 : 10);
        var maxY = Math.Min(image.Height, edgeOnly ? 550 : 520);
        var details = new List<string>();
        var visited = new bool[image.Width * image.Height];
        var stack = new Stack<int>();
        ScriptRect? result = null;
        IReadOnlyList<ScriptRect>? players = null;
        for (var y = minY; y < maxY; y++)
            for (var x = minX; x < maxX; x++)
            {
                var index = y * image.Width + x;
                if (visited[index] || !IsGold(image, x, y)) continue;
                var left = x; var right = x; var top = y; var bottom = y; var size = 0; var shadedGold = 0;
                stack.Push(index); visited[index] = true;
                while (stack.TryPop(out var current))
                {
                    var px = current % image.Width; var py = current / image.Width;
                    left = Math.Min(left, px); right = Math.Max(right, px); top = Math.Min(top, py); bottom = Math.Max(bottom, py); size++;
                    if (image.Bgr[current * 3 + 2] <= 235) shadedGold++;
                    Visit(px - 1, py); Visit(px + 1, py); Visit(px, py - 1); Visit(px, py + 1);
                }
                var width = right - left + 1; var height = bottom - top + 1;
                if (size < 30 || width < (edgeOnly ? 14 : 20) || height < 10) continue;
                // 只为贴着扫描边界的残片放宽面积；8像素容纳浅描边和深色轮廓，不能放宽整条顶部区域。
                const int outlineMargin = 8;
                if (edgeOnly && left > minX + outlineMargin && right < maxX - 1 - outlineMargin
                    && top > minY + outlineMargin && bottom < maxY - 1 - outlineMargin) continue;
                var leftEdge = 0; var rightEdge = 0; var topEdge = 0; var bottomEdge = 0;
                var verticalMiddle = 0; var horizontalMiddle = 0;
                for (var py = top; py <= bottom; py++)
                {
                    if (IsGold(image, left, py)) leftEdge++;
                    if (IsGold(image, right, py)) rightEdge++;
                    if (IsGold(image, left + width / 2, py)) verticalMiddle++;
                }
                for (var px = left; px <= right; px++)
                {
                    if (IsGold(image, px, top)) topEdge++;
                    if (IsGold(image, px, bottom)) bottomEdge++;
                    if (IsGold(image, px, top + height / 2)) horizontalMiddle++;
                }
                details.Add($"{left},{top},{width},{height}: area={size},edges={leftEdge}/{rightEdge}/{topEdge}/{bottomEdge},middle={verticalMiddle}/{horizontalMiddle}");
                // 出口会旋转，尖端可能落在四边任意一边；旋转后仍要有大连通主体，排除矩形装备色块。
                if (size < (edgeOnly ? 150 : 350) || width is < 14 or > 90 || height is < 14 or > 90) continue;
                // 出口以暗金色填充为主。亮橙火光也有浅色边缘，仍须核对主体色。
                var longSide = Math.Max(width, height); var shortSide = Math.Min(width, height);
                var wideArrow = !edgeOnly && longSide > 2 * shortSide;
                if ((verified || longSide > 1.8 * shortSide) && shadedGold * 2 < size) continue;
                if (wideArrow && (!verified || longSide > 2.5 * shortSide)) continue;
                if (edgeOnly && longSide > 3 * shortSide) continue;
                var horizontalArrow = Math.Min(leftEdge, rightEdge) <= 6 && verticalMiddle >= height / 2;
                var verticalArrow = Math.Min(topEdge, bottomEdge) <= 6 && horizontalMiddle >= width / 2;
                if (wideArrow)
                {
                    // 实测有64×28的完整宽箭头，放宽到2.5:1时仍要求能确认钝尾。
                    horizontalArrow &= width > height && Math.Max(leftEdge, rightEdge) >= height / 2;
                    verticalArrow &= height > width && Math.Max(topEdge, bottomEdge) >= width / 2;
                }
                if (!horizontalArrow && !verticalArrow) continue;
                var body = new ScriptRect(left, top, width, height);
                if (verified && !HasPaleArrowOutline(image, body)) continue;
                if (verified && IsPlayerWing(image, body, players ??= FindPlayerCandidates(image, 540))) continue;
                if (result is not null) { diagnostic = string.Join(";", details); return null; }
                result = body;
            }
        diagnostic = string.Join(";", details);
        return result;

        void Visit(int x, int y)
        {
            if (x < minX || x >= maxX || y < minY || y >= maxY) return;
            var index = y * image.Width + x;
            if (visited[index]) return;
            visited[index] = true;
            if (IsGold(image, x, y)) stack.Push(index);
        }
    }

    /// <summary>角色翅膀的金色翼面紧贴带血条的人物，并有亮红色的翼骨或边缘。</summary>
    private static bool IsPlayerWing(ScriptPixels image, ScriptRect body, IReadOnlyList<ScriptRect> players)
    {
        if (!players.Any(player => Math.Abs(player.X + player.Width / 2 - body.X - body.Width / 2) <= 58
            && Math.Abs(player.Y + player.Height / 2 - body.Y - body.Height / 2) <= 55)) return false;
        const int margin = 6;
        var red = 0;
        for (var y = Math.Max(0, body.Y - margin); y < Math.Min(image.Height, body.Y + body.Height + margin); y++)
            for (var x = Math.Max(0, body.X - margin); x < Math.Min(image.Width, body.X + body.Width + margin); x++)
            {
                var at = (y * image.Width + x) * 3;
                if (image.Bgr[at + 2] >= 150 && image.Bgr[at + 1] <= 75 && image.Bgr[at] <= 85 && ++red >= 12)
                    return true;
            }
        return false;
    }

    /// <summary>验证金色主体附近的浅描边，区分贴边箭头与血条、装饰和掉落色块。</summary>
    private static bool HasPaleArrowOutline(ScriptPixels image, ScriptRect body)
    {
        // 旋转后金色填充与浅边之间仍有深色线，现场残缺箭头的浅边距主体可达5像素。
        const int distance = 5;
        var pale = 0; var outer = 0;
        for (var y = Math.Max(0, body.Y - distance); y < Math.Min(image.Height, body.Y + body.Height + distance); y++)
            for (var x = Math.Max(0, body.X - distance); x < Math.Min(image.Width, body.X + body.Width + distance); x++)
            {
                var at = (y * image.Width + x) * 3;
                if (image.Bgr[at] < 100 || image.Bgr[at + 1] < 140 || image.Bgr[at + 2] < 145) continue;
                var adjacent = false;
                for (var yy = Math.Max(body.Y, y - distance); yy < Math.Min(body.Y + body.Height, y + distance + 1) && !adjacent; yy++)
                    for (var xx = Math.Max(body.X, x - distance); xx < Math.Min(body.X + body.Width, x + distance + 1); xx++)
                    {
                        if (!IsGold(image, xx, yy)) continue;
                        adjacent = true;
                        break;
                    }
                if (!adjacent) continue;
                pale++;
                // 边界外也要有描边，排除金色页签上的浅色文字。
                if (x < body.X || x >= body.X + body.Width || y < body.Y || y >= body.Y + body.Height) outer++;
                if (pale >= 12 && outer >= 8) return true;
            }
        return false;
    }

    /// <summary>将同一行的材料名与独立计数框关联，再交给领域规则判断两项限额；不跨行拼数字。</summary>
    internal static DailyMaterialQuota? ReadQuota(ScriptPixels pixels, IReadOnlyList<ScriptText> text)
        => DailyMaterialQuota.Parse(ReadQuotaLines(pixels, text));

    /// <summary>按本关材料名解释单项拾取计数，复用同帧名称、数字和颜色关联。</summary>
    internal static MaterialQuota? ReadPickupQuota(ScriptPixels pixels, IReadOnlyList<ScriptText> text, string material)
        => MaterialQuota.Parse(ReadQuotaLines(pixels, text, material), material);

    private static List<MaterialQuotaLine> ReadQuotaLines(ScriptPixels pixels, IReadOnlyList<ScriptText> text, string? material = null)
    {
        var lines = new List<MaterialQuotaLine>();
        foreach (var line in text)
        {
            var content = line.Text; var bounds = line.Bounds;
            if (material is not null)
            {
                var normalized = content.Normalize(System.Text.NormalizationForm.FormKC);
                var daily = Regex.Match(normalized, Regex.Escape(material) + @"\s*\(?\s*(\d+\s*/\s*\d+)");
                if (daily.Success)
                {
                    // OCR可能把每日与总上限合成一框；按中英文字宽估计每日数字区域，排除总计数的蓝色。
                    var number = daily.Groups[1];
                    static double Width(string value) => value.Sum(character => character > 255 ? 2d : 1d);
                    var total = Width(normalized);
                    var left = bounds.X + (int)(bounds.Width * Width(normalized[..number.Index]) / total);
                    var right = bounds.X + (int)Math.Ceiling(bounds.Width * Width(normalized[..(number.Index + number.Length)]) / total);
                    lines.Add(new(content, IsQuotaGreen(pixels, new(left - 2, bounds.Y, right - left + 4, bounds.Height))));
                    continue;
                }
            }
            var label = material is not null ? content.Contains(material, StringComparison.Ordinal)
                : content.Contains("冷冻宝石", StringComparison.Ordinal) || content.Contains("守护宝石", StringComparison.Ordinal)
                || content.Contains("冥王图鉴", StringComparison.Ordinal);
            if (label && !Regex.IsMatch(content, @"\d+\s*/\s*\d+"))
            {
                // 仅找右侧80px内、行中心差不超过小框半高的数字；允许12px框重叠，不借用上下行计数。
                var counters = text.Where(other => Regex.IsMatch(other.Text, @"^[\s({（\[]*\d+\s*/\s*\d+[\s)}）\]]*$")
                    && other.Bounds.X - (bounds.X + bounds.Width) is >= -12 and <= 80
                    && Math.Abs(other.Bounds.Y * 2 + other.Bounds.Height - bounds.Y * 2 - bounds.Height)
                        <= Math.Min(bounds.Height, other.Bounds.Height)).ToArray();
                if (counters.Length == 1)
                {
                    var count = counters[0]; content += count.Text;
                    var left = Math.Min(bounds.X, count.Bounds.X); var top = Math.Min(bounds.Y, count.Bounds.Y);
                    bounds = new(left, top, Math.Max(bounds.X + bounds.Width, count.Bounds.X + count.Bounds.Width) - left,
                        Math.Max(bounds.Y + bounds.Height, count.Bounds.Y + count.Bounds.Height) - top);
                }
            }
            // 绿色证据与拼接后的名称、计数仍来自同一截图，不缓存上一轮颜色。
            lines.Add(new(content, IsQuotaGreen(pixels, bounds)));
        }
        return lines;
    }

    /// <summary>只看材料计数这一行的绿色笔画；青色未满计数的蓝分量较高，不能当作绿色。</summary>
    internal static bool IsQuotaGreen(ScriptPixels pixels, ScriptRect bounds)
    {
        var green = 0; var colored = 0;
        for (var y = Math.Max(0, bounds.Y); y < Math.Min(pixels.Height, bounds.Y + bounds.Height); y++)
            for (var x = Math.Max(0, bounds.X); x < Math.Min(pixels.Width, bounds.X + bounds.Width); x++)
            {
                var offset = (y * pixels.Width + x) * 3;
                var b = pixels.Bgr[offset]; var g = pixels.Bgr[offset + 1]; var r = pixels.Bgr[offset + 2];
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 60 && Math.Max(g, b) > 100) colored++;
                if (g >= 100 && g - r >= 40 && g - b >= 35) green++;
            }
        return green >= 8 && green >= colored * .6;
    }

    private static bool IsHealth(ScriptPixels image, int x, int y)
    {
        var offset = (y * image.Width + x) * 3;
        return image.Bgr[offset + 1] > 160 && image.Bgr[offset + 2] < 130 && image.Bgr[offset] < 140;
    }

    private static bool IsGold(ScriptPixels image, int x, int y)
    {
        var offset = (y * image.Width + x) * 3;
        return image.Bgr[offset + 2] > 180 && image.Bgr[offset + 1] is > 90 and < 225 && image.Bgr[offset] < 75;
    }

    /// <summary>小地图遮罩下血条仍保留一行偏暗的纯绿色。</summary>
    private static bool IsDimHealth(ScriptPixels image, int x, int y)
    {
        var offset = (y * image.Width + x) * 3;
        var green = image.Bgr[offset + 1];
        return green >= 125 && green - Math.Max(image.Bgr[offset], image.Bgr[offset + 2]) >= 50;
    }
}
