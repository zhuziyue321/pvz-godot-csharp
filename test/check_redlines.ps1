#requires -Version 5.1
<#
    Static red-line check for src/*.cs (no Godot run needed).

        powershell -ExecutionPolicy Bypass -File test/check_redlines.ps1

    Fails when:
      1. a file under src/ calls GD.Load / GD.Print / GD.PrintErr / ChangeSceneToFile
         outside the whitelist (Log.cs / GlobalUtils.cs / AssetRegistry.cs).

    Reports (does not fail yet):
      2. bare "pvz: id literals in business code (exempt: *Def.cs / *Data.cs /
         *Registry.cs / *Rules.cs / anything under levels/ or mods/ or pak/).

    Output ends with result=PASS or result=FAIL so CI can grep it.

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
$ErrorActionPreference = 'Stop'

$project = Split-Path $PSScriptRoot -Parent
$src = Join-Path $project 'src'

$allowNames = @('Log.cs', 'GlobalUtils.cs', 'AssetRegistry.cs')
$forbidden = @(
    @{ Name = 'GD.Load'; Pattern = 'GD\.Load\(' },
    @{ Name = 'GD.Print'; Pattern = 'GD\.Print' },
    @{ Name = 'ChangeSceneToFile'; Pattern = 'ChangeSceneToFile' },
    @{ Name = 'GD.ChangeScene'; Pattern = 'GD\.ChangeScene' }
)

$files = Get-ChildItem -LiteralPath $src -Recurse -Filter *.cs -File
$violations = New-Object System.Collections.Generic.List[string]

foreach ($file in $files) {
    if ($allowNames -contains $file.Name) { continue }
    $lines = Get-Content -LiteralPath $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line.TrimStart().StartsWith('//')) { continue }
        foreach ($rule in $forbidden) {
            if ($line -match $rule.Pattern) {
                $rel = $file.FullName.Substring($project.Length).TrimStart([char]92, [char]47)
                $violations.Add(('{0}:{1} [{2}] {3}' -f $rel, ($i + 1), $rule.Name, $line.Trim()))
            }
        }
    }
}

$pvzCount = 0
foreach ($file in $files) {
    if ($file.Name -match '(Def|Data|Registry|Rules)\.cs$') { continue }
    $rel = $file.FullName.Substring($project.Length)
    if ($rel -match '(\\|\/)(levels|mods|pak)(\\|\/)') { continue }
    $hits = Select-String -LiteralPath $file.FullName -Pattern '"pvz:' -AllMatches
    foreach ($hit in $hits) { $pvzCount += $hit.Matches.Count }
}

Write-Output ('[redlines] files={0} pvz_literals={1}' -f $files.Count, $pvzCount)

if ($violations.Count -gt 0) {
    foreach ($v in $violations) { Write-Output ('[redlines] ' + $v) }
    Write-Output ('[redlines] violations={0}' -f $violations.Count)
    Write-Output 'result=FAIL'
    exit 1
}

Write-Output '[redlines] violations=0'
Write-Output 'result=PASS'
exit 0
