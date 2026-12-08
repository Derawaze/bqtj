using System.Diagnostics;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    /// <summary>在切换场景或画面被挡住时收起已识别的面板。需要回城时才处理结算和修罗列表。</summary>
    private static async Task<bool> RecoverUnexpectedPanelAsync(Context context, ScriptVisionFrame frame, bool returnToTown = false)
    {
        if (HasPendingDialog(frame)) return false;
        if (ShuraSceneVision.HasResult(frame) || HasOrdinaryResult(frame))
        {
            if (!returnToTown) return false;
            if (ShuraSceneVision.HasResult(frame)) await DismissShuraPanelsAsync(context).ConfigureAwait(false);
            else await CloseOrdinaryResultAsync(context).ConfigureAwait(false);
            return true;
        }
        if (HasSystemMenu(frame) || HasSettingsPanel(frame))
        {
            await DismissSystemAsync(context).ConfigureAwait(false);
            return true;
        }
        if (HasOfficialSidebar(frame))
        {
            await CollapseOfficialSidebarAsync(context).ConfigureAwait(false);
            return true;
        }
        if (HasInventoryPanel(frame))
        {
            await CloseObservedPanelAsync(context, BagRegion, HasInventoryPanel, (880, 32), "背包").ConfigureAwait(false);
            return true;
        }
        if (!returnToTown || !ShuraSceneVision.HasList(frame) && !ShuraSceneVision.HasDifficulty(frame)) return false;
        await DismissShuraPanelsAsync(context).ConfigureAwait(false);
        return true;
    }

    /// <summary>复用被挡住的战场快照，补读面板文字后再决定是否关闭。</summary>
    private static async Task<bool> RecoverBattlePanelAsync(Context context, long snapshot)
    {
        var frame = await context.ReadAsync(ShuraSceneVision.Full, snapshot).ConfigureAwait(false);
        return await RecoverUnexpectedPanelAsync(context, frame).ConfigureAwait(false);
    }

    /// <summary>血条消失达到时限后，再从同帧排除挡住HUD的面板、失败结算及复活提示。</summary>
    private static async Task<bool> CanConfirmBossClearAsync(Context context, long snapshot)
    {
        var continuity = context.ObservationContinuity;
        var frame = await ReadScenePanelsAsync(context, snapshot).ConfigureAwait(false);
        return continuity == context.ObservationContinuity && !HasPendingDialog(frame)
            && !HasSettingsPanel(frame) && !HasSystemMenu(frame) && !HasInventoryPanel(frame) && !HasOfficialSidebar(frame)
            && !ShuraSceneVision.HasResult(frame) && !HasOrdinaryResult(frame)
            && !ShuraSceneVision.HasList(frame) && !ShuraSceneVision.HasDifficulty(frame);
    }

    private static bool HasPendingDialog(ScriptVisionFrame frame) => ShuraSceneVision.HasRevive(frame)
        || frame.Text.Any(line => line.Confidence >= .8 && line.Bounds.X is >= 350 and <= 580
            && line.Bounds.Y is >= 285 and <= 350 && Compact(line.Text) is "确定" or "取消");

    private static bool HasInventoryPanel(ScriptVisionFrame frame)
        => frame.Text.Any(line => line.Confidence >= .8 && line.Bounds.X is >= 680 and < 780
            && line.Bounds.Y is >= 15 and < 50 && Compact(line.Text) == "背包")
        && frame.Text.Where(line => line.Confidence >= .75 && line.Bounds.X is >= 540 and < 890
            && line.Bounds.Y is >= 50 and < 90).Select(line => Compact(line.Text))
            .Distinct().Count(text => text is "武器" or "装备" or "基因体") >= 2;

    private static bool HasOrdinaryResult(ScriptVisionFrame frame)
        => frame.Text.Any(line => (Compact(line.Text) is "胜利" or "失败")
            && line.Bounds.X is >= 410 and <= 540 && line.Bounds.Y is >= 45 and <= 90)
        && frame.Text.Any(line => Compact(line.Text).StartsWith("综合评分", StringComparison.Ordinal)
            && line.Bounds.X is >= 380 and <= 560 && line.Bounds.Y is >= 150 and <= 210);

    /// <summary>普通评价页共用右上角关闭动作，关闭后由调用方重新识别底层场景。</summary>
    private static Task CloseOrdinaryResultAsync(Context context)
        => CloseObservedPanelAsync(context, new(380, 35, 200, 205), HasOrdinaryResult, (691, 60), "关卡评价");

    private static Task CloseObservedPanelAsync(Context context, ScriptRect region,
        Func<ScriptVisionFrame, bool> isOpen, (int X, int Y) close, string name)
        => CloseObservedPanelAsync(context, async () =>
        {
            var frame = await context.ReadAsync(region).ConfigureAwait(false);
            return (isOpen(frame), HasPendingDialog(frame));
        }, close, name);

    /// <summary>只认固定深色标题条上的向右箭头，侧栏标题或进度数字漏读也能确认展开。</summary>
    internal static bool HasBattleSidebar(ScriptPixels pixels)
    {
        return Dark(776, 167) && Dark(920, 167) && Dark(920, 188) && Dark(944, 178)
            && Gray(934, 172) && Gray(937, 176) && Gray(940, 178) && Gray(937, 181) && Gray(933, 184);

        bool Dark(int x, int y)
        {
            var at = (y * pixels.Width + x) * 3;
            return pixels.Bgr[at] <= 28 && pixels.Bgr[at + 1] <= 14 && pixels.Bgr[at + 2] <= 14;
        }

        bool Gray(int x, int y)
        {
            var at = (y * pixels.Width + x) * 3;
            var blue = pixels.Bgr[at]; var green = pixels.Bgr[at + 1]; var red = pixels.Bgr[at + 2];
            return green is >= 56 and <= 210 && Math.Abs(green - blue) <= 12 && Math.Abs(green - red) <= 12;
        }
    }

    /// <summary>战后用当前截图检查侧栏。若展开，只在后续截图确认仍展开时重试收起。</summary>
    private static async Task<bool> RecoverBattleSidebarAsync(Context context, ScriptPixels pixels)
    {
        if (!HasBattleSidebar(pixels)) return false;
        await CloseObservedPanelAsync(context, async () =>
        {
            var scene = await context.CaptureAsync().ConfigureAwait(false);
            return (HasBattleSidebar(scene.Pixels), SkyTopSceneVision.HasBlockingPanel(scene.Pixels));
        }, (937, 178), "官方脚本侧栏").ConfigureAwait(false);
        return true;
    }

    /// <summary>每次重试前重读面板，发送成功后等待画面变化，避免延迟时反复点开已关闭的面板。</summary>
    private static async Task CloseObservedPanelAsync(Context context, Func<Task<(bool Open, bool Blocked)>> observe,
        (int X, int Y) close, string name)
    {
        var elapsed = Stopwatch.StartNew(); var pause = context.PausedDuration;
        var lastClick = TimeSpan.FromSeconds(-1);
        while (elapsed.Elapsed - (context.PausedDuration - pause) < TimeSpan.FromSeconds(10))
        {
            var (open, blocked) = await observe().ConfigureAwait(false);
            if (!open) return;
            var now = elapsed.Elapsed - (context.PausedDuration - pause);
            if (!blocked && now - lastClick >= TimeSpan.FromSeconds(1))
            {
                context.Stage("收起" + name);
                try
                {
                    await context.ClickAsync(close.X, close.Y).ConfigureAwait(false);
                    lastClick = elapsed.Elapsed - (context.PausedDuration - pause);
                }
                catch (ReobserveException) { continue; }
            }
            await Task.Delay(250, context.Token).ConfigureAwait(false);
        }
        throw new TimeoutException($"{name}未收起，窗口保留。");
    }
}
