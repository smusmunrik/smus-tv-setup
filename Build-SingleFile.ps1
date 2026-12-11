[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputFile,
    [Parameter(Mandatory)] [string] $SmusTvApk,
    [Parameter(Mandatory)] [string] $SmusTvApkSha256,
    [Parameter(Mandatory)] [string] $AdbToolsDirectory,
    [string] $AaptToolsDirectory
)

$ErrorActionPreference = 'Stop'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
if ([IO.Path]::GetExtension($destination) -ine '.exe' -or (Test-Path -LiteralPath $destination)) {
    throw 'Choose a new .exe output path.'
}

$parent = Split-Path -LiteralPath $destination
$null = [IO.Directory]::CreateDirectory($parent)
$work = Join-Path $parent ('.build-singlefile-' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($work)
$layout = Join-Path $work 'payload'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

& (Join-Path $PSScriptRoot 'Build-Portable.ps1') -OutputDirectory $layout -SmusTvApk $SmusTvApk `
    -SmusTvApkSha256 $SmusTvApkSha256 -AdbToolsDirectory $AdbToolsDirectory -AaptToolsDirectory $AaptToolsDirectory | Out-Null

$archive = Join-Path $work 'payload.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($layout, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
$executable = Join-Path $work 'setup.exe'
$launcher = Join-Path $PSScriptRoot 'portable\SingleFileLauncher.cs'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /reference:System.Windows.Forms.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
    "/resource:$archive,SmusTvPayload.zip" "/out:$executable" $launcher
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $executable -PathType Leaf)) {
    throw "Single-file build failed. Staging directory: $work"
}

[IO.File]::Move($executable, $destination)
$resolvedWork = (Resolve-Path -LiteralPath $work).Path
if ([string]::Equals((Split-Path -LiteralPath $resolvedWork), $parent, [StringComparison]::OrdinalIgnoreCase) -and
    (Split-Path -Leaf $resolvedWork) -match '\A\.build-singlefile-[0-9a-f]{32}\z') {
    Remove-Item -LiteralPath $resolvedWork -Recurse -Force
}
Get-Item -LiteralPath $destination
