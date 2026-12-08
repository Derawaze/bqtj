using System.Diagnostics;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    /// <summary>每次领取后先确认弹窗收起，再以列表计数决定是否继续领取或保存。</summary>
    private static async Task<int> ClaimShuraTreasuresAsync(Context context)
    {
        await EnsureShuraListAsync(context).ConfigureAwait(false);
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
        int? initialClaimed = null; int? sentAtCount = null;
        TimeSpan? clearSince = null;
        var lastConfirm = TimeSpan.FromSeconds(-1);
        context.Stage("全部修罗关卡已处理，领取右上角修罗宝箱", "修罗领取宝箱");
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(120))
        {
            var header = await context.ReadAsync(ShuraSceneVision.TreasureHeader).ConfigureAwait(false);
            var dialog = await context.ReadAsync(new(280, 120, 390, 315), header.SnapshotId).ConfigureAwait(false);
            var now = elapsed.Elapsed - (context.PausedDuration - pause);
            var reward = dialog.Text.Any(line => Compact(line.Text).Contains("罗宝箱", StringComparison.Ordinal)
                && (line.Text.Contains("获得", StringComparison.Ordinal) || line.Text.Contains("领取", StringComparison.Ordinal)));
            var buttons = dialog.Text.Where(line => line.Confidence >= .75
                && line.Bounds.X is >= 395 and <= 530 && line.Bounds.Y is >= 250 and <= 405
                && Compact(line.Text) == "确定").ToArray();
            var canConfirm = (reward || sentAtCount is not null) && buttons.Length == 1
                && !dialog.Text.Any(line => Compact(line.Text) == "取消") && !ShuraSceneVision.HasRevive(dialog);
            if (reward || buttons.Length > 0 || HasPendingDialog(dialog))
            {
                clearSince = null;
                if (canConfirm && now - lastConfirm >= TimeSpan.FromSeconds(1))
                {
                    // 已点击本轮领取时，居中的单个确定按钮足以补上标题漏读。以弹窗消失确认点击生效。
                    var confirm = buttons[0].Bounds;
                    context.Stage("确认修罗宝箱奖励", "修罗宝箱确认");
                    try { await context.ClickAsync(confirm.X + confirm.Width / 2, confirm.Y + confirm.Height / 2).ConfigureAwait(false); lastConfirm = now; }
                    catch (ReobserveException) { continue; }
                }
            }
            else if (ShuraSceneVision.HasList(header))
            {
                clearSince ??= now;
                var progress = ShuraSceneVision.ReadTreasureProgress(header.Text);
                if (progress is null)
                {
                    var digits = await context.ReadAsync(new(730, 30, 115, 50), header.SnapshotId, ScriptTextStyle.QuotaCounter).ConfigureAwait(false);
                    progress = ShuraSceneVision.ReadTreasureProgress(digits.Text);
                }
                if (progress is not null && (sentAtCount is null || now - clearSince >= TimeSpan.FromMilliseconds(600)))
                {
                    initialClaimed ??= progress.Claimed;
                    if (progress.Claimed == progress.Total)
                    {
                        context.Stage($"修罗宝箱已领完：{progress.Claimed}/{progress.Total}", "修罗宝箱完成");
                        return progress.Claimed - initialClaimed.Value;
                    }
                    if (sentAtCount != progress.Claimed)
                    {
                        context.Stage($"领取修罗宝箱：已领{progress.Claimed}/{progress.Total}", "修罗领取宝箱");
                        try
                        {
                            await context.ClickAsync(ShuraSceneVision.TreasureButton.X, ShuraSceneVision.TreasureButton.Y).ConfigureAwait(false);
                            sentAtCount = progress.Claimed;
                            clearSince = null;
                            lastConfirm = TimeSpan.FromSeconds(-1);
                        }
                        catch (ReobserveException) { continue; }
                    }
                }
            }
            else clearSince = null;
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new InvalidOperationException("修罗宝箱计数或领取结果未确认，窗口保留，尚未执行收尾保存。");
    }

    /// <summary>修罗明确要求领奖后手动保存；等待真实成功提示及其收起，再交回无系统弹层的城镇。</summary>
    private static async Task SaveShuraProgressAsync(Context context)
    {
        await DismissShuraPanelsAsync(context, waitForTown: true).ConfigureAwait(false);
        await OpenSystemAsync(context).ConfigureAwait(false);
        context.Stage("修罗宝箱处理完成，系统－保存存档", "修罗保存存档");
        await context.ClickTextAsync(SystemMenuRegion, text => text == "保存存档").ConfigureAwait(false);
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration; var saved = false;
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(30))
        {
            var frame = await context.ReadAsync(new(250, 130, 450, 250)).ConfigureAwait(false);
            if (frame.Text.Any(line => Compact(line.Text).Trim('!', '！') == "存档成功")) saved = true;
            else if (saved)
            {
                await DismissSystemAsync(context).ConfigureAwait(false);
                return;
            }
            if (frame.Text.Any(line => line.Text.Contains("存档失败", StringComparison.Ordinal) || line.Text.Contains("保存失败", StringComparison.Ordinal)))
                throw new InvalidOperationException("修罗收尾保存失败，窗口保留，请检查游戏提示。");
            await Task.Delay(150, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException("修罗宝箱已处理，但未确认存档成功，窗口保留。");
    }
}
