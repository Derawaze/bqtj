using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BqtjLauncher.Infrastructure;

namespace BqtjLauncher.Application.Tests;

/// <summary>用本地虚构检查器验证实际导出链的隐私过滤、缺失工具和超时，不连接平台。</summary>
public sealed class PublicLoginNetworkCollectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Bqtj network export " + Guid.NewGuid().ToString("N"));

    public PublicLoginNetworkCollectorTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task ExportIncludesNetworkFailuresWithoutResponseBodiesOrProcessOutput()
    {
        var logs = Path.Combine(_root, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "launcher-fictional.log"),
            "[2026-11-19 10:00:00.000 +08:00 INF] 原生宿主已启动 pid=123 fakePassword=SECRET\n");
        var tool = WriteTool(Fixture(), "Write-Output 'SECRET'; [Console]::Error.WriteLine('PRIVATE')");
        var target = Path.Combine(_root, "diagnostic.zip");

        Assert.Equal(1, await DiagnosticBundleExporter.ExportAsync(logs, target, "synthetic", new PublicLoginNetworkCollector(tool)));
        using var zip = ZipFile.OpenRead(target);
        using var report = JsonDocument.Parse(Read(zip, "network/public-login-network.json"));
        Assert.Equal("completed", report.RootElement.GetProperty("status").GetString());
        Assert.Equal(9, report.RootElement.GetProperty("checks").GetArrayLength());
        var failure = report.RootElement.GetProperty("checks").EnumerateArray().Single(x => x.GetProperty("role").GetString() == "login-bridge");
        Assert.Equal("transport-error", failure.GetProperty("outcome").GetString());
        Assert.Equal(12002, failure.GetProperty("winInetError").GetInt32());
        foreach (var entry in zip.Entries)
        {
            var text = Read(zip, entry.FullName);
            Assert.DoesNotContain("SECRET", text);
            Assert.DoesNotContain("PRIVATE", text);
            Assert.DoesNotContain("?token=", text);
        }
    }

    [Fact]
    public async Task MissingToolStillExportsEnvironmentAndNetworkFailure()
    {
        var target = Path.Combine(_root, "missing-tool.zip");
        Assert.Equal(0, await DiagnosticBundleExporter.ExportAsync(Path.Combine(_root, "missing-logs"), target,
            "synthetic", new PublicLoginNetworkCollector(Path.Combine(_root, "missing.ps1"))));
        using var zip = ZipFile.OpenRead(target);
        Assert.NotNull(zip.GetEntry("environment.txt"));
        using var report = JsonDocument.Parse(Read(zip, "network/public-login-network.json"));
        Assert.Equal("tool-missing", report.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task TimeoutPreservesCompletedChecksAndCurrentResource()
    {
        var fixture = JsonNode.Parse(Fixture())!;
        var first = fixture["checks"]![0]!.DeepClone();
        fixture["checks"] = new JsonArray(first);
        fixture["currentRole"] = "login-bridge";
        var tool = WriteTool(fixture.ToJsonString(), "Start-Sleep -Seconds 30");
        var target = Path.Combine(_root, "timeout.zip");

        Assert.Equal(0, await DiagnosticBundleExporter.ExportAsync(Path.Combine(_root, "missing-logs"), target,
            "synthetic", new PublicLoginNetworkCollector(tool, TimeSpan.FromSeconds(5))));
        using var zip = ZipFile.OpenRead(target);
        using var report = JsonDocument.Parse(Read(zip, "network/public-login-network.json"));
        Assert.Equal("timeout", report.RootElement.GetProperty("status").GetString());
        Assert.Equal("login-bridge", report.RootElement.GetProperty("currentRole").GetString());
        Assert.Single(report.RootElement.GetProperty("checks").EnumerateArray());
    }

    [Fact]
    public async Task ToolErrorRecordsOnlyNumericCodeAndStillExports()
    {
        var tool = WriteTool(null, "[Console]::Error.WriteLine('SECRET PRIVATE'); exit 7");
        var result = await new PublicLoginNetworkCollector(tool).CollectAsync();
        using var report = JsonDocument.Parse(result);
        Assert.Equal("tool-error", report.RootElement.GetProperty("status").GetString());
        Assert.Equal(7, report.RootElement.GetProperty("toolCode").GetInt32());
        Assert.DoesNotContain("SECRET", result);
        Assert.DoesNotContain("PRIVATE", result);
    }

    [Theory]
    [InlineData("host", "example.test")]
    [InlineData("path", "/flash/130396.htm?token=SECRET")]
    [InlineData("role", "SECRET")]
    [InlineData("outcome", "SECRET")]
    public void RejectsUnexpectedResourceFields(string property, string value)
    {
        var fixture = JsonNode.Parse(Fixture())!;
        fixture["checks"]![0]![property] = value;
        var result = PublicLoginNetworkCollector.Sanitize(fixture.ToJsonString(), DateTimeOffset.UtcNow);
        using var report = JsonDocument.Parse(result);
        Assert.Equal("invalid-report", report.RootElement.GetProperty("status").GetString());
        Assert.Empty(report.RootElement.GetProperty("checks").EnumerateArray());
        Assert.DoesNotContain("SECRET", result);
        Assert.DoesNotContain("example.test", result);
    }

    [Fact]
    public void RejectsEntryQueryAndIncompleteSuccessfulReport()
    {
        var fixture = JsonNode.Parse(Fixture())!;
        fixture["entryFile"] = "v3721x.htm?token=SECRET";
        using var invalidEntry = JsonDocument.Parse(PublicLoginNetworkCollector.Sanitize(fixture.ToJsonString(), DateTimeOffset.UtcNow));
        Assert.Equal("invalid-report", invalidEntry.RootElement.GetProperty("status").GetString());
        fixture = JsonNode.Parse(Fixture())!;
        fixture["checks"]!.AsArray().RemoveAt(0);
        using var partial = JsonDocument.Parse(PublicLoginNetworkCollector.Sanitize(fixture.ToJsonString(), DateTimeOffset.UtcNow));
        Assert.Equal("invalid-report", partial.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void OfficialPageFailureDoesNotInventOldWrapperVersion()
    {
        var fixture = JsonNode.Parse(Fixture())!;
        fixture["entryFile"] = null;
        fixture["checks"]!.AsArray().RemoveAt(1);
        fixture["checks"]![0]!["outcome"] = "transport-error";
        fixture["checks"]![0]!["httpStatus"] = 0;
        fixture["checks"]![0]!["winInetError"] = 12007;
        using var report = JsonDocument.Parse(PublicLoginNetworkCollector.Sanitize(fixture.ToJsonString(), DateTimeOffset.UtcNow));
        Assert.Equal("completed", report.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("entryFile").ValueKind);
        Assert.Equal(8, report.RootElement.GetProperty("checks").GetArrayLength());
    }

    private string WriteTool(string? report, string tail)
    {
        var path = Path.Combine(_root, "fictional network checker.ps1");
        var text = "param([string] $OutputPath, [int] $TimeoutSeconds)\n";
        if (report is not null)
            text += "$report = @'\n" + report + "\n'@\n[IO.File]::WriteAllText($OutputPath, $report)\n";
        File.WriteAllText(path, text + tail, new UTF8Encoding(true));
        return path;
    }

    private static string Fixture()
    {
        var resources = new[]
        {
            ("official-page", "www.4399.com", "/flash/130396.htm"),
            ("game-wrapper", "sbai.4399.com", "/4399swf/upload_swf/ftp15/linxy/20150324/gun/v3721x.htm"),
            ("script-loader", "www.4399.com", "/jss/allInOneAntiindulgencePC.js"),
            ("login-library", "ptlogin.3304399.net", "/resource/ucenter.js"),
            ("login-style", "ptlogin.3304399.net", "/resource/css/base.css"),
            ("jquery", "www.4399.com", "/jss/jquery-1.6.1.min.js"),
            ("antiindulgence", "www.4399.com", "/antijs/Antiindulgence.js"),
            ("login-bridge", "www.4399.com", "/jss/unilogin_package.js"),
            ("login-form", "ptlogin.4399.com", "/ptlogin/loginFrame.do"),
        };
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            observedAtUtc = "2026-11-19T02:00:00Z",
            networkMode = "windows-settings",
            entryFile = "v3721x.htm",
            body = "SECRET",
            cookie = "PRIVATE",
            url = "https://example.test/?token=SECRET",
            checks = resources.Select(resource => new
            {
                role = resource.Item1,
                host = resource.Item2,
                path = resource.Item3,
                outcome = resource.Item1 == "login-bridge" ? "transport-error" : "ok",
                httpStatus = resource.Item1 == "login-bridge" ? 0 : 200,
                winInetError = resource.Item1 == "login-bridge" ? 12002 : 0,
                bytes = 100,
                milliseconds = 20,
                responseBody = "SECRET",
                responseHeaders = "Cookie: PRIVATE",
            }),
        });
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
