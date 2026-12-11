[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $OutputDirectory,
    [switch] $WithoutPayload
)

$ErrorActionPreference = 'Stop'

$dotnet = (Get-Command dotnet.exe -CommandType Application).Source
$dotnetDirectory = Split-Path -LiteralPath $dotnet
$sdk = & $dotnet --list-sdks | ForEach-Object {
    if ($_ -match '^(10\.\d+\.\d+)\s+\[(.+)\]$') {
        [PSCustomObject]@{ Version = [version] $Matches[1]; Directory = $Matches[2] }
    }
} | Sort-Object Version -Descending | Select-Object -First 1
if (-not $sdk) {
    throw 'An installed .NET 10 SDK with the Windows x64 apphost pack is required.'
}
$msbuild = Join-Path $sdk.Directory "$($sdk.Version)\MSBuild.dll"
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$runtimeVersion = Get-ChildItem -LiteralPath (Join-Path $dotnetDirectory 'shared\Microsoft.WindowsDesktop.App') -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1 -ExpandProperty Name
if (-not $runtimeVersion) {
    throw 'An installed .NET 10 Windows Desktop runtime for x64 is required.'
}
foreach ($path in @($msbuild, $compiler, $dotnet)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required build input is missing: $path"
    }
}

$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) {
    throw "Choose a new output directory: $destination"
}
$parent = Split-Path -LiteralPath $destination
$stage = Join-Path $parent ('.build-portable-' + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'app'
$null = [IO.Directory]::CreateDirectory($stage)

$project = Join-Path $PSScriptRoot 'TVInstaller.csproj'
$buildOptions = @(
    '-nologo'
    '-verbosity:minimal'
    '-restore'
    '-p:Configuration=Release'
    '-p:RuntimeIdentifier=win-x64'
    '-p:SelfContained=false'
    '-p:TargetPlatformMoniker=Windows%2cVersion=7.0'
    '-p:AppendTargetFrameworkToOutputPath=false'
    '-p:AppendRuntimeIdentifierToOutputPath=false'
    '-p:NuGetAudit=false'
    "-p:OutputPath=$app"
    "-p:RestoreSources=$PSScriptRoot"
    "-p:OmitPayload=$($WithoutPayload.IsPresent.ToString().ToLowerInvariant())"
)
& $dotnet $msbuild $project @buildOptions
if ($LASTEXITCODE -ne 0) {
    throw "Installer build failed with exit code $LASTEXITCODE. Staging directory: $stage"
}

$apk = Join-Path $app 'packages\smus-tv-0.6.1.apk'
$expectedHash = 'C7804EED9E04B13F16E7CDEB0E643619EA8656CDA87ACEE6844A4D7DBEF52E23'
if (-not $WithoutPayload -and (!(Test-Path -LiteralPath $apk -PathType Leaf) -or
    (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash -ne $expectedHash)) {
    throw "The bundled Smus TV APK does not match the verified 0.6.1 build: $apk"
}

$runtime = Join-Path $stage 'runtime'
foreach ($relative in @('.', 'host\fxr', 'shared\Microsoft.NETCore.App', 'shared\Microsoft.WindowsDesktop.App')) {
    $null = [IO.Directory]::CreateDirectory((Join-Path $runtime $relative))
}
foreach ($file in @('dotnet.exe', 'LICENSE.txt', 'ThirdPartyNotices.txt')) {
    Copy-Item -LiteralPath (Join-Path $dotnetDirectory $file) -Destination $runtime
}
foreach ($relative in @('host\fxr', 'shared\Microsoft.NETCore.App', 'shared\Microsoft.WindowsDesktop.App')) {
    Copy-Item -LiteralPath (Join-Path $dotnetDirectory "$relative\$runtimeVersion") -Destination (Join-Path $runtime $relative) -Recurse
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $stage
$projectLicense = Join-Path $PSScriptRoot 'LICENSE.md'
if (Test-Path -LiteralPath $projectLicense -PathType Leaf) {
    Copy-Item -LiteralPath $projectLicense -Destination $stage
}
$exe = Join-Path $stage 'Smusmunrik-TV-Setup.exe'
$launcher = Join-Path $PSScriptRoot 'portable\Launcher.cs'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /reference:System.Windows.Forms.dll "/out:$exe" $launcher
if ($LASTEXITCODE -ne 0) {
    throw "Portable launcher build failed with exit code $LASTEXITCODE. Staging directory: $stage"
}

[IO.Directory]::Move($stage, $destination)
Write-Output $destination
