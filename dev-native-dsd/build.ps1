# SPDX-License-Identifier: GPL-3.0-only
# See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
param([string]$Output, [switch]$Verify)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (!$Output) { $Output = Join-Path $root '.work\NativeProbe' }
$null = New-Item -ItemType Directory -Force -Path $Output
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$common = @('/nologo','/codepage:65001','/optimize+','/r:System.Windows.Forms.dll','/r:System.Drawing.dll')
$files = @(
    "$PSScriptRoot\Probe.cs","$root\src\Shared\AsioDriver.cs")
foreach ($arch in 'x86','x64') {
    $exe = Join-Path $Output "Phonograph.NativeProbe-$arch.exe"
    & $compiler @common "/platform:$arch" /target:winexe "/win32icon:$root\src\Phonograph.App\Phonograph.ico" "/win32manifest:$root\src\Phonograph.App\app.manifest" "/out:$exe" @files "$PSScriptRoot\Program.cs" "$PSScriptRoot\ProbeWindow.cs"
    if ($LASTEXITCODE) { throw "Build failed: $arch" }
    if ($Verify) {
        $testRoot = Join-Path $root '.work\probe-tests'
        $null = New-Item -ItemType Directory -Force -Path $testRoot
        $test = Join-Path $testRoot "Tests-$arch.exe"
        & $compiler @common "/platform:$arch" /target:exe "/out:$test" /main:Phonograph.NativeProbe.Tests @files "$PSScriptRoot\Tests.cs" "$PSScriptRoot\ProbeWindow.cs" "$PSScriptRoot\Program.cs"
        if ($LASTEXITCODE) { throw "Test build failed: $arch" }
        & $test
        if ($LASTEXITCODE) { throw "Verification failed: $arch" }
    }
}
