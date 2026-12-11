[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $OutputDirectory,
    [string] $SmusTvApk,
    [string] $SmusTvApkSha256,
    [string] $AdbToolsDirectory,
    [string] $AaptToolsDirectory,
    [switch] $WithoutPayload
)

$ErrorActionPreference = 'Stop'

if (-not $WithoutPayload) {
    if ($SmusTvApkSha256 -notmatch '\A[0-9A-Fa-f]{64}\z' -or !$SmusTvApk -or !$AdbToolsDirectory) {
        throw 'Specify -SmusTvApk, its trusted -SmusTvApkSha256 and -AdbToolsDirectory, or build with -WithoutPayload.'
    }
    $SmusTvApk = (Get-Item -LiteralPath $SmusTvApk).FullName
    if ((Get-FileHash -LiteralPath $SmusTvApk -Algorithm SHA256).Hash -ne $SmusTvApkSha256) {
        throw 'The input APK does not match the trusted SHA-256.'
    }
    $adbFiles = @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt')
    foreach ($name in $adbFiles) {
        if (!(Test-Path -LiteralPath (Join-Path $AdbToolsDirectory $name) -PathType Leaf)) {
            throw ('ADB platform-tools input missing: ' + $name)
        }
    }
    if ($AaptToolsDirectory) {
        foreach ($name in 'aapt.exe', 'libwinpthread-1.dll', 'NOTICE.txt') {
            if (!(Test-Path -LiteralPath (Join-Path $AaptToolsDirectory $name) -PathType Leaf)) {
                throw ('AAPT Build Tools input missing: ' + $name)
            }
        }
        $badging = & (Join-Path $AaptToolsDirectory 'aapt.exe') dump badging $SmusTvApk | Out-String
        if ($LASTEXITCODE -ne 0 -or $badging -notmatch "(?m)^package: name='com\.smus\.cleantv' versionCode='14' versionName='0\.7\.0'" -or
            $badging -notmatch "(?m)^sdkVersion:'26'") {
            throw 'The APK must be Smus TV 0.7.0 (code 14, Android API 26 or newer).'
        }
    }
}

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
    "-p:SmusTvApkSha256=$SmusTvApkSha256"
)
& $dotnet $msbuild $project @buildOptions
if ($LASTEXITCODE -ne 0) {
    throw "Installer build failed with exit code $LASTEXITCODE. Staging directory: $stage"
}

if (-not $WithoutPayload) {
    $apkDirectory = Join-Path $app 'packages'
    $toolsDirectory = Join-Path $app 'tools'
    $null = [IO.Directory]::CreateDirectory($apkDirectory)
    $null = [IO.Directory]::CreateDirectory($toolsDirectory)
    $apk = Join-Path $apkDirectory 'smus-tv.apk'
    Copy-Item -LiteralPath $SmusTvApk -Destination $apk
    if ((Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash -ne $SmusTvApkSha256) {
        throw 'The bundled APK changed during packaging.'
    }
    foreach ($name in $adbFiles) {
        Copy-Item -LiteralPath (Join-Path $AdbToolsDirectory $name) -Destination $toolsDirectory
    }
    if ($AaptToolsDirectory) {
        foreach ($name in 'aapt.exe', 'libwinpthread-1.dll') {
            Copy-Item -LiteralPath (Join-Path $AaptToolsDirectory $name) -Destination $toolsDirectory
        }
        Copy-Item -LiteralPath (Join-Path $AaptToolsDirectory 'NOTICE.txt') -Destination (Join-Path $toolsDirectory 'AAPT-NOTICE.txt')
    }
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
foreach ($name in 'README.md', 'README.en.md', 'LICENSE.md', 'NOTICE.md', 'docs') {
    $source = Join-Path $PSScriptRoot $name
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination $stage -Recurse
    }
}
$exe = Join-Path $stage 'Smusmunrik-TV-Setup.exe'
$launcher = Join-Path $PSScriptRoot 'portable\Launcher.cs'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /reference:System.Windows.Forms.dll "/out:$exe" $launcher
if ($LASTEXITCODE -ne 0) {
    throw "Portable launcher build failed with exit code $LASTEXITCODE. Staging directory: $stage"
}

[IO.Directory]::Move($stage, $destination)
Write-Output $destination
