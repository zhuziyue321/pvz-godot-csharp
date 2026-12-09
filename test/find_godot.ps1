#requires -Version 5.1
<#
    Locate the Godot executable. Single source of truth for every .ps1 / .bat
    helper in this repo - do NOT hardcode a machine-specific absolute path again.

    Lookup order (first hit wins):
      1. -Godot '<path>'                (explicit argument, returned as-is)
      2. $env:GODOT / $env:GODOT_BIN / $env:GODOT4
      3. repo-local engine:  <repo>/tools/godot/, <repo>/tools/bin/, <repo>/
      4. repo parent dir:    <repo>/../Godot*.exe   (engine kept next to the repo)
      5. PATH:               godot / godot4 / godot.exe / godot4.exe
      6. common installs:    %LOCALAPPDATA%\Programs\Godot, %ProgramFiles%\Godot

    Console-wrapper builds (*_console.exe) are skipped on purpose: they only
    forward stdio and are not what CI / the probes expect.

    Usage from another script:
        . (Join-Path $PSScriptRoot 'find_godot.ps1')
        $Godot = Resolve-GodotExe -Explicit $Godot -RepoRoot $project
        if (-not $Godot) { <print the hint, then exit> }

    This file is ASCII-only on purpose (PowerShell 5.1 reads BOM-less scripts as ANSI).
#>

function Get-ProjectEngineVersion {
    ## Read the engine version this project needs from project.godot:
    ##   config/features=PackedStringArray("4.7", "GL Compatibility")
    param([string]$RepoRoot)
    if (-not $RepoRoot) { return '' }
    $f = Join-Path $RepoRoot 'project.godot'
    if (-not (Test-Path -LiteralPath $f)) { return '' }
    $line = Select-String -LiteralPath $f -Pattern 'config/features=' -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $line) { return '' }
    $m = [regex]::Match($line.Line, '"(\d+\.\d+)')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Get-GodotExeInDir {
    ## All usable engine executables in one directory, best candidate first.
    ## Best = file name carries the project's required version ("Godot_v4.7.2.exe"
    ## beats a plain "godot.exe" that may be an older engine sitting next door).
    param([string]$Dir, [string]$RequiredVersion = '')
    if (-not $Dir -or -not (Test-Path -LiteralPath $Dir)) { return @() }
    $found = @(Get-ChildItem -LiteralPath $Dir -Filter '*.exe' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '(?i)^godot.*\.exe$' -and $_.Name -notmatch '(?i)console' } |
        Sort-Object Name |
        ForEach-Object { $_.FullName })
    ## C# projects need the mono build; a mono build also runs GDScript projects,
    ## so prefer it whenever both sit in the same directory.
    if ($found.Count -gt 1) {
        $mono = @($found | Where-Object { (Split-Path $_ -Leaf) -match '(?i)mono' })
        $plain = @($found | Where-Object { (Split-Path $_ -Leaf) -notmatch '(?i)mono' })
        if ($mono.Count -gt 0) { $found = @($mono + $plain) }
    }
    if ($found.Count -le 1 -or -not $RequiredVersion) { return $found }
    $preferred = @($found | Where-Object { (Split-Path $_ -Leaf) -match [regex]::Escape($RequiredVersion) })
    $rest = @($found | Where-Object { (Split-Path $_ -Leaf) -notmatch [regex]::Escape($RequiredVersion) })
    return @($preferred + $rest)
}

function Resolve-GodotExe {
    param(
        [string]$Explicit = '',
        [string]$RepoRoot = ''
    )

    ## 1) explicit argument: trust the caller (they print their own error if it is wrong)
    if ($Explicit) { return $Explicit }

    ## 2) environment variables
    foreach ($v in @($env:GODOT, $env:GODOT_BIN, $env:GODOT4)) {
        if ($v -and (Test-Path -LiteralPath $v -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $v).Path
        }
    }

    if (-not $RepoRoot) {
        ## Dot-sourced from <repo>/test/, so the repo root is the parent of this file's dir.
        $RepoRoot = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
    }
    $need = Get-ProjectEngineVersion -RepoRoot $RepoRoot

    ## 3) engine shipped inside the repo (tools/godot/ is gitignored - drop the
    ##    official executable there and nothing outside the working dir is needed)
    ## ⚠️ 必须用 @(...) 包住：函数只找到 1 个时 PowerShell 会把单元素数组**摊平**成
    ## 字符串返回，后面 $hit[0] 就变成取首字母（实测返回 "C"，调用方报 Godot 找不到）。
    foreach ($d in @((Join-Path $RepoRoot 'tools\godot'), (Join-Path $RepoRoot 'tools\bin'), $RepoRoot)) {
        $hit = @(Get-GodotExeInDir -Dir $d -RequiredVersion $need)
        if ($hit.Count -gt 0) { return $hit[0] }
    }

    ## 4) engine kept next to the repo folder (flat, or unpacked into a
    ##    versioned subfolder such as Godot_v4.7.2-stable_mono_win64/)
    $parent = Split-Path -Parent $RepoRoot
    if ($parent) {
        $candidates = @()
        $candidates += @(Get-GodotExeInDir -Dir $parent -RequiredVersion $need)
        foreach ($sub in @(Get-ChildItem -LiteralPath $parent -Directory -ErrorAction SilentlyContinue | Sort-Object Name)) {
            $candidates += @(Get-GodotExeInDir -Dir $sub.FullName -RequiredVersion $need)
        }
        ## mono wins across the whole scope: it is the only engine that can load C#
        $mono = @($candidates | Where-Object { (Split-Path $_ -Leaf) -match '(?i)mono' })
        if ($mono.Count -gt 0) { return $mono[0] }
        if ($candidates.Count -gt 0) { return $candidates[0] }
    }

    ## 5) PATH
    foreach ($name in @('godot.exe', 'godot4.exe', 'godot', 'godot4')) {
        $cmd = Get-Command $name -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($cmd -and $cmd.Source -and $cmd.Source -notmatch '(?i)console') { return $cmd.Source }
    }

    ## 6) common install locations
    $roots = @()
    if ($env:LOCALAPPDATA) { $roots += (Join-Path $env:LOCALAPPDATA 'Programs\Godot') }
    if ($env:ProgramFiles) { $roots += (Join-Path $env:ProgramFiles 'Godot') }
    if (${env:ProgramFiles(x86)}) { $roots += (Join-Path ${env:ProgramFiles(x86)} 'Godot') }
    foreach ($r in $roots) {
        $hit = @(Get-GodotExeInDir -Dir $r)
        if ($hit.Count -gt 0) { return $hit[0] }
    }

    return $null
}

## One shared hint text so every script fails the same way.
function Write-GodotNotFoundHint {
    param([string]$Tag = 'godot')
    Write-Host ('[{0}] Godot executable not found.' -f $Tag) -ForegroundColor Red
    Write-Host ('[{0}] fix it in any of these ways:' -f $Tag) -ForegroundColor Red
    Write-Host ('[{0}]   a) pass -Godot "<path to godot exe>"' -f $Tag) -ForegroundColor Red
    Write-Host ('[{0}]   b) set GODOT=<path>   (this shell, or setx GODOT <path>)' -f $Tag) -ForegroundColor Red
    Write-Host ('[{0}]   c) put the engine in tools/godot/ inside the repo (gitignored)' -f $Tag) -ForegroundColor Red
    Write-Host ('[{0}]   d) add it to PATH' -f $Tag) -ForegroundColor Red
}

## Run directly (not dot-sourced) -> print the resolved path on stdout, so the
## .bat helpers reuse this exact lookup instead of keeping a second copy:
##   for /f "usebackq delims=" %%G in (`powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0find_godot.ps1"`) do set "GODOT=%%G"
## Exit code 1 when nothing is found (stdout stays empty).
if ($MyInvocation.InvocationName -ne '.') {
    $repo = Split-Path -Parent $PSScriptRoot
    if (-not $repo) { $repo = Split-Path -Parent (Split-Path -Parent $PSCommandPath) }
    $exe = Resolve-GodotExe -RepoRoot $repo
    if ($exe) {
        Write-Output $exe
        exit 0
    }
    exit 1
}
