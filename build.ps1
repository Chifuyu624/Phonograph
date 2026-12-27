#requires -Version 5.1
# SPDX-License-Identifier: GPL-3.0-only
# See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
# Local builds only. No playback, account access or publishing.
[CmdletBinding()]
param(
    [switch]$Verify,
    [switch]$Offline,
    [switch]$LocalPlayer,
    [switch]$WindowsPackage,
    [string]$FlacArchive,
    [string]$ModelDirectory,
    [string]$ProjectUrl
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell on Windows.' }
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
}
if ($LocalPlayer -and (Test-Path -LiteralPath "$PSScriptRoot\Phonograph")) {
    throw 'Phonograph already exists. Use a fresh source directory to build another copy.'
}
if ($WindowsPackage -and $LocalPlayer) { throw 'Choose WindowsPackage or LocalPlayer.' }
if ((& dotnet --version) -notlike '10.*') { throw 'Use the x64 .NET 10 SDK.' }
if ($Verify -and !(Get-Command node -ErrorAction SilentlyContinue)) { throw 'Verification requires Node.js 22+.' }
if ($ProjectUrl -and $ProjectUrl -notmatch '^https://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9._-]+/?$') {
    throw 'Specify a public GitHub project URL without credentials or query parameters.'
}
$work = Join-Path $PSScriptRoot '.work'
$null = New-Item -ItemType Directory -Path $work -Force
if (!$FlacArchive) { $FlacArchive = Join-Path $work 'flac-1.5.0-win.zip' }
$source = Join-Path $PSScriptRoot 'src'
$build = Join-Path $work ('build-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $build 'Phonograph'
$app = if ($WindowsPackage) { Join-Path $bundle 'player' } else { $bundle }
$flacHash = '53f1500f0d6e7c61379d7fee50d4a9f7f504c650009506d9ba015530d76c0dde'
if (!(Test-Path -LiteralPath $FlacArchive -PathType Leaf)) {
    if ($Offline -or $PSBoundParameters.ContainsKey('FlacArchive')) { throw "Missing FLAC archive: $FlacArchive" }
    $temporary=Join-Path $build 'download.zip'
    $null=New-Item -ItemType Directory -Path $build -Force
    Invoke-WebRequest -UseBasicParsing -Uri 'https://downloads.xiph.org/releases/flac/flac-1.5.0-win.zip' -OutFile $temporary
    if ((Get-FileHash -LiteralPath $temporary).Hash -ne $flacHash) { throw 'FLAC download verification failed.' }
    Copy-Item -LiteralPath $temporary -Destination $FlacArchive
}
if ((Get-FileHash -LiteralPath $FlacArchive -Algorithm SHA256).Hash -ne $flacHash) {
    throw 'Unexpected FLAC 1.5.0 archive. Check the upstream checksum and download again.'
}
$models = @{}
if ($ModelDirectory) {
    foreach ($line in Get-Content -LiteralPath "$source\Phonograph.Analysis\models.sha256") {
        if ($line -notmatch '^([a-f0-9]{64})  ([A-Za-z0-9_-]+\.(?:onnx|json)|LICENSE\.txt)$') { throw 'Bad model manifest.' }
        $hash,$name=$Matches[1],$Matches[2]
        $path=Join-Path $ModelDirectory $name
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hash) { throw "Unexpected model file: $name" }
        $models.Add($name,$path)
    }
    if (@($models.Keys -like '*.onnx').Count -ne 6 -or @($models.Keys -like '*.json').Count -ne 6 -or !$models.ContainsKey('LICENSE.txt')) {
        throw 'Incomplete model manifest.'
    }
}
$opts=@('-c','Release','-m:1','-v:minimal','-p:UseSharedCompilation=false','-p:DebugType=none')
if ($ProjectUrl) { $opts += "-p:PhonographProjectUrl=$ProjectUrl" }
if ($Offline) {
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
    $opts+=@('--source',$cache,'-p:NuGetAudit=false')
} elseif ($LocalPlayer) {
    $opts+=@('--source','https://api.nuget.org/v3/index.json')
}

function Install-FlacForBuild([string]$Output, [string]$Bits) {
    $dir=Join-Path $Output 'libFLAC'
    $null=New-Item -ItemType Directory -Path $dir -Force
    $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $FlacArchive).Path)
    try {
        $entry=$zip.GetEntry("flac-1.5.0-win/Win$Bits/libFLAC.dll")
        if (!$entry) { throw "Missing Win$Bits FLAC library." }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,"$dir\libFLAC$Bits.dll",$false)
    } finally { $zip.Dispose() }
    Copy-Item -LiteralPath "$source\Phonograph.Core\libFLAC\COPYING.Xiph" -Destination $dir
}
function Build-Component([string]$Name,[string]$Rid,[string]$Output) {
    $publishOptions=@('--self-contained','true')
    if ($WindowsPackage -and $Name -in 'App','Analysis','SourceCheck.Desktop') {
        $publishOptions=@('--self-contained','false','-p:PublishSingleFile=false','-p:EnableCompressionInSingleFile=false')
    }
    & dotnet publish "$source\Phonograph.$Name" @opts --artifacts-path "$build\obj-$Name-$Rid" -r $Rid @publishOptions -o $Output
    if ($LASTEXITCODE) { throw "Build failed for $Name ($Rid)." }
    if ($Name -ne 'RequestTest') {
        $bits=if ($Rid -eq 'win-x86') {'32'} else {'64'}
        Install-FlacForBuild $Output $bits
    }
}
Build-Component App win-x86 $app
Build-Component SourceCheck.Desktop win-x64 "$app\sourcecheck"
if ($ModelDirectory) {
    Build-Component Analysis win-x64 "$app\analysis"
    $dest="$app\analysis\models"
    $null=New-Item -ItemType Directory -Path $dest -Force
    foreach ($name in $models.Keys) { Copy-Item -LiteralPath $models[$name] -Destination "$dest\$name" }
    Copy-Item -LiteralPath "$source\Phonograph.Analysis\models\README.md" -Destination $dest
}
foreach ($file in 'LICENSE','WINDOWS-PERMISSION.txt','THIRD_PARTY.md','SOURCES.md') {
    Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination $app
}
& "$PSScriptRoot\build\notices.ps1" -BuildRoot $build -Output $app -WindowsPackage:$WindowsPackage
if ($WindowsPackage) {
    & "$PSScriptRoot\build\launcher.ps1" -Bundle $bundle
}
if ($Verify) {
    if ($WindowsPackage) {
        & "$PSScriptRoot\dev-windows-package\verify.ps1"
    }
    $testArgs=@()
    if ($ModelDirectory) { $testArgs=@('--analysis',$app) }
    foreach ($rid in 'win-x64','win-x86') {
        $test="$build\library-$rid"
        Build-Component LibraryTest $rid $test
        & "$test\Phonograph.LibraryTest.exe" @testArgs
        if ($LASTEXITCODE) { throw "Library tests failed ($rid)." }
    }
    Build-Component RequestTest win-x64 "$build\request"
    & "$build\request\Phonograph.RequestTest.exe"
    if ($LASTEXITCODE) { throw 'Request tests failed.' }
    $scripts=@(Get-ChildItem -LiteralPath "$source\Phonograph.LibraryTest" -File -Filter '*-test.cjs' | ForEach-Object FullName)
    if (!$scripts.Count) { throw 'No JavaScript tests found.' }
    & node --test @scripts
    if ($LASTEXITCODE) { throw 'JavaScript tests failed.' }
}
if ($LocalPlayer) {
    $destination=Join-Path $PSScriptRoot 'Phonograph'
    # Publish the fresh build only after successful verification. Never merge with an existing player.
    [IO.Directory]::Move($app,$destination)
    $app=$destination
}
if ($WindowsPackage) { $app=$bundle }
Write-Output "$app\Phonograph.exe"
