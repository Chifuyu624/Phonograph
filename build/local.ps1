#requires -Version 5.1
# SPDX-License-Identifier: GPL-3.0-only
# See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
# Runs in a dedicated shell. Keep the SDK local, never install or modify the system.
[CmdletBinding()]
param([string]$SdkArchive,[string]$FlacArchive,[switch]$Offline,[string]$ModelDirectory)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Split-Path $PSScriptRoot
Set-Location -LiteralPath $root
if ($env:OS -ne 'Windows_NT' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw '需要 Windows x64。 / Windows x64 is required.'
}
if (Test-Path -LiteralPath "$root\Phonograph") {
    throw '已存在 Phonograph 目录。请换一个新目录解压后重试。 / Existing player left untouched. Extract into a new folder.'
}
$work=Join-Path $root '.work'
$null=New-Item -ItemType Directory -Path $work -Force
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_HOME=Join-Path $work 'home'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
if (!$Offline) {
    $env:NUGET_PACKAGES=Join-Path $work 'packages'
    # The native projection generator cannot reliably read non-ASCII WinMD paths.
    if ($env:NUGET_PACKAGES -match '[^\x00-\x7f]') {
        $env:NUGET_PACKAGES=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Phonograph\BuildCache\packages'
        if ($env:NUGET_PACKAGES -match '[^\x00-\x7f]') {
            throw '请把源码解压至英文短路径，例如 D:\Apps\Phono。 / Extract to a short ASCII path.'
        }
        Write-Host "NuGet cache: $env:NUGET_PACKAGES"
    }
}
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
    Add-Type -AssemblyName System.IO.Compression.FileSystem
}
Write-Host '[1/3] 检查 .NET 10 SDK / Checking .NET 10 SDK'
$installed=Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$SdkArchive -and $installed -and (& $installed.Source --list-sdks | Where-Object { $_ -match '^10\.0\.\d+ ' })) {
    Write-Host '使用现有 SDK / Using the installed SDK'
} else {
    $version='10.0.405'
    $url="https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
    $expected='0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
    if (!$SdkArchive) {
        $SdkArchive=Join-Path $work "dotnet-sdk-$version-win-x64.zip"
        if (!(Test-Path -LiteralPath $SdkArchive)) {
            if ($Offline) { throw 'Offline build needs the SDK archive or an installed .NET 10 SDK.' }
            Write-Host '本机缺少 SDK。将从微软下载约 290 MiB 到 .work，仅在当前目录使用。'
            Write-Host 'Local SDK download from Microsoft (~290 MiB). No system installation.'
            Write-Host $url
            $temp=Join-Path $work ([guid]::NewGuid().ToString('N')+'.part')
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp
            if ((Get-FileHash -LiteralPath $temp -Algorithm SHA512).Hash -ne $expected) { throw 'SDK download verification failed.' }
            [IO.File]::Move($temp,$SdkArchive)
        }
    }
    if ((Get-FileHash -LiteralPath $SdkArchive -Algorithm SHA512).Hash -ne $expected) { throw 'SDK checksum mismatch.' }
    $sdk=Join-Path $work ('sdk-'+[guid]::NewGuid().ToString('N').Substring(0,8))
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $SdkArchive).Path,$sdk)
    $env:DOTNET_ROOT=$sdk
    $env:PATH="$sdk;$env:PATH"
}
Write-Host '[2/3] 准备依赖 / Preparing dependencies'
$opts=@{LocalPlayer=$true;Offline=$Offline}
if ($FlacArchive) { $opts.FlacArchive=$FlacArchive }
if ($ModelDirectory) { $opts.ModelDirectory=$ModelDirectory }
Write-Host '[3/3] 构建播放器和音源分析 / Building player and source analyzer'
& "$root\build.ps1" @opts
if (!(Test-Path -LiteralPath "$root\Phonograph\Phonograph.exe")) { throw 'Missing player executable.' }
Write-Host '完成。请双击 Phonograph 文件夹中的 Phonograph.exe。 / Ready. Open Phonograph.exe.'
