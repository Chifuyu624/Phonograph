# SPDX-License-Identifier: GPL-3.0-only
# See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
param([Parameter(Mandatory)][string]$Bundle)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$player=Join-Path $Bundle 'player'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$version=([xml](Get-Content -LiteralPath "$root\src\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^([0-9]+\.[0-9]+\.[0-9]+)(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid launcher version' }
$attrs=Join-Path (Split-Path $Bundle) 'LauncherVersion.cs'
("[assembly:System.Reflection.AssemblyVersion(""$($Matches[1]).0"")]"+[Environment]::NewLine+
 "[assembly:System.Reflection.AssemblyInformationalVersion(""$version"")]") | Set-Content -LiteralPath $attrs -Encoding ASCII
& $compiler /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/win32icon:$root\src\Phonograph.App\Phonograph.ico" "/win32manifest:$root\src\Phonograph.App\app.manifest" "/out:$Bundle\Phonograph.exe" "$root\src\Phonograph.Launcher\RuntimeFiles.cs" "$root\src\Phonograph.Launcher\Program.cs" $attrs
if ($LASTEXITCODE) { throw 'Launcher build failed.' }
foreach ($file in 'LICENSE','WINDOWS-PERMISSION.txt','THIRD_PARTY.md','SOURCES.md') {
    Copy-Item -LiteralPath "$root\$file" -Destination $Bundle
}
Copy-Item -LiteralPath "$PSScriptRoot\README-Windows.txt" -Destination $Bundle
'@start "" "%~dp0Phonograph.exe" --test-profile --empty-profile' | Set-Content -LiteralPath "$Bundle\Test-Phonograph.cmd" -Encoding ASCII

# Inspect the finished directory. Any new binary requires explicit review.
$files=@(Get-ChildItem -LiteralPath $Bundle -File -Force -Recurse)
$allowed='^(Phonograph(\.[a-z]+)*|NLayer|NAudio(\.[a-z]+)?|libFLAC(32|64)|WebView2Loader|Microsoft\.Web\.WebView2\.(WinForms|Core|Wpf)|Microsoft\.ML\.OnnxRuntime|onnxruntime(_providers_shared)?|System\.Numerics\.Tensors)\.dll$'
foreach ($file in $files) {
    if (($file.Extension -eq '.dll' -and $file.Name -notmatch $allowed) -or
        ($file.Extension -eq '.exe' -and $file.Name -notmatch '^Phonograph(\.(Analysis|SourceCheck(\.Desktop)?))?\.exe$') -or
        $file.Extension -in '.winmd','.zip','.pdb','.msi','.nupkg') {
        throw "Review unexpected file $($file.FullName)"
    }
}
$apps=@($files | Where-Object { $_.Extension -eq '.exe' -and $_.DirectoryName -ne $Bundle })
if ($apps.Count -ne (3+[int](Test-Path -LiteralPath "$player\analysis"))) { throw 'Missing application host' }
foreach ($exe in $apps) {
    $path=[IO.Path]::ChangeExtension($exe.FullName,'runtimeconfig.json')
    $config=(Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json).runtimeOptions
    if ($config.includedFrameworks -or !($config.frameworks -or $config.framework) -or $exe.Length -gt 2MB) {
        throw "Expected framework-dependent apphost: $($exe.Name)"
    }
}
