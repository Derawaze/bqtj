param([Parameter(Mandatory)][string] $CompilerPath)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$compiler = (Resolve-Path -LiteralPath $CompilerPath).Path
$outputRoot = Join-Path $repositoryRoot 'artifacts/dev/probes/login-diagnostics'
New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null
$previousPath = $env:Path
try {
    # MSHTML 夹具只创建本地 about:blank 文档，表单提交由事件处理器取消。
    $env:Path = (Split-Path -Parent $compiler) + ';' + $previousPath
    $probe = Join-Path $outputRoot 'LoginAutofillProbe.exe'
    & $compiler -std=c11 -Os -Wall -Wextra -Wno-unused-function -o $probe `
        (Join-Path $repositoryRoot 'native/Diagnostics/LoginAutofillProbe.c') -lole32 -loleaut32 -luuid
    if ($LASTEXITCODE -ne 0) { throw '登录观察探针编译失败。' }
    & $probe
    if ($LASTEXITCODE -ne 0) { throw '登录观察探针验证失败。' }
} finally {
    $env:Path = $previousPath
}
