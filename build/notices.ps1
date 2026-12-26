# SPDX-License-Identifier: GPL-3.0-only
# Read the versions from the actual publish and use the same NuGet package roots.
param([Parameter(Mandatory)][string]$BuildRoot, [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$licenses=Join-Path $Output 'licenses'
$null=New-Item -ItemType Directory -Path $licenses -Force
$versions=@{}
$roots=@()
foreach ($manifest in 'Phonograph.deps.json','sourcecheck\Phonograph.SourceCheck.Desktop.deps.json') {
    $deps=Get-Content -LiteralPath "$Output\$manifest" -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($entry in $deps.libraries.PSObject.Properties.Name) {
        $id,$version=($entry -replace '^runtimepack\.','').Split('/')
        if ($id -like 'Phonograph*') { continue }
        if ($versions[$id] -and $versions[$id] -ne $version) { throw "Mixed versions of $id" }
        $versions[$id]=$version
    }
}
foreach ($unit in 'App-win-x86','SourceCheck.Desktop-win-x64','Analysis-win-x64') {
    if ($unit -like 'Analysis-*' -and !(Test-Path "$Output\analysis")) { continue }
    $name=$unit.Split('-')[0]
    $manifest="$BuildRoot\obj-$unit\obj\Phonograph.$name\project.assets.json"
    $assets=Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
    $roots+=@($assets.packageFolders.PSObject.Properties.Name)
    if ($name -eq 'Analysis') {
        foreach ($entry in $assets.libraries.PSObject.Properties.Name) {
            if ($entry -match '^(Microsoft\.ML\.OnnxRuntime(\.Managed)?|System\.Numerics\.Tensors)/(.+)$') {
                $versions[$Matches[1]]=$Matches[3]
            }
        }
    }
}
$roots+=Join-Path (Split-Path (Get-Command dotnet).Source) 'packs'
$roots=@($roots | Select-Object -Unique)
function Get-PackageFile([string]$Id,[string]$File) {
    $v=$versions[$Id]
    if (!$v) { throw "Missing dependency $Id" }
    foreach ($root in $roots) {
        $path=Join-Path $root "$Id\$v\$File"
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    throw "Missing package file $Id/$v/$File"
}
function Copy-Notice([string]$Id,[string]$File,[string]$Destination) {
    $src=Get-PackageFile $Id $File
    if (Test-Path -LiteralPath $Destination) {
        if ((Get-FileHash -LiteralPath $Destination).Hash -ne (Get-FileHash -LiteralPath $src).Hash) {
            throw "Conflicting license notices for $Id"
        }
    } else { Copy-Item -LiteralPath $src -Destination $Destination }
}
Copy-Notice NAudio license.txt "$licenses\NAudio.txt"
Copy-Notice Microsoft.Web.WebView2 LICENSE.txt "$licenses\WebView2.txt"
Copy-Notice Microsoft.Web.WebView2 NOTICE.txt "$licenses\WebView2-Notice.txt"
foreach ($rid in 'win-x86','win-x64') {
    Copy-Notice "Microsoft.NETCore.App.Runtime.$rid" LICENSE.TXT "$licenses\NET.txt"
    Copy-Notice "Microsoft.NETCore.App.Runtime.$rid" THIRD-PARTY-NOTICES.TXT "$licenses\THIRD-PARTY-NOTICES.TXT"
    Copy-Notice "Microsoft.WindowsDesktop.App.Runtime.$rid" LICENSE "$licenses\WindowsDesktop.txt"
}
foreach ($file in 'Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll') {
    $original=Get-PackageFile Microsoft.Windows.SDK.NET.Ref "lib\net8.0\$file"
    if ((Get-FileHash -LiteralPath "$Output\$file").Hash -ne (Get-FileHash -LiteralPath $original).Hash) {
        throw "Check Windows SDK projection $file"
    }
}
Copy-Item -LiteralPath "$PSScriptRoot\CsWinRT-LICENSE.txt" -Destination "$licenses\CsWinRT.txt"
Copy-Item -LiteralPath "$PSScriptRoot\Windows-components.txt" -Destination $licenses
if (Test-Path "$Output\analysis") {
    $extra="$Output\analysis\licenses"
    Copy-Notice Microsoft.ML.OnnxRuntime.Managed LICENSE.txt "$extra\ONNX-Runtime.txt"
    Copy-Notice Microsoft.ML.OnnxRuntime.Managed ThirdPartyNotices.txt "$extra\ONNX-ThirdPartyNotices.txt"
    Copy-Notice System.Numerics.Tensors LICENSE.TXT "$extra\Tensors.txt"
    Copy-Notice System.Numerics.Tensors THIRD-PARTY-NOTICES.TXT "$extra\Tensors-Notices.txt"
}
$versions['libFLAC']='1.5.0'
$versions.Keys | Sort-Object | ForEach-Object { "$_ $($versions[$_])" } |
    Set-Content -LiteralPath "$licenses\components.txt" -Encoding ASCII
