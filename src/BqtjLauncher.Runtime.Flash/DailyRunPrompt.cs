using System.Text;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>确认具名日常脚本的运行提示；不靠易被OCR漏掉的句尾标点判定。</summary>
internal static class DailyRunPrompt
{
    private static readonly (char Open, char Close)[] NameQuotes = [('《', '》'), ('〈', '〉'), ('“', '”'), ('「', '」'), ('『', '』'), ('"', '"')];

    /// <summary>合并同一行相邻的白色提示与绿色名称；不同文字行不能拼成一次运行确认。</summary>
    public static ScriptText? FindExpected(IReadOnlyList<ScriptText> lines, string scriptName)
    {
        var matches = new List<ScriptText>();
        foreach (var prefix in lines.Where(line => Compact(line.Text).StartsWith("是否开始运行", StringComparison.Ordinal)))
        {
            var row = new List<ScriptText> { prefix };
            var right = prefix.Bounds.X + prefix.Bounds.Width;
            foreach (var fragment in lines.Where(line => line != prefix && line.Bounds.X >= prefix.Bounds.X)
                .OrderBy(line => line.Bounds.X))
            {
                // OCR文字框略有重叠很常见；按中心线及字号限制拼接，避开下方警告和其他按钮。
                var height = Math.Max(prefix.Bounds.Height, fragment.Bounds.Height);
                if (Math.Abs(prefix.Bounds.Y + prefix.Bounds.Height / 2 - fragment.Bounds.Y - fragment.Bounds.Height / 2) > height / 2)
                    continue;
                if (fragment.Bounds.X - right > height * 2) break;
                row.Add(fragment);
                right = Math.Max(right, fragment.Bounds.X + fragment.Bounds.Width);
            }
            if (!IsExpected(string.Concat(row.Select(line => line.Text)), scriptName)) continue;
            var top = row.Min(line => line.Bounds.Y);
            matches.Add(new(string.Concat(row.Select(line => line.Text)),
                new(prefix.Bounds.X, top, right - prefix.Bounds.X, row.Max(line => line.Bounds.Y + line.Bounds.Height) - top),
                row.Min(line => line.Confidence)));
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    public static bool IsExpected(string text, string scriptName = "日常操作复制")
    {
        text = Compact(text);
        const string prefix = "是否开始运行";
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var name = text[prefix.Length..].TrimStart(':').TrimEnd('?', '!', '.', '。');
        foreach (var (open, close) in NameQuotes)
            if (name.Length >= 2 && name[0] == open && name[^1] == close)
            {
                name = name[1..^1];
                break;
            }
        // 脚本名必须完整相等，避免将带相同前缀的其他脚本误判为当前日常。
        return name == Compact(scriptName);
    }

    private static string Compact(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));
}
