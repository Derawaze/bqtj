using System.Diagnostics;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>识别固定位置的首领血条；只核对边框、色带和明暗层次，兼容不同血量配色。</summary>
internal static class BossHealthVision
{
    internal static bool IsVisible(ScriptPixels image)
    {
        if (image.Width != 950 || image.Height != 600) return false;

        // 边框跨过整个血条，哪怕濒死也保留；数字覆盖在中间，不参与取样。
        var border = 0;
        for (var x = 314; x < 640; x += 4)
            if (IsDark(image, x, 26) && IsDark(image, x, 44)) border++;
        if (border < 72 || !IsDark(image, 640, 28) || !IsDark(image, 640, 43)) return false;

        // 检查从左端开始的填充，濒死时也可能只剩两列。填充上下层是同一色相的不同亮度。
        var consecutive = 0;
        for (var x = 313; x <= 320; x++)
        {
            var upper = (28 * image.Width + x) * 3;
            var body = image.Bgr.AsSpan(upper, 3);
            var max = Math.Max(body[0], Math.Max(body[1], body[2]));
            var min = Math.Min(body[0], Math.Min(body[1], body[2]));
            var column = max >= 65 && max - min >= 45
                && HasShade(image, x, 27, body, 75)
                && HasShade(image, x, 29, body, 100)
                && HasShade(image, x, 42, body, 80)
                && HasShade(image, x, 43, body, 80);
            consecutive = column ? consecutive + 1 : 0;
            if (consecutive >= 2) return true;
        }
        return false;
    }

    private static bool IsDark(ScriptPixels image, int x, int y)
    {
        var at = (y * image.Width + x) * 3;
        return image.Bgr[at] <= 55 && image.Bgr[at + 1] <= 55 && image.Bgr[at + 2] <= 55;
    }

    private static bool HasShade(ScriptPixels image, int x, int y, ReadOnlySpan<byte> color, int percent)
    {
        var at = (y * image.Width + x) * 3;
        for (var channel = 0; channel < 3; channel++)
            if (Math.Abs(image.Bgr[at + channel] - color[channel] * percent / 100) > 9) return false;
        return true;
    }
}

/// <summary>单轮战斗的通关补判。见过血条后，在连续有效战场帧中观察其消失的现实时间。</summary>
internal sealed class BossHealthCompletion(TimeSpan? requiredAbsence = null)
{
    private static readonly TimeSpan MaxObservationGap = TimeSpan.FromSeconds(3);
    private readonly TimeSpan _requiredAbsence = requiredAbsence ?? TimeSpan.FromSeconds(8);
    private bool _seenBoss;
    private long _lastSnapshot;
    private long? _lastCapture;
    private long? _missingSince;
    private (long Revision, TimeSpan Waited) _continuity;

    public void Interrupt()
    {
        _lastCapture = null;
        _missingSince = null;
    }

    /// <summary>暂停、遮挡或采样中断都重新计时；明确尚有后续波次时，等待下一个血条或通关信号。</summary>
    public bool Observe(ScriptVisionFrame frame, bool bossVisible, bool battleVisible, bool unfinishedWaves,
        (long Revision, TimeSpan Waited) continuity)
    {
        if (_continuity != continuity) Interrupt();
        _continuity = continuity;
        if (!battleVisible) { Interrupt(); return false; }
        if (frame.SnapshotId == _lastSnapshot) return false;
        _lastSnapshot = frame.SnapshotId;

        var now = frame.CapturedAt;
        if (_lastCapture is { } previous && (now <= previous || Stopwatch.GetElapsedTime(previous, now) > MaxObservationGap))
            Interrupt();
        _lastCapture = now;
        if (bossVisible)
        {
            _seenBoss = true;
            _missingSince = null;
            return false;
        }
        if (unfinishedWaves) { _missingSince = null; return false; }
        if (!_seenBoss) return false;
        _missingSince ??= now;
        return Stopwatch.GetElapsedTime(_missingSince.Value, now) >= _requiredAbsence;
    }
}
