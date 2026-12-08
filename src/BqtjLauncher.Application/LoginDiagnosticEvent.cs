using System.Globalization;

namespace BqtjLauncher.Application;

/// <summary>登录观察的固定协议。只接收状态、来源和数值，不接收网页文本或 URL。</summary>
public sealed record LoginDiagnosticEvent(uint Generation, string State, string Role, byte Evidence, int Code)
{
    public const string LogLabel = "登录观察";

    public static bool TryParse(string line, out LoginDiagnosticEvent? result)
    {
        result = null;
        var parts = line.Split(' ');
        if (parts.Length != 6 || parts[0] != "login-state"
            || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
            || generation == 0
            || parts[2] is not ("observing" or "frame-created" or "frame-loaded" or "fields-ready"
                or "captcha-required" or "submitted" or "authenticated" or "timeout" or "navigation-error"
                or "platform-retry" or "document-mode")
            || parts[3] is not ("game" or "login" or "other")
            || !byte.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var evidence)
            || evidence > 127
            || !int.TryParse(parts[5], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)) return false;
        result = new(generation, parts[2], parts[3], evidence, code);
        return true;
    }

    /// <summary>重新格式化已校验字段，不让原始管道文本直接进入日志。</summary>
    public string ToLogMessage(int processId) => FormattableString.Invariant(
        $"{LogLabel} pid={processId} login-state {Generation} {State} {Role} {Evidence} {Code}");
}
