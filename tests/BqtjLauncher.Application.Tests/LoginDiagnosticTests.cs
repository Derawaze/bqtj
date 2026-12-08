using System.IO;
using System.IO.Compression;
using BqtjLauncher.Infrastructure;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>使用虚构协议行验证迟到状态隔离，以及诊断导出的内容边界。</summary>
public sealed class LoginDiagnosticTests
{
    [Theory]
    [InlineData("observing", "game", 0, 0)]
    [InlineData("frame-created", "game", 3, 0)]
    [InlineData("frame-loaded", "login", 7, 0)]
    [InlineData("fields-ready", "login", 15, 0)]
    [InlineData("captcha-required", "login", 63, 0)]
    [InlineData("submitted", "login", 47, 0)]
    [InlineData("authenticated", "game", 111, 0)]
    [InlineData("timeout", "other", 3, 0)]
    [InlineData("navigation-error", "login", 3, -2146697211)]
    [InlineData("platform-retry", "login", 47, 0)]
    [InlineData("document-mode", "login", 7, 5)]
    public void KeepsFixedLoginStatesInDiagnosticSummary(string state, string role, int evidence, int code)
    {
        var protocol = $"login-state 2 {state} {role} {evidence} {code}";
        Assert.True(LoginDiagnosticEvent.TryParse(protocol, out var observation));
        var message = observation!.ToLogMessage(123);
        var summary = ExportSummary("[2026-11-09 10:00:00 INF] " + message);
        Assert.Contains(message, summary);
    }

    [Theory]
    [InlineData("login-state 0 observing game 0 0")]
    [InlineData("login-state 1 SECRET game 0 0")]
    [InlineData("login-state 1 observing https://private.test 0 0")]
    [InlineData("login-state 1 observing game 128 0")]
    [InlineData("login-state 1 observing game 1 2147483648")]
    [InlineData("login-state 1 observing game 1 0 token=SECRET")]
    public void RejectsMalformedOrSecretBearingProtocol(string protocol)
    {
        Assert.False(LoginDiagnosticEvent.TryParse(protocol, out _));
        var summary = ExportSummary("[2026-11-09 10:00:00 INF] 登录观察 pid=123 " + protocol);
        Assert.DoesNotContain("SECRET", summary);
        Assert.DoesNotContain("private.test", summary);
        Assert.DoesNotContain("login-state", summary);
    }

    [Fact]
    public void RefreshDropsOldObservationsAndAccountsRemainIndependent()
    {
        var first = new LoginDiagnosticTracker();
        var second = new LoginDiagnosticTracker();
        Assert.NotNull(first.Observe("login-state 1 submitted login 47 0", 101));
        Assert.NotNull(first.Observe("login-state 2 observing game 0 0", 101));
        Assert.Null(first.Observe("login-state 1 authenticated game 111 0", 101));
        Assert.Contains("pid=202", second.Observe("login-state 1 authenticated game 111 0", 202));
        var timeout = first.Observe("login-state 2 timeout other 3 0", 101);
        Assert.Contains("timeout other 3", timeout);
        Assert.DoesNotContain("authenticated", timeout);
    }

    private static string ExportSummary(string message)
    {
        var root = Path.Combine(Path.GetTempPath(), "Bqtj-login-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "launcher-synthetic.log"), message);
            var destination = Path.Combine(root, "diagnostic.zip");
            DiagnosticBundleExporter.Export(root, destination, "synthetic");
            using var archive = ZipFile.OpenRead(destination);
            using var reader = new StreamReader(archive.GetEntry("logs/summary-1.txt")!.Open());
            return reader.ReadToEnd();
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
