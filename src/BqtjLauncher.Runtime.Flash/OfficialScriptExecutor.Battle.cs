using System.Text.RegularExpressions;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    /// <summary>材料限额共用的悬停读取；新组件使用窗口内坐标，每次采样结束即清理，不占用系统鼠标。</summary>
    private static async Task<DailyMaterialQuota?> ReadHoveredMaterialQuotaAsync(Context context, IScriptVision vision,
        int x, int y, ScriptRect region)
        => await ReadHoveredQuotaAsync(context, vision, x, y, region,
            frame => ReadBattleQuotaAsync(context, vision, frame)).ConfigureAwait(false);

    /// <summary>不同关卡共用悬停租约、同帧读取和清理，仅替换材料解释规则。</summary>
    private static async Task<T> ReadHoveredQuotaAsync<T>(Context context, IScriptVision vision,
        int x, int y, ScriptRect region, Func<ScriptVisionFrame, Task<T>> read)
    {
        try
        {
            await context.CaptureAsync().ConfigureAwait(false);
            await context.HoverAsync(x, y, requireBackground: vision.SupportsBackgroundHover).ConfigureAwait(false);
            await Task.Delay(80, context.Token).ConfigureAwait(false);
            var frame = await context.ReadAsync(region).ConfigureAwait(false);
            return await read(frame).ConfigureAwait(false);
        }
        finally
        {
            // 同帧数字补读完成后再归还坐标；停止或输入回执不确定时也要释放本窗口的租约。
            if (vision.SupportsBackgroundHover && context.Target is not null)
            {
                try { await vision.ClearBackgroundHoverAsync(context.Target, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception error) when (error is InvalidOperationException or System.IO.IOException)
                { context.Trace("material-quota-clear", result: error.GetType().Name); }
            }
        }
    }

    /// <summary>绿岛计入实际拾取量；小数字漏识别时从原截图补读，不能借用其他材料计数。</summary>
    private static async Task<MaterialQuota?> ReadPickupQuotaAsync(Context context, IScriptVision vision, ScriptVisionFrame frame,
        int? difficultyLimit = null)
    {
        const string material = "稀零箱";
        var pixels = await vision.PixelsAsync(context.Target!, new(0, 0, 950, 600), frame.SnapshotId, context.Token).ConfigureAwait(false);
        var text = frame.Text.ToList();
        var quota = SkyTopSceneVision.ReadPickupQuota(pixels, text, material);
        if (quota is not null) return ValidateCangMuQuota(quota, difficultyLimit);
        foreach (var label in text.Where(line => line.Text.Contains(material, StringComparison.Ordinal)
            && !Regex.IsMatch(line.Text, @"\d+\s*/\s*\d+")).ToArray())
        {
            var box = label.Bounds;
            var region = new ScriptRect(Math.Max(0, box.X + box.Width - 8), Math.Max(0, box.Y - 3), 110,
                Math.Min(box.Height + 6, 600 - Math.Max(0, box.Y - 3)));
            var numbers = await context.ReadAsync(region, frame.SnapshotId, ScriptTextStyle.QuotaCounter).ConfigureAwait(false);
            text.AddRange(numbers.Text);
        }
        quota = SkyTopSceneVision.ReadPickupQuota(pixels, text, material);
        return ValidateCangMuQuota(quota, difficultyLimit);
    }

    /// <summary>地图可显示不同档位的上限，战斗内则核对当前难度的分母。</summary>
    internal static MaterialQuota? ValidateCangMuQuota(MaterialQuota? quota, int? difficultyLimit)
        => quota is { Limit: >= 2 and <= 10 } && (difficultyLimit is null || quota.Limit == difficultyLimit) ? quota : null;

    internal static bool IsCangMuMapQuotaFull(MaterialQuota quota, int? difficultyLimit)
        => quota.IsFull && quota.Limit >= difficultyLimit;

    /// <summary>刷关共用的同帧限额读取；白色名称和蓝/绿色小数字分开识字，颜色判断仍取原图。</summary>
    private static async Task<DailyMaterialQuota?> ReadBattleQuotaAsync(Context context, IScriptVision vision, ScriptVisionFrame frame)
    {
        var pixels = await vision.PixelsAsync(context.Target!, new(0, 0, 950, 600), frame.SnapshotId, context.Token).ConfigureAwait(false);
        var text = frame.Text.ToList();
        var quota = SkyTopSceneVision.ReadQuota(pixels, text);
        if (quota is not null) return quota;
        var labels = frame.Text.Where(line => line.Text.Contains("冷冻宝石", StringComparison.Ordinal)
            || line.Text.Contains("冥王图鉴", StringComparison.Ordinal)).ToArray();
        context.Trace("quota-tooltip", result: labels.Length == 0 ? "labels-missing" : "labels-present", textCount: labels.Length);
        foreach (var label in labels.Where(line => !Regex.IsMatch(line.Text, @"\d+\s*/\s*\d+")))
        {
            var box = label.Bounds;
            var region = new ScriptRect(Math.Max(0, box.X + box.Width - 8), Math.Max(0, box.Y - 3), 110,
                Math.Min(box.Height + 6, 600 - Math.Max(0, box.Y - 3)));
            var numbers = await context.ReadAsync(region, frame.SnapshotId, ScriptTextStyle.QuotaCounter).ConfigureAwait(false);
            var counters = numbers.Text.Where(line => Regex.IsMatch(line.Text, @"^[\s({（\[]*\d+\s*/\s*\d+[\s)}）\]]*$")).ToArray();
            text.AddRange(counters);
            context.Trace("quota-counter-read", region, result: counters.Length == 0 ? "unavailable" : "read", textCount: counters.Length);
        }
        return SkyTopSceneVision.ReadQuota(pixels, text);
    }
}
