using System.Text.RegularExpressions;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>刷关共用的游戏HUD计时规则；只读取小地图上方的计时，不另建真实时间或倍率换算。</summary>
internal static class BattleTimeLimit
{
    internal static readonly TimeSpan Maximum = TimeSpan.FromMinutes(30);
    // 保留完整波次，不能从840开始截去斜杠再把末位波数拼入分钟。
    internal static readonly ScriptRect ClockRegion = new(SkyTopSceneVision.BattleHud.X, SkyTopSceneVision.BattleHud.Y, 125, 30);
    internal static bool IsExpired(IReadOnlyList<ScriptText> text) => ReadSeconds(text) > Maximum.TotalSeconds;

    /// <summary>BOSS战可能只有计时而没有波数；同时兼容普通关卡的波数和计时连写，缺字时返回未知。</summary>
    internal static int? ReadSeconds(IReadOnlyList<ScriptText> text)
    {
        var hud = text.Where(line => line.Confidence >= .8 && line.Bounds.X is >= 800 and < 925
            && line.Bounds.Y is >= 0 and < 30).OrderBy(line => line.Bounds.X).ToArray();
        var value = string.Join(" ", hud.Select(line => line.Text));
        // 明确分隔的波次可带三位分钟；单独计时必须匹配整段，不能从“1 100:05”里捞出100分钟。
        var match = Regex.Match(value, @"^\s*(?:\d{1,2}\s*/\s*\d{1,2}\s+)?(\d{2,3})\s*[:：]\s*([0-5]\d)\s*$");
        if (match.Success) return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 60
            + int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        return SkyTopSceneVision.ReadRound(hud)?.Seconds;
    }
}
