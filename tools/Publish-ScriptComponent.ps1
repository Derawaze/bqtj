#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Version,
      [string] $Compiler64Path, [string] $VcRuntimeDirectory, [switch] $ReleaseApproved)

# 独立组件以 components/automation 为覆盖路径，正式归档随同版本启动器发布。
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$developmentRoot = Join-Path $repositoryRoot 'artifacts/dev'
if ($ReleaseApproved) {
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw '正式视觉组件需要使用正式版本号。' }
    $archiveRoot = Join-Path $repositoryRoot 'artifacts/release'
} else {
    if ($Version -notmatch '^0\.0\.0-dev\.\d{14}$') { throw '开发视觉组件需要使用 0.0.0-dev.<UTC时间戳>。' }
    $archiveRoot = $developmentRoot
}
$name = "BqtjScriptComponent-v$Version-win-x64"
# x64 工具链中间产物仍留在开发目录，正式目录只放归档和校验文件。
$package = Join-Path $developmentRoot $name
$archive = Join-Path $archiveRoot ($name + '.zip')
foreach ($path in @($package,$archive,($archive + '.sha256'))) { if (Test-Path -LiteralPath $path) { throw ('产物已存在：' + $path) } }
New-Item -ItemType Directory -Path $archiveRoot -Force | Out-Null
& (Join-Path $PSScriptRoot 'Build-ScriptComponent.ps1') -OutputDirectory (Join-Path $package 'components/automation') -Compiler64Path $Compiler64Path -VcRuntimeDirectory $VcRuntimeDirectory
Compress-Archive -Path (Join-Path $package 'components') -DestinationPath $archive -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText(($archive + '.sha256'), ($hash + ' *' + [IO.Path]::GetFileName($archive) + [char]10), [Text.UTF8Encoding]::new($false))
& (Join-Path $PSScriptRoot 'Test-ScriptComponent.ps1') -ArchivePath $archive
Write-Output $archive
