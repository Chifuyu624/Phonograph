# SPDX-License-Identifier: GPL-3.0-only
# See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
param([string]$ArchiveDirectory,[switch]$Download,[switch]$Dialog)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$dir=Join-Path $root ('.work\test-launcher-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $dir
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /target:exe /main:Check /platform:x64 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/win32icon:$root\src\Phonograph.App\Phonograph.ico" "/win32manifest:$root\src\Phonograph.App\app.manifest" "/out:$dir\check.exe" "$root\src\Phonograph.Launcher\RuntimeFiles.cs" "$root\src\Phonograph.Launcher\Program.cs" "$PSScriptRoot\Check.cs"
if ($LASTEXITCODE) { throw 'Test build failed' }
$opts=@("$dir\cache")
if ($Download) { $opts+='--download' }
elseif ($ArchiveDirectory) { $opts+=(Resolve-Path -LiteralPath $ArchiveDirectory).Path }
& "$dir\check.exe" @opts
if ($LASTEXITCODE) { throw 'Launcher checks failed' }
if ($Dialog) {
    & "$dir\check.exe" "$dir\preview" --dialog
    if ($LASTEXITCODE) { throw 'Launcher dialog check failed' }
}
Write-Output $dir
