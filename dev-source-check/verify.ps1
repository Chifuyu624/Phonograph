# SPDX-License-Identifier: GPL-3.0-only
#requires -Version 7.0
# Run after generating the deterministic fixtures. No playback or personal index.
param(
    [Parameter(Mandatory)] [string]$Exe
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$fixtures = Join-Path $root '.work\sourcecheck-fixtures'
$work = Join-Path $root '.work\sourcecheck-autotest'
$exePath = (Resolve-Path -LiteralPath $Exe).Path
$manifest = Join-Path $fixtures 'truth.json'
if (!(Test-Path -LiteralPath $manifest)) { throw 'Run python -B dev-source-check/fixtures/generate.py first.' }
$cases = (Get-Content -LiteralPath $manifest -Raw -Encoding utf8 | ConvertFrom-Json).cases
$null = New-Item -ItemType Directory -Path $work -Force
$checks = 0

function Test-SourceCondition([bool]$Valid, [string]$What) {
    if (!$Valid) { throw "SourceCheck regression failed — $What" }
    $script:checks++
}

function Invoke-SourceCli([string[]]$Arguments) {
    $lines = & $exePath @Arguments
    if ($LASTEXITCODE) { throw "SourceCheck exited $LASTEXITCODE ($($Arguments[0]))" }
    $lines -join [Environment]::NewLine
}

function Invoke-SourceReport([string]$Name, [string[]]$Arguments, [int]$Reused) {
    $dest = Join-Path $work "$Name.html"
    $log = Invoke-SourceCli ($Arguments + @('--out', $dest, '--json'))
    Test-SourceCondition ($log -match "(?m)复用\s+$Reused\s*$") "$Name cache hits = $Reused"
    $data = [IO.File]::ReadAllText((Join-Path $work "$Name.json"))
    $html = [IO.File]::ReadAllText($dest)
    $match = [regex]::Match($html, '(?s)<script id="report-data" type="application/json">(.*?)</script>')
    Test-SourceCondition ($match.Success -and $match.Groups[1].Value -ceq $data) "$Name page contains the same safe JSON"
    Test-SourceCondition ($html -notmatch '(?i)sourcecheck-fixtures|sourcecheck-autotest|[a-z]:\\+Users\\+|__REPORT_JSON__') "$Name no source paths"
    return ($data | ConvertFrom-Json).tracks
}

function Test-SourceComparison([string]$Left, [string]$Right, [bool]$Aligned) {
    $a = Join-Path $fixtures $Left
    $b = Join-Path $fixtures $Right
    $text = Invoke-SourceCli @('--compare', $a, $b)
    $result = $text | ConvertFrom-Json
    Test-SourceCondition ($result.文件甲 -eq $Left -and $result.文件乙 -eq $Right -and $text -notmatch 'sourcecheck-fixtures') "comparison inputs $Left / $Right"
    if ($Aligned) {
        Test-SourceCondition ($result.有效片段数 -ge 3 -and $null -ne $result.偏移中位数毫秒 -and
            [Math]::Abs($result.偏移中位数毫秒) -lt 0.25 -and [Math]::Abs($result.电平差中位数dB) -lt 0.25 -and
            @($result.已对齐片段 | Where-Object { $_.相关系数 -lt 0.98 }).Count -eq 0) "align $Left / $Right"
    } else {
        Test-SourceCondition ($result.有效片段数 -lt 3 -and $null -eq $result.偏移中位数毫秒 -and $null -eq $result.电平差中位数dB) "ambiguous $Left / $Right"
    }
}

$priorRoot = $env:DOTNET_ROOT
$priorLanguage = $env:PHONOGRAPH_UI_LANGUAGE
try {
    $env:PHONOGRAPH_UI_LANGUAGE = 'zh-CN'
    $sdk = Join-Path $root '.work\dotnet10'
    if (Test-Path -LiteralPath $sdk) { $env:DOTNET_ROOT = $sdk }
    $tracks = @(Invoke-SourceReport 'fixtures' @('--folder', $fixtures, '--refresh') 0)
    Test-SourceCondition ($cases.Count -eq 20 -and $tracks.Count -eq $cases.Count) 'all manifest entries represented'
    $byFile = @{}
    foreach ($t in $tracks) { $byFile.Add($t.file, $t) }
    foreach ($case in $cases) {
        $t = $byFile[$case.file]
        $file = $case.file
        Test-SourceCondition ($null -ne $t) "entry $file"
        if ($case.role -eq 'invalid') {
            Test-SourceCondition ($t.status -eq 'error' -and !$t.windows.Count -and !$t.padding -and !$t.cutoff) "reject $file"
            continue
        }
        Test-SourceCondition ($t.rate -eq $case.rate -and $t.channels -eq 2 -and [Math]::Abs($t.duration - $case.seconds) -lt 0.01) "source spec $file"
        $padding = if ($case.padded) { 8 } else { 0 }
        Test-SourceCondition ($t.padding -eq $padding) "verified zero bits $file"
        if ($case.seconds -ge 1) {
            # DSF uses 72 slices unless truncated by the 10 s fixture's 43 full windows.
            $expected = if($file.EndsWith('.dsf')){43}else{36}
            Test-SourceCondition ($t.windows.Count -eq $expected -and $t.spectrum.Count -gt 0 -and
                @($t.windows | Where-Object { $_.time -lt 0 -or $_.time -gt $t.duration -or $_.db.Count -ne $t.spectrum.Count }).Count -eq 0) "window geometry $file"
        }
        switch ($case.role) {
            'wide' { Test-SourceCondition ($t.status -eq 'clear' -and !$t.cutoff) "broadband incl. opposite phase $file" }
            'padding' { Test-SourceCondition ($t.status -eq 'review' -and !$t.cutoff) "padding without resampling $file" }
            'dither' { Test-SourceCondition (!$t.cutoff -and $t.status -ne 'review') 'dither defeats exact padding inference' }
            'rolloff' { Test-SourceCondition (!$t.cutoff -and $t.status -eq 'uncertain') 'smooth roll-off is inconclusive' }
            'inconclusive' { Test-SourceCondition ($t.status -eq 'uncertain' -and !$t.cutoff) "silent, tonal or short $file" }
            { $_ -in 'upsample','lowpass' } {
                # Same-rate steep filtering and resampling can produce similar edges.
                Test-SourceCondition ($t.status -eq 'review' -and [Math]::Abs($t.cutoff - $case.nominalEdgeHz) -lt 1300) "band edge $file"
            }
            { $_ -in 'lossy','lossyUpsampled' } {
                Test-SourceCondition ($t.status -eq 'review' -and $t.cutoff -ge 14000 -and $t.cutoff -lt 18000) "lossy band limit $file"
            }
            { $_ -in 'dsdNarrow','dsdWide' } {
                Test-SourceCondition ($t.format -eq 'DSD128' -and $t.bits -eq 1 -and $t.spectrum.Count * $t.binHz -ge 90000) "wide probe $file"
                $difference = $t.spectrum[[int](30000/$t.binHz)] - $t.spectrum[[int](18000/$t.binHz)]
                if ($case.bitOrder -eq 1) {
                    Test-SourceCondition ($difference -lt -26 -and $t.cutoff -ge 20000 -and $t.cutoff -lt 22500 -and $t.status -eq 'review') 'LSB-first narrow DSD'
                } else {
                    Test-SourceCondition ($case.bitOrder -eq 8 -and [Math]::Abs($difference) -lt 8 -and !$t.cutoff -and $t.status -eq 'uncertain') 'MSB-first wide DSD is not proof of provenance'
                }
            }
            default { throw "Unknown fixture role $($case.role)" }
        }
    }
    Write-Output "PASS 20 deterministic fixtures, including negative controls and damaged DSF"

    $cached = @(Invoke-SourceReport 'warm' @('--folder', $fixtures) 19)
    Test-SourceCondition (($cached | ConvertTo-Json -Compress -Depth 8) -ceq ($tracks | ConvertTo-Json -Compress -Depth 8)) 'cached analysis matches cold scan'
    $original = $byFile['dsd128narrow.dsf']
    foreach ($locale in 'en','zh-TW','ja','ko') {
        $env:PHONOGRAPH_UI_LANGUAGE = $locale
        $localized = Invoke-SourceReport "language-$locale" @((Join-Path $fixtures $original.file)) 1
        Test-SourceCondition ($localized.language -ceq $locale -and $localized.notes[0] -cne $original.notes[0]) "translated DSD evidence in $locale"
        Test-SourceCondition ($localized.status -ceq $original.status -and $localized.cutoff -eq $original.cutoff -and
            ($localized.spectrum -join ',') -ceq ($original.spectrum -join ',')) "unchanged spectrum and decision in $locale"
    }
    $env:PHONOGRAPH_UI_LANGUAGE = 'zh-CN'
    Write-Output 'PASS cached DSD evidence in all five languages'
    $dsd = @(Invoke-SourceReport 'dsd' @('--folder', $fixtures, '--dsd') 3)
    Test-SourceCondition ($dsd.Count -eq 4 -and !($dsd.file -notlike '*.dsf')) 'DSD filter retains corrupt DSF, excludes PCM'

    # Make just the final right-channel low bit nonzero outside every FFT sample.
    # This file is always a private copy, never one of the reference fixtures.
    $bytes = [IO.File]::ReadAllBytes((Join-Path $fixtures 'wide16p24.wav'))
    Test-SourceCondition ([Text.Encoding]::ASCII.GetString($bytes,36,4) -ceq 'data' -and $bytes[-3] -eq 0) 'packed PCM24 test vector layout'
    $copy = Join-Path $work '末帧 对照.wav'
    [IO.File]::WriteAllBytes($copy, $bytes)
    $before = (Get-Item -LiteralPath $copy).LastWriteTimeUtc
    $allZero = Invoke-SourceReport 'padding' @($copy,'--refresh') 0
    Test-SourceCondition ($allZero.padding -eq 8) 'all frames padded'
    $bytes[-3] = 1
    [IO.File]::WriteAllBytes($copy, $bytes)
    [IO.File]::SetLastWriteTimeUtc($copy, $before.AddSeconds(3))
    $lastBit = Invoke-SourceReport 'last-bit' @($copy) 0
    Test-SourceCondition ($lastBit.padding -eq 0) 'mtime invalidation and full-file padding check'
    $fewer = Invoke-SourceReport 'fewer' @($copy,'--windows','6') 0
    Test-SourceCondition ($fewer.windows.Count -eq 6) 'window count invalidates cache'

    $index = Join-Path $work 'mock-index.json'
    $title = '谱形 </script> & "宽频"'
    $entry = @{Path=$copy; Title=$title; Artist='测试艺术家'; Album='本地样本'}
    @{Tracks=@($entry,$entry)} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $index -Encoding utf8
    $mock = @(Invoke-SourceReport 'mock' @('--index',$index) 1)
    Test-SourceCondition ($mock.Count -eq 1 -and $mock[0].title -ceq $title -and $mock[0].artist -ceq $entry.Artist -and $mock[0].album -ceq $entry.Album) 'index de-duplication and title roundtrip'
    Test-SourceCondition (![IO.File]::ReadAllText((Join-Path $work 'mock.json')).Contains('<')) 'escaped end tag in embedded metadata'
    Write-Output 'PASS cache, invalidation, final low bit, DSD filter and escaped metadata'

    Test-SourceComparison 'wide96.wav' 'wide96.wav' $true
    Test-SourceComparison 'wide16p24.wav' 'wide16p24.flac' $true
    Test-SourceComparison 'mp3toWave.wav' 'mp3to96.wav' $true
    Test-SourceComparison 'dsd128narrow.dsf' 'up441to96.wav' $true
    Test-SourceComparison 'wide96.wav' 'up441to96.wav' $false
    Test-SourceComparison 'silence.wav' 'silence.wav' $false
    Write-Output "PASS six alignment pairs. $checks assertions total. These fixtures do not measure real-world accuracy."
} finally {
    $env:DOTNET_ROOT = $priorRoot
    $env:PHONOGRAPH_UI_LANGUAGE = $priorLanguage
}
