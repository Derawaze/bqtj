param(
    [string] $OutputPath = (Join-Path (Get-Location) ('Bqtj-public-login-network-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.json')),
    [switch] $Direct,
    [ValidateRange(3, 30)][int] $TimeoutSeconds = 10
)

$ErrorActionPreference = 'Stop'

# 只检查公开页面及静态资源；不启动游戏、不登录，也不读账号库、日志或现有 Cookie。
# 默认沿用 Windows 的网络配置，-Direct 仅改变本次检查，不修改系统代理设置。
if (-not ('Bqtj.PublicLoginNetwork' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Bqtj
{
    // 使用游戏宿主同属的 WinINet 网络层，但每个请求禁用 Cookie、认证和缓存读写。
    public static class PublicLoginNetwork
    {
        public sealed class Response
        {
            public int Status;
            public int Error;
            public int Bytes;
            public long Milliseconds;
            public bool Truncated;
            public string Body = "";
        }

        [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr InternetOpenW(string agent, uint access, string proxy, string bypass, uint flags);
        [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr InternetOpenUrlW(IntPtr session, string url, string headers, uint length, uint flags, UIntPtr context);
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOptionW(IntPtr handle, uint option, ref int value, uint length);
        [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool HttpQueryInfoW(IntPtr request, uint info, out uint value, ref uint length, IntPtr index);
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetReadFile(IntPtr request, byte[] buffer, uint length, out uint read);
        [DllImport("wininet.dll")]
        private static extern bool InternetCloseHandle(IntPtr handle);

        // 正常校验证书，不自动跳转；限制响应为512KiB，正文只在内存里做结构检查。
        public static Response Get(string url, bool direct, int timeoutSeconds)
        {
            var result = new Response();
            var watch = Stopwatch.StartNew();
            IntPtr session = IntPtr.Zero, request = IntPtr.Zero;
            try
            {
                session = InternetOpenW("Mozilla/5.0 (Windows NT 10.0; Trident/7.0; rv:11.0) like Gecko",
                    direct ? 1u : 0u, null, null, 0);
                if (session == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                int timeout = timeoutSeconds * 1000;
                foreach (uint option in new uint[] { 2, 5, 6 })
                    if (!InternetSetOptionW(session, option, ref timeout, 4))
                        throw new Win32Exception(Marshal.GetLastWin32Error());

                // RELOAD | NO_CACHE_WRITE | NO_COOKIES | NO_AUTH | NO_AUTO_REDIRECT | NO_UI | SECURE。
                const uint flags = 0x80000000u | 0x04000000u | 0x00080000u | 0x00040000u
                    | 0x00200000u | 0x00000200u | 0x00800000u;
                request = InternetOpenUrlW(session, url, null, 0, flags, UIntPtr.Zero);
                if (request == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                uint status, size = 4;
                if (!HttpQueryInfoW(request, 19u | 0x20000000u, out status, ref size, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                result.Status = (int)status;
                using (var body = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    while (true)
                    {
                        uint read;
                        if (!InternetReadFile(request, buffer, (uint)buffer.Length, out read))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        if (read == 0) break;
                        body.Write(buffer, 0, (int)read);
                        if (body.Length > 512 * 1024) { result.Truncated = true; break; }
                    }
                    result.Bytes = (int)body.Length;
                    // 检查的标记和入口路径均为ASCII，无需解码或保存页面中的中文及其他内容。
                    result.Body = Encoding.ASCII.GetString(body.ToArray());
                }
            }
            catch (Win32Exception error) { result.Error = error.NativeErrorCode; }
            finally
            {
                if (request != IntPtr.Zero) InternetCloseHandle(request);
                if (session != IntPtr.Zero) InternetCloseHandle(session);
                result.Milliseconds = watch.ElapsedMilliseconds;
            }
            return result;
        }
    }
}
'@
}

$checks = [Collections.Generic.List[object]]::new()
$version = $null
$currentRole = $null
$reportPath = [IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($reportPath)) | Out-Null

# 每个请求前后保存进度，便于启动器在检查超时时保留已完成项和当前资源。
function Save-PublicReport {
    $report = [pscustomobject]@{
        schemaVersion = 1
        observedAtUtc = [DateTime]::UtcNow.ToString('o')
        networkMode = $(if ($Direct) { 'direct' } else { 'windows-settings' })
        entryFile = $version
        currentRole = $script:currentRole
        checks = @($checks.ToArray())
        scope = 'Anonymous public GET only; does not test authenticated game login, JavaScript execution or saved cache.'
    }
    [IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
}

function Test-PublicResource([string] $Role, [string] $Url, [string] $Marker) {
    $script:currentRole = $Role
    Save-PublicReport
    Write-Host ('Checking ' + $Role + ' ...')
    $response = [Bqtj.PublicLoginNetwork]::Get($Url, $Direct.IsPresent, $TimeoutSeconds)
    $outcome = if ($response.Error) { 'transport-error' }
        elseif ($response.Status -ne 200) { 'http-error' }
        elseif ($response.Truncated) { 'response-too-large' }
        # 只检查正文开头，避免把jQuery内部的HTML测试字符串当成拦截页。
        elseif ($Role -notin @('official-page', 'game-wrapper', 'login-form') -and $response.Body -match '(?i)^\s*<(?:!doctype|html)\b') { 'unexpected-content' }
        elseif (-not ($response.Body -match $Marker)) { 'unexpected-content' }
        else { 'ok' }
    $uri = [uri]$Url
    $checks.Add([pscustomobject]@{
        role = $Role; host = $uri.Host; path = $uri.AbsolutePath
        outcome = $outcome; httpStatus = $response.Status; winInetError = $response.Error
        bytes = $response.Bytes; milliseconds = $response.Milliseconds
    })
    $script:currentRole = $null
    Save-PublicReport
    return $response
}

# 入口版本从官网现读；不请求SWF、不访问带账号参数的接口，也不使用旧版本兜底冒充成功。
$entryPattern = '/4399swf/upload_swf/ftp15/linxy/20150324/gun/(?<file>v[0-9]{3,5}[a-z]*\.htm)'
$official = Test-PublicResource 'official-page' 'https://www.4399.com/flash/130396.htm' $entryPattern
if ($checks[0].outcome -eq 'ok') {
    $entry = [regex]::Match($official.Body, $entryPattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $version = $entry.Groups['file'].Value
    $null = Test-PublicResource 'game-wrapper' ('https://sbai.4399.com' + $entry.Value) 'id="flashgame"'
}

$resources = @(
    @('script-loader', 'https://www.4399.com/jss/allInOneAntiindulgencePC.js', 'ucenter\.js'),
    @('login-library', 'https://ptlogin.3304399.net/resource/ucenter.js', 'login'),
    @('login-style', 'https://ptlogin.3304399.net/resource/css/base.css', '\{[^{}]+:[^{}]+\}'),
    @('jquery', 'https://www.4399.com/jss/jquery-1.6.1.min.js', 'jQuery'),
    @('antiindulgence', 'https://www.4399.com/antijs/Antiindulgence.js', 'function'),
    @('login-bridge', 'https://www.4399.com/jss/unilogin_package.js', 'UniLogin'),
    @('login-form', 'https://ptlogin.4399.com/ptlogin/loginFrame.do', 'j-password')
)
foreach ($resource in $resources) {
    $null = Test-PublicResource $resource[0] $resource[1] $resource[2]
}

# 报告只保留公开资源角色、无查询参数的路径、状态码与耗时，不输出响应正文或响应头。
Save-PublicReport
$checks | Format-Table role, outcome, httpStatus, winInetError, milliseconds -AutoSize
Write-Host ('Report: ' + $reportPath)
