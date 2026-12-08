using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>修罗列表、周通关记录和难度按钮的观察规则；不加载掉落图案，也不推断账号身份。</summary>
internal static class ShuraSceneVision
{
    internal static readonly ScriptRect Full = new(0, 0, 950, 600);
    internal static readonly ScriptRect Menu = new(60, 10, 830, 510);
    internal static readonly ScriptRect ReviveMenu = new(255, 135, 440, 220);
    internal static readonly ScriptRect DifficultyMenu = new(255, 110, 440, 320);
    internal static readonly ScriptRect TreasureHeader = new(400, 0, 450, 100);
    internal static readonly (int X, int Y) TreasureButton = (790, 55);
    internal sealed record TreasureProgress(int Claimed, int Total);
    internal static readonly (int X, int Y) Entry = (226, 45), ListClose = (872, 27), DifficultyClose = (680, 126), ReturnToList = (405, 456);
    internal sealed record Stage(string Name, int X, int Y)
    {
        internal string DisplayName => Name.Length > 0 ? Name : $"{(X < 475 ? "左" : "右")}列第{(Y - 104) / 38 + 1}项";
    }
    // 周记录的难度决定是否跳过；用时只是显示资料，识别不到时留空，不能伪造为0。
    internal sealed record WeeklyRecord(int Difficulty, int? Seconds);
    internal sealed record RecordIcons(ScriptPixels Clock, IReadOnlyDictionary<int, ScriptPixels> Completed);
    // 只登记实机采集并确认过的周记录，未采集档位仍走文字识别。
    private static readonly (int Level, string File)[] CompletedIconFiles =
        [(2, "two"), (3, "three"), (4, "four"), (5, "five"), (6, "six"), (7, "seven"), (8, "eight"), (9, "nine")];
    private sealed record ResourcePack(string Map, Stage[] Stages);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    internal static string ResourcePath => Path.Combine(AppContext.BaseDirectory, "scripts", "resources", "automation", "maps", "shura", "catalog.json");

    /// <summary>加载两列入口位置。资源名只供旧夹具和校准使用，执行计划从当前画面取名。</summary>
    internal static Stage[] LoadStages()
    {
        var pack = JsonSerializer.Deserialize<ResourcePack>(File.ReadAllText(ResourcePath), JsonOptions)
            ?? throw new InvalidDataException("修罗关卡资源为空。");
        if (pack.Map != "修罗地图" || pack.Stages.Length == 0) throw new InvalidDataException("修罗关卡资源不匹配。");
        return pack.Stages;
    }

    private static string Compact(string text) => string.Concat(text.Normalize(System.Text.NormalizationForm.FormKC).Where(value => !char.IsWhiteSpace(value)));

    /// <summary>黄色标题“下沙”实机OCR会读成“下秒”；只校正这一完整地名，不模糊合并相近关卡。</summary>
    internal static string NormalizeStageText(string text)
    {
        var value = Compact(text);
        return value == "下秒" || value.StartsWith("下秒[", StringComparison.Ordinal) ? "下沙" + value[2..] : value;
    }
    /// <summary>右上角显示已领/可领数量；只读领奖按钮区域，不能把关卡用时或其他比值当成宝箱数。</summary>
    internal static TreasureProgress? ReadTreasureProgress(IReadOnlyList<ScriptText> text)
    {
        var value = string.Concat(text.Where(line => line.Confidence >= .8 && line.Bounds.X is >= 700 and < 850
            && line.Bounds.Y is >= 25 and < 90).OrderBy(line => line.Bounds.X).Select(line => Compact(line.Text)));
        var matches = Regex.Matches(value, @"(?<!\d)(\d{1,2})/(\d{1,2})(?!\d)");
        if (matches.Count != 1) return null;
        var claimed = int.Parse(matches[0].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var total = int.Parse(matches[0].Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        return claimed <= total ? new(claimed, total) : null;
    }
    internal static bool HasList(ScriptVisionFrame frame) => frame.Text.Any(line => line.Bounds.Y < 60 && Compact(line.Text) == "修罗模式");
    /// <summary>城镇地图顶部的独立入口，助理文字漏读时仍可确认修罗可从这里打开。</summary>
    internal static bool HasTownEntry(ScriptVisionFrame frame) => frame.Text.Any(line => line.Confidence >= .8
        && line.Bounds.X is >= 185 and <= 245 && line.Bounds.Y is >= 45 and <= 75 && Compact(line.Text) == "修罗地图");
    internal static bool HasDifficulty(ScriptVisionFrame frame) => frame.Text.Count(line => line.Bounds.X is >= 255 and <= 695
        && line.Bounds.Y is >= 145 and <= 425 && Regex.IsMatch(Compact(line.Text), "^修罗[一二三四五六七八九十]$")) >= 2;

    /// <summary>至少两个不同档位落在固定按钮位置即确认布局到位，不依赖标题或模式备注。</summary>
    internal static bool IsDifficultyLayoutReady(ScriptVisionFrame frame)
    {
        var aligned = new HashSet<int>();
        foreach (var line in frame.Text.Where(line => line.Confidence >= .75))
        {
            var text = Compact(line.Text);
            if (text.Length != 3 || !text.StartsWith("修罗", StringComparison.Ordinal)) continue;
            var level = "一二三四五六七八九十".IndexOf(text[2]) + 1;
            if (level == 0) continue;
            var point = DifficultyPoint(level);
            if (Math.Abs(line.Bounds.X + line.Bounds.Width / 2 - point.X) <= 20
                && Math.Abs(line.Bounds.Y + line.Bounds.Height / 2 - point.Y) <= 12) aligned.Add(level);
        }
        return aligned.Count >= 2;
    }
    internal static bool HasResult(ScriptVisionFrame frame) => frame.Text.Any(line => line.Bounds.X is >= 320 and <= 490
        && line.Bounds.Y is >= 425 and <= 490 && line.Confidence >= .8 && Compact(line.Text) is "返回修罗" or "返回修罗地图");

    /// <summary>自动跳到结算页时，须同时看到胜利、评分和返回按钮；失败结算也有返回按钮。</summary>
    internal static bool HasVictoryResult(ScriptVisionFrame frame) => HasResult(frame)
        && frame.Text.Any(line => line.Confidence >= .8 && line.Bounds.Y is >= 35 and < 100 && Compact(line.Text) == "胜利")
        && frame.Text.Any(line => line.Confidence >= .8 && line.Bounds.Y is >= 130 and < 240 && Compact(line.Text).StartsWith("综合评分", StringComparison.Ordinal));

    /// <summary>水晶提示会自行消失，只用于退关时等遮挡收起，不作为通关必需条件，也不点击确认。</summary>
    internal static bool HasCrystalReward(ScriptVisionFrame frame)
    {
        var dialog = string.Concat(frame.Text.Where(line => line.Confidence >= .8
            && line.Bounds.X is >= 255 and < 695 && line.Bounds.Y is >= 135 and < 355)
            .OrderBy(line => line.Bounds.Y).ThenBy(line => line.Bounds.X).Select(line => Compact(line.Text)));
        return Regex.IsMatch(dialog, @"获得(?:了|[：:])?修罗水晶");
    }
    /// <summary>只确认重生石复活提示及右侧取消按钮；不会点击左侧确定消耗道具。</summary>
    internal static bool HasRevive(ScriptVisionFrame frame)
        => frame.Text.Any(line => line.Confidence >= .8 && line.Bounds.X is >= 350 and <= 600 && line.Bounds.Y is >= 175 and <= 250
            && Compact(line.Text).Contains("重生石", StringComparison.Ordinal) && Compact(line.Text).Contains("复活主角", StringComparison.Ordinal))
        && frame.Text.Any(line => Compact(line.Text) == "取消" && line.Bounds.X is >= 480 and <= 570 && line.Bounds.Y is >= 290 and <= 340);
    internal static ScriptRect RecordRegion(Stage stage) => new(stage.X - 94, stage.Y - 17, 80, 34);

    internal static ScriptRect NameRegion(Stage stage) => new(stage.X - 340, stage.Y - 17, 85, 34);

    /// <summary>关卡类型色块可确认这一行存在，即使名称和周记录同时漏读也不会把真关卡当成空位。</summary>
    internal static bool HasStageBadge(ScriptPixels pixels, Stage slot)
    {
        var colored = 0;
        for (var y = slot.Y - 7; y <= slot.Y + 7; y += 2)
            for (var x = slot.X - 373; x <= slot.X - 349; x += 2)
            {
                var offset = (y * pixels.Width + x) * 3;
                var b = pixels.Bgr[offset]; var g = pixels.Bgr[offset + 1]; var r = pixels.Bgr[offset + 2];
                var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b));
                if (max >= 75 && max - min >= 30) colored++;
            }
        return colored >= 20;
    }

    /// <summary>关卡右侧有浅色三角，已打与未打底色不同；比较三行中心和两侧，不依赖红色底板。</summary>
    internal static bool HasStageEntry(ScriptPixels pixels, Stage slot)
    {
        int Light(int x, int y)
        {
            var at = (y * pixels.Width + x) * 3;
            return Math.Min(pixels.Bgr[at], Math.Min(pixels.Bgr[at + 1], pixels.Bgr[at + 2]));
        }

        var rows = 0;
        for (var dy = -1; dy <= 1; dy++)
        {
            var y = slot.Y + dy;
            var background = Math.Max(Light(slot.X - 8, y), Light(slot.X + 8, y));
            if (Light(slot.X - 1, y) >= background + 35 && Light(slot.X + 1, y) >= background + 35) rows++;
        }
        return rows == 3;
    }

    /// <summary>读取居中的关卡名；模式备注不参与身份核对，括号漏读不丢弃已识别的名称。</summary>
    internal static string? ReadDifficultyStageName(ScriptVisionFrame frame)
    {
        var names = frame.Text.Where(line => line.Confidence >= .75 && line.Bounds.X is >= 350 and <= 540
            && line.Bounds.Y is >= 115 and <= 130)
            .Select(line => NormalizeStageText(line.Text).Split('[', 2)[0])
            .Select(name => Regex.Match(name, @"^(?<name>[\p{IsCJKUnifiedIdeographs}]{2,8})$"))
            .Where(match => match.Success).Select(match => match.Groups["name"].Value).Distinct().ToArray();
        return names.Length == 1 ? names[0] : null;
    }

    /// <summary>从本轮列表截图读取入口对应名称；资源只固定位置，不假定名称永久不变。</summary>
    internal static string? ReadStageName(IReadOnlyList<ScriptText> text, Stage stage)
    {
        var region = NameRegion(stage);
        var names = text.Where(line => line.Confidence >= .75 && line.Bounds.X >= region.X
            && line.Bounds.X < region.X + region.Width && line.Bounds.Y >= region.Y && line.Bounds.Y < region.Y + region.Height)
            .Select(line => NormalizeStageText(line.Text)).Where(name => Regex.IsMatch(name, @"^[\p{IsCJKUnifiedIdeographs}]{2,8}$")).Distinct().ToArray();
        return names.Length == 1 ? names[0] : null;
    }

    /// <summary>已校准档位可由同帧图案独立确认，未采集档位依赖文字与用时；未完成的0或“口”仍须时钟佐证。</summary>
    internal static WeeklyRecord? ReadRecord(IReadOnlyList<ScriptText> text, Stage stage, ScriptPixels? pixels = null, RecordIcons? icons = null)
    {
        var region = RecordRegion(stage);
        var value = string.Concat(text.Where(line => line.Bounds.X >= region.X && line.Bounds.X < region.X + region.Width
            && line.Bounds.Y >= region.Y && line.Bounds.Y < region.Y + region.Height && line.Confidence >= .75)
            .OrderBy(line => line.Bounds.X).Select(line => Compact(line.Text)));
        if (value.Contains("未通关", StringComparison.Ordinal) || value.Contains("未挑战", StringComparison.Ordinal)) return new(0, 0);
        if (value is "0" or "口" && pixels is not null && MatchesRecordIcon(pixels, stage, (icons ??= LoadRecordIcons()).Clock)) return new(0, 0);
        var match = Regex.Match(value, @"^(?:(?<level>[一二三四五六七八九1-9]))?(?<minutes>\d{2})[:：](?<seconds>[0-5]\d)$");
        // 细字可能整行漏读，难度可由校准图案确认；若两个档位同时匹配则不以图案推断。
        var iconLevels = pixels is null ? [] : (icons ??= LoadRecordIcons()).Completed
            .Where(item => MatchesRecordIcon(pixels, stage, item.Value, item.Key == 8 ? 12 : 8)).Select(item => item.Key).ToArray();
        if (iconLevels.Length == 1)
        {
            int? observedSeconds = match.Success
                ? int.Parse(match.Groups["minutes"].Value, System.Globalization.CultureInfo.InvariantCulture) * 60
                    + int.Parse(match.Groups["seconds"].Value, System.Globalization.CultureInfo.InvariantCulture)
                : null;
            return new(iconLevels[0], observedSeconds > 0 ? observedSeconds : null);
        }
        if (!match.Success) return null;
        var seconds = int.Parse(match.Groups["minutes"].Value, System.Globalization.CultureInfo.InvariantCulture) * 60
            + int.Parse(match.Groups["seconds"].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (seconds == 0) return new(0, 0);
        var level = match.Groups["level"].Value;
        if (level.Length != 1) return null;
        var difficulty = "一二三四五六七八九".IndexOf(level[0]) + 1;
        return new(difficulty == 0 ? level[0] - '0' : difficulty, seconds);
    }

    internal static bool HasResources => File.Exists(ResourcePath)
        && File.Exists(IconPath("weekly-clock.png")) && CompletedIconFiles.All(item => File.Exists(IconPath("weekly-" + item.File + ".png")));
    private static string IconPath(string name) => Path.Combine(Path.GetDirectoryName(ResourcePath)!, name);

    /// <summary>每次运行冻结已采集的周记录图案；它们只用于列表，不加入战场掉落识别。</summary>
    internal static RecordIcons LoadRecordIcons() => new(ReadIcon("weekly-clock.png"),
        CompletedIconFiles.ToDictionary(item => item.Level, item => ReadIcon("weekly-" + item.File + ".png")));
    private static ScriptPixels ReadIcon(string name)
    {
        using var image = new Bitmap(IconPath(name));
        var bytes = new byte[image.Width * image.Height * 3];
        for (var y = 0; y < image.Height; y++) for (var x = 0; x < image.Width; x++)
        {
            var color = image.GetPixel(x, y); var at = (y * image.Width + x) * 3;
            bytes[at] = color.B; bytes[at + 1] = color.G; bytes[at + 2] = color.R;
        }
        return new(image.Width, image.Height, bytes);
    }

    /// <summary>在固定列表位置附近对照图案，容许1像素绘制偏移；各档位同为青色，须核验形状。</summary>
    private static bool MatchesRecordIcon(ScriptPixels pixels, Stage stage, ScriptPixels icon, int channelTolerance = 8)
    {
        for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
        {
            var error = 0;
            for (var y = 0; y < icon.Height; y++) for (var x = 0; x < icon.Width; x++)
            {
                var at = ((stage.Y - 9 + dy + y) * pixels.Width + stage.X - 84 + dx + x) * 3;
                var reference = (y * icon.Width + x) * 3;
                for (var channel = 0; channel < 3; channel++) error += Math.Abs(pixels.Bgr[at + channel] - icon.Bgr[reference + channel]);
            }
            // 偏移八档通道差约10.5，采用12；其余图案保持8，区分相近的六、九档（差约13.2）。
            if (error <= icon.Width * icon.Height * 3 * channelTolerance) return true;
        }
        return false;
    }
    internal static (int X, int Y) DifficultyPoint(int level) => (level % 2 == 1 ? 370 : 584, 182 + (level - 1) / 2 * 55);

    /// <summary>按钮文字可能被悬停说明遮挡；确认难度页后，在文字外采样金色本体区分可选与灰色禁用。</summary>
    internal static bool IsDifficultyEnabled(ScriptPixels pixels, int level)
    {
        var point = DifficultyPoint(level); var gold = 0;
        foreach (var x in new[] { point.X - 70, point.X + 70 })
            foreach (var y in new[] { point.Y - 14, point.Y + 14 })
            {
                var offset = (y * pixels.Width + x) * 3;
                var b = pixels.Bgr[offset]; var g = pixels.Bgr[offset + 1]; var r = pixels.Bgr[offset + 2];
                if (r > 110 && g > 45 && r - g > 25 && g - b > 30) gold++;
            }
        return gold >= 3;
    }
}
