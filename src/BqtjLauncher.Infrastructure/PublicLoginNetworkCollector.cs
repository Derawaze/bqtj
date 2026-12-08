using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BqtjLauncher.Application;

namespace BqtjLauncher.Infrastructure;

/// <summary>运行随包的匿名网络检查器，限时收集并重建白名单报告，不保存子进程输出或响应正文。</summary>
internal sealed class PublicLoginNetworkCollector
{
    internal static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(45);
    private readonly string? _toolPath;
    private readonly TimeSpan _timeout;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly Dictionary<string, (string Host, string Path)> Resources = new()
    {
        ["official-page"] = ("www.4399.com", "/flash/130396.htm"),
        ["script-loader"] = ("www.4399.com", "/jss/allInOneAntiindulgencePC.js"),
        ["login-library"] = ("ptlogin.3304399.net", "/resource/ucenter.js"),
        ["login-style"] = ("ptlogin.3304399.net", "/resource/css/base.css"),
        ["jquery"] = ("www.4399.com", "/jss/jquery-1.6.1.min.js"),
        ["antiindulgence"] = ("www.4399.com", "/antijs/Antiindulgence.js"),
        ["login-bridge"] = ("www.4399.com", "/jss/unilogin_package.js"),
        ["login-form"] = ("ptlogin.4399.com", "/ptlogin/loginFrame.do"),
    };

    internal PublicLoginNetworkCollector(string? toolPath = null, TimeSpan? timeout = null)
    {
        _toolPath = toolPath;
        _timeout = timeout ?? MaximumDuration;
    }

    /// <summary>网络检查失败不阻止诊断导出；主动取消则交还调用方。</summary>
    internal async Task<string> CollectAsync(CancellationToken cancellationToken = default)
    {
        var startedAt = DateTimeOffset.UtcNow;
        if (_toolPath is not null && !File.Exists(_toolPath)) return Failure("tool-missing", startedAt);
        var directory = Path.Combine(Path.GetTempPath(), "Bqtj-network-" + Guid.NewGuid().ToString("N"));
        var reportPath = Path.Combine(directory, "report.json");
        var toolPath = _toolPath ?? Path.Combine(directory, "network-check.ps1");
        try
        {
            Directory.CreateDirectory(directory);
            if (_toolPath is null)
            {
                using var source = typeof(PublicLoginNetworkCollector).Assembly.GetManifestResourceStream(
                    "BqtjLauncher.Infrastructure.Diagnostics.Test-PublicLoginNetwork.ps1");
                if (source is null) return Failure("tool-missing", startedAt);
                await using var target = File.Create(toolPath);
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            // 仅本次进程使用脚本执行选项，不修改系统策略；参数逐项传入，兼容带空格的路径。
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                         toolPath, "-OutputPath", reportPath, "-TimeoutSeconds", "3" })
                process.StartInfo.ArgumentList.Add(argument);
            process.Start();
            // 丢弃原始输出，既避免管道阻塞，也不将错误消息中的路径或任意文本带入诊断包。
            var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_timeout);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                await Task.WhenAll(output, error).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return await ReadReportAsync(reportPath, startedAt, "timeout", null, cancellationToken).ConfigureAwait(false);
            }
            await Task.WhenAll(output, error).ConfigureAwait(false);
            return await ReadReportAsync(reportPath, startedAt, process.ExitCode == 0 ? "completed" : "tool-error",
                process.ExitCode == 0 ? null : process.ExitCode, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Failure("tool-error", startedAt, exception is Win32Exception native ? native.NativeErrorCode : null);
        }
        finally
        {
            // 只清理本次创建的报告及空目录，不递归接触任何用户数据。
            try
            {
                File.Delete(reportPath);
                if (_toolPath is null) File.Delete(toolPath);
                Directory.Delete(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> ReadReportAsync(string path, DateTimeOffset startedAt, string status,
        int? toolCode, CancellationToken cancellationToken)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024)
            return Failure(status == "completed" ? "invalid-report" : status, startedAt, toolCode);
        return Sanitize(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), startedAt, status, toolCode);
    }

    /// <summary>只接受已知资源和固定数值字段；忽略正文、响应头及其他扩展字段。</summary>
    internal static string Sanitize(string json, DateTimeOffset startedAt, string status = "completed", int? toolCode = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1
                || root.GetProperty("networkMode").GetString() != "windows-settings")
                return Failure("invalid-report", startedAt);
            var observedAt = DateTimeOffset.Parse(root.GetProperty("observedAtUtc").GetString()!, CultureInfo.InvariantCulture);
            var currentRole = root.TryGetProperty("currentRole", out var current) ? current.GetString() : null;
            if (currentRole is not null && currentRole != "game-wrapper" && !Resources.ContainsKey(currentRole))
                return Failure("invalid-report", startedAt);
            var entryFile = root.GetProperty("entryFile").GetString();
            Uri? wrapper = null;
            if (entryFile is not null
                && (!GamePageHtml.TryValidate("https://sbai.4399.com/4399swf/upload_swf/ftp15/linxy/20150324/gun/" + entryFile, out wrapper)
                    || Path.GetFileName(wrapper.AbsolutePath) != entryFile))
                return Failure("invalid-report", startedAt);

            var checks = new List<ResourceCheck>();
            var roles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in root.GetProperty("checks").EnumerateArray())
            {
                var role = check.GetProperty("role").GetString()!;
                var expected = role == "game-wrapper" && wrapper is not null ? (wrapper.Host, wrapper.AbsolutePath)
                    : Resources.TryGetValue(role, out var resource) ? resource : default;
                if (expected.Item1 is null || !roles.Add(role)
                    || check.GetProperty("host").GetString() != expected.Item1
                    || check.GetProperty("path").GetString() != expected.Item2)
                    return Failure("invalid-report", startedAt);
                var outcome = check.GetProperty("outcome").GetString();
                if (outcome is not ("ok" or "transport-error" or "http-error" or "response-too-large" or "unexpected-content"))
                    return Failure("invalid-report", startedAt);
                checks.Add(new(role, expected.Item1, expected.Item2, outcome,
                    check.GetProperty("httpStatus").GetInt32(), check.GetProperty("winInetError").GetInt32(),
                    check.GetProperty("bytes").GetInt32(), check.GetProperty("milliseconds").GetInt64()));
            }
            if (status == "completed" && (!Resources.Keys.All(roles.Contains)
                    || (wrapper is not null && !roles.Contains("game-wrapper")) || currentRole is not null))
                return Failure("invalid-report", startedAt);
            return JsonSerializer.Serialize(new Report(1, status, startedAt, observedAt, "windows-settings", entryFile, toolCode, currentRole, checks), JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or OverflowException)
        {
            return Failure("invalid-report", startedAt);
        }
    }

    private static string Failure(string status, DateTimeOffset startedAt, int? toolCode = null) =>
        JsonSerializer.Serialize(new Report(1, status, startedAt, DateTimeOffset.UtcNow, "windows-settings", null, toolCode, null, []), JsonOptions);

    /// <summary>报告只承载白名单字段；不接收原始URL、响应头、响应正文或异常消息。</summary>
    private sealed record Report(int SchemaVersion, string Status, DateTimeOffset StartedAtUtc, DateTimeOffset ObservedAtUtc,
        string NetworkMode, string? EntryFile, int? ToolCode, string? CurrentRole, IReadOnlyList<ResourceCheck> Checks)
    {
        public string Scope { get; } = "仅匿名检查公开资源，不验证真实登录、网页脚本执行、Flash内部请求或已有缓存。";
    }

    private sealed record ResourceCheck(string Role, string Host, string Path, string Outcome,
        int HttpStatus, int WinInetError, int Bytes, long Milliseconds);
}
