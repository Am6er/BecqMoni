# П111 (M13): опора Geant4 по тормозному в слое — g4brem по связкам (вещество/толщина/энергия/угол).
# Пороги: e- range cut 1 мм (как у арбитра стенда), гамма 0.001 мм (порог ~1 кэВ), счёт квантов k ≥ 5 кэВ (MinKev таблиц слоя).
# Выход: D:\BqMoni_Claude\p111\g4brem\out\<name>.log, коды — codes_g4brem.txt.
param([int]$N = 100000, [string]$Only = '')
$helper = Join-Path $PSScriptRoot 'ArchiveRunReceipt.ps1'
if (![IO.File]::Exists($helper)) { $helper = Join-Path (Split-Path -Parent $PSScriptRoot) 'ArchiveRunReceipt.ps1' }
. $helper
$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = 'D:\BqMoni_Claude\p111'
$cwd = (Get-Location).ProviderPath
$out = Join-Path $root 'g4brem\out'
[IO.Directory]::CreateDirectory($out) | Out-Null
$codes = Join-Path $root 'codes_g4brem.txt'
$batch = Join-Path $root 'g4brem\run_g4brem.bat'
$culture = [Globalization.CultureInfo]::InvariantCulture
# name; material; slab_mm (0 = толстая 2 см); layer2; layer2_mm; angles
$configs = @(
    @('ptfe20',  'G4_TEFLON', 0,   '-',     0,   @(0)),
    @('al20',    'G4_Al',     0,   '-',     0,   @(0)),
    @('ptfe1',   'G4_TEFLON', 1.0, '-',     0,   @(0,45,70)),
    @('ptfe03',  'G4_TEFLON', 0.3, '-',     0,   @(0)),
    @('al1',     'G4_Al',     1.0, '-',     0,   @(0)),
    @('rc103',   'G4_TEFLON', 1.0, 'G4_Al', 1.0, @(0,45,70))
)
$energies = @(100,300,500,1000,2000)

function Find-G4BremExecutable {
    param([string]$Launcher)
    $lines = [IO.File]::ReadAllLines($Launcher)
    $commands = @($lines | Where-Object { $_.Trim() -and $_ -notmatch '^\s*(?:@?rem(?:\s|$)|::)' })
    if ($commands.Count -eq 0) { return }
    for ($i = 0; $i -lt $commands.Count - 1; $i++) {
        if ($commands[$i] -notmatch '^\s*@?(?:echo\s+off|setlocal|set\s+"(?:G4\w+|PATH)=[^"&|<>]*")\s*$') { return }
    }
    if ($commands[-1] -match '^\s*@?"([A-Za-z]:\\[^"%]+\\g4brem\.exe)"\s+%\*\s*$') {
        return $Matches[1]
    }
}

function Test-G4BremStage {
    param([string]$Path,[string[]]$Arguments)
    $content = [IO.File]::ReadAllText($Path)
    $setup = [regex]::Matches($content,'(?m)^SETUP (?<options>[^\r\n]+)\r?$')
    $section = [regex]::Matches($content,
        '(?m)^BREM (?<materials>\S+)[ \t]+(?<options>[^\r\n]+)\r?\nHIST all(?<all>(?:[ \t]+\S+){15})[ \t]*\r?\nHIST prim(?<prim>(?:[ \t]+\S+){15})[ \t]*\r?\nHIST esc(?<esc>(?:[ \t]+\S+){15})[ \t]*\r?$')
    if ($setup.Count -ne 1 -or $section.Count -ne 1 -or [regex]::Matches($content,'(?m)^BREM ').Count -ne 1) { return $false }
    $s = @{}
    $b = @{}
    foreach ($pair in [regex]::Matches($setup[0].Groups['options'].Value,'(\w+)=(\S+)')) { $s[$pair.Groups[1].Value] = $pair.Groups[2].Value }
    foreach ($pair in [regex]::Matches($section[0].Groups['options'].Value,'(\w+)=(\S+)')) { $b[$pair.Groups[1].Value] = $pair.Groups[2].Value }
    $material = if ($Arguments[7] -eq '-') { $Arguments[0] } else { "$($Arguments[0])+$($Arguments[7])" }
    if ($section[0].Groups['materials'].Value -cne $material -or
        $s['material'] -cne $Arguments[0] -or $s['layer2'] -cne $Arguments[7]) { return $false }
    $expectedNumbers = [ordered]@{T=1; N=2; cut_e=3; seed=4; slab_mm=5; angle=6; layer2_mm=8; cut_g=9; kmin=10}
    foreach ($field in $expectedNumbers.Keys) {
        if (!$s.Contains($field) -or
            [double]::Parse($s[$field],$culture) -ne [double]::Parse($Arguments[$expectedNumbers[$field]],$culture)) { return $false }
    }
    foreach ($field in @('T','N','slab_mm','angle','kmin')) {
        if (!$b.Contains($field) -or
            [double]::Parse($b[$field],$culture) -ne [double]::Parse($Arguments[$expectedNumbers[$field]],$culture)) { return $false }
    }
    foreach ($field in @('brem_all','brem_prim','brem_E','brem_E_prim','fwd','back',
                         'esc_fwd','esc_back','esc_E','path_prim','path_all','eta')) {
        if (!$b.Contains($field)) { return $false }
        $value = [double]::Parse($b[$field],$culture)
        if ([double]::IsNaN($value) -or [double]::IsInfinity($value) -or $value -lt 0) { return $false }
    }
    foreach ($kind in @('all','prim','esc')) {
        foreach ($bin in $section[0].Groups[$kind].Value.Trim() -split '\s+') {
            $count = [double]::Parse($bin,$culture)
            if ([double]::IsNaN($count) -or [double]::IsInfinity($count) -or $count -lt 0) { return $false }
        }
    }
    return $true
}

$overall = 0
$executable = if ([IO.File]::Exists($batch)) { Find-G4BremExecutable $batch }
foreach ($c in $configs) {
    $name = $c[0]
    if ($Only -ne '' -and $name -ne $Only) { continue }
    foreach ($ang in $c[5]) {
        foreach ($e in $energies) {
            $tag = "$($name)_$($e)_a$ang"
            $final = Join-Path $out "$tag.log"
            $receipt = "$final.receipt.json"
            $argv = @($c[1],"$e","$N",'1.0','20260919',"$($c[2])","$ang",$c[3],"$($c[4])",'0.001','5')
            $t0 = Get-Date
            $stage = $null
            $code = 1
            try {
                $inputs = @{launcher=$batch}
                $kind = 'P111/g4brem'
                if ($executable) {
                    $inputs['executable'] = $executable
                } else {
                    $kind += '/uncached'
                }
                $id = New-ArchiveRunIdentity -Kind $kind -WorkingDirectory $cwd -Arguments $argv -Inputs $inputs
                if ($executable -and (Test-ArchiveRunReceipt $receipt $id @($final))) {
                    "g4brem $tag SKIP (receipt)" | Out-File -Append -LiteralPath $codes
                    continue
                }
                $stage = New-ArchiveRunStagePath $final
                $global:LASTEXITCODE = 1
                & cmd.exe /c "$batch $($argv -join ' ')" 2>&1 | Out-File -Encoding utf8 -LiteralPath $stage -ErrorAction Stop
                $code = $global:LASTEXITCODE
                if ($code -eq 0) {
                    if (!(Test-G4BremStage $stage $argv)) { throw 'Incomplete g4brem output.' }
                    Publish-ArchiveRunReceipt $receipt $id @($final) @($stage)
                }
            } catch {
                $code = 1
                Write-Warning "g4brem $tag $($_.Exception.Message)" -WarningAction Continue
            } finally {
                if ($stage) {
                    try { [IO.File]::Delete($stage) }
                    catch { Write-Warning "Could not remove staged G4brem report $stage" -WarningAction Continue }
                }
            }
            "g4brem $tag code=$code N=$N $(Get-Date -Format 'HH:mm:ss') dt=$([int]((Get-Date)-$t0).TotalSeconds)s" | Out-File -Append -LiteralPath $codes
            if ($overall -eq 0 -and $code -ne 0) { $overall = $code }
        }
    }
}
if ($overall -eq 0) { "done g4brem $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append -LiteralPath $codes }
exit $overall