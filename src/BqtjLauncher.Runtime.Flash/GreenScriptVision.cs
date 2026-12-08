using BqtjLauncher.Domain;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>同一帧官方脚本标题的完成证据；不表示服务端保存已持久化。</summary>
internal sealed record OfficialCompletionVisualEvidence(Rectangle Header, Rectangle GreenMarker);

/// <summary>检查完整N/N标题左侧的绿色状态标记，不要求勾形，也不依赖列表末行仍在视口。</summary>
internal static class GreenScriptVision
{
    // 保留抗锯齿绿色，排除白字、黄色数值和暗绿色背景。
    private static bool IsGreen(Color pixel) => pixel.G >= 70 && pixel.G - pixel.R >= 40 && pixel.G - pixel.B >= 35;

    /// <summary>标题OCR和像素必须属于同一帧；OCR装饰字符本身不是完成证据。</summary>
    public static OfficialCompletionVisualEvidence? FindCompletedHeader(Bitmap frame, IReadOnlyList<OcrLine> lines, string? scriptName = null)
        => FindCompletedHeader(frame, lines, out _, scriptName);

    /// <summary>只检查标题左侧状态区域的绿色，供执行器与只读现场回放共同使用。</summary>
    public static OfficialCompletionVisualEvidence? FindCompletedHeader(Bitmap frame, IReadOnlyList<OcrLine> lines, out string diagnostic, string? scriptName = null)
    {
        var candidates = lines.Where(line => DailyScriptProgressParser.Parse([line.Text], scriptName) is { } progress
            && progress.Completed == progress.Total).ToArray();
        diagnostic = $"全完成标题候选{candidates.Length}个";
        if (candidates.Length != 1) return null;
        var box = candidates[0].Bounds;
        if (box.Height < 4 || !new Rectangle(Point.Empty, frame.Size).Contains(box)) return null;
        // OCR框可能包含状态标记，也可能从正文开始；只检查本行左侧，其他步骤的绿色不能替代。
        var search = Rectangle.Intersect(Rectangle.FromLTRB(box.Left - box.Height * 2, box.Top - 2,
            box.Left + box.Height, box.Bottom + 2), new Rectangle(Point.Empty, frame.Size));
        var green = new List<Point>();
        for (var y = search.Top; y < search.Bottom; y++)
            for (var x = search.Left; x < search.Right; x++)
                if (IsGreen(frame.GetPixel(x, y))) green.Add(new(x, y));
        diagnostic += $"；标题框{box}；状态区绿色{green.Count}像素";
        // 少量孤立噪点不作为标记，不再限制笔画、形状或连通块数量。
        return green.Count >= 5 ? new(box, Rectangle.FromLTRB(green.Min(point => point.X), green.Min(point => point.Y),
            green.Max(point => point.X) + 1, green.Max(point => point.Y) + 1)) : null;
    }
}
