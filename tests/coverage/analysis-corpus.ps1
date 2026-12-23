# Isolated T271 corpus subset. An existing workspace must pass run_appwd's guards.
param(
    [Parameter(Mandatory)][string]$Bin,
    [Parameter(Mandatory)][string]$Wd,
    [Parameter(Mandatory)][string]$ProbeBuild,
    [Parameter(Mandatory)][string]$Out,
    [switch]$RequirePassport,
    [switch]$SkipAsn16Cs137
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$workRoot = [IO.Path]::GetFullPath('D:/BqMoni_Claude') + [IO.Path]::DirectorySeparatorChar
foreach ($p in @($Bin, $Wd, $ProbeBuild, $Out)) {
    if (-not ([IO.Path]::GetFullPath($p).StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase))) {
        throw "Workspace must be inside D:/BqMoni_Claude: $p"
    }
    for ($dir = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($p)); $null -ne $dir; $dir = $dir.Parent) {
        if ($dir.Exists -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Linked workspace path: $($dir.FullName)"
        }
    }
}
$Bin = [IO.Path]::GetFullPath($Bin)
$Wd = [IO.Path]::GetFullPath($Wd)
$ProbeBuild = [IO.Path]::GetFullPath($ProbeBuild)
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Output already exists: $Out" }
if (!(Test-Path -LiteralPath $Wd)) {
    . "$root/tools/CORPUS/scripts/appwd_plan.ps1"
    $plan = New-AppWdPlanOrDie -Repo $root -Bin $Bin -Wd $Wd -ProbeBuild $ProbeBuild
    $prefix = $Wd.TrimEnd('\') + '\'
    foreach ($p in @($plan.Pairs | ForEach-Object { $_.Dst }) + @($plan.Exclusive | ForEach-Object { $_.Dir })) {
        if (-not ([IO.Path]::GetFullPath($p).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase))) {
            throw "Outside test workspace: $p"
        }
    }
    $null = Invoke-AppWdPlan -Plan $plan
    $bad = Invoke-AppWdGuard -Plan $plan -Building
    if ($bad) { throw "Workspace guard failed: $bad" }
    Write-AppWdStamp -Plan $plan -Files $plan.Pairs.Count
}
$keys = @(
    'ASN16_Cs137','ASN16_Lu176','AS80_Lu176','G1S16_Cs137_P25','G1S24_Co60_P5','G1S24_Ba133_P5',
    'AS80_Th232WT20','RC103_Th232WT20','ASN16_Th232_Am241','ASN16_Charoite','ASN16_UGlass','ASN16_Am241'
)
$noGeometry = $keys[8..11]
if ($SkipAsn16Cs137) {
    $keys = @($keys | Where-Object { $_ -ne 'ASN16_Cs137' })
    Write-Output 'Excluded before analysis and scoring: ASN16_Cs137 (awaiting new measurement)'
}
$only = $keys -join ','
Push-Location $root
try {
    & "$root/tools/CORPUS/scripts/run_appwd.ps1" -Out $Out -Bin $Bin -Wd $Wd -ProbeBuild $ProbeBuild -Extra @("--only=$only")
    if ($LASTEXITCODE) { throw "Corpus probe failed: $LASTEXITCODE" }
    $runs = @(Get-ChildItem -LiteralPath $Out -Filter '*_spline_runs.csv' -File | Import-Csv)
    if ($runs.Count -ne $keys.Count -or @(Compare-Object $keys @($runs.spectrum)).Count) {
        throw 'Missing or duplicate corpus rows'
    }
    $unexpected = @($runs | Where-Object { $_.error -and
        -not ($_.part -eq 'unknown' -and $_.error -like 'нет геометрии*') })
    if ($unexpected.Count) { throw "Unexpected errors: $($unexpected.spectrum -join ',')" }
    $refused = @($runs | Where-Object { $_.error -like 'нет геометрии*' })
    Write-Output "Unknown geometry refusals: $($refused.Count) [$($refused.spectrum -join ',')]"
    if ($refused.Count -ne 4 -or @(Compare-Object $noGeometry @($refused.spectrum)).Count) {
        throw 'Unexpected geometry gate results'
    }
    $passportFailures = 0
    foreach ($part in @('known','unknown')) {
        $done = @($runs | Where-Object { $_.part -eq $part -and -not $_.error })
        if (-not $done.Count) { throw "No analyzed rows for $part" }
        $subset = $done.spectrum -join ','
        Write-Output "Scoring analyzed $part rows: $($done.Count)"
        $score = & python "$root/tools/pie/score.py" --mode=spline "--out-dir=$Out" "--part=$part" --members "--only=$subset"
        $score | Tee-Object -FilePath (Join-Path $Out "score-$part.log")
        if ($LASTEXITCODE) { throw "Scoring $part failed: $LASTEXITCODE" }
        $summary = @($score -match '^итого\s+')
        if ($summary.Count -ne 1 -or $summary[0] -notmatch "^итого\s+$($done.Count)\s+100%\s+0\s+0\s+\(\+0 комнатных\)" -or
            @($score -match "^\s+СОСТАВА НЕТ ВОВСЕ у 0 из $($done.Count):").Count -ne 1 -or
            @($score -match '^\s+ПРОМАХОВ 0:').Count -ne 1) {
            throw "Check $part identities (FP/FN or unknown score format)"
        }
        if ($part -eq 'known') {
            $passport = @($score -match '^ПАСПОРТ ')
            $expected = if ($SkipAsn16Cs137) { 3 } else { 4 }
            if ($passport.Count -ne 1 -or $passport[0] -notmatch "у $expected нуклидо-спектров, вне порога .* — (\d+)") {
                throw "Expected $expected independent passport comparisons"
            }
            $passportFailures = [int]$Matches[1]
            if ($passportFailures -and ($SkipAsn16Cs137 -or $passportFailures -ne 1 -or
                @($score -match '^\s+ASN16_Cs137\s+Cs-137\s+.*ВНЕ ПОРОГА').Count -ne 1)) {
                throw 'New passport discrepancy. See score-known.log'
            }
        }
    }
    if ($passportFailures) {
        $message = "Activity outside passport tolerance: $passportFailures of 4. See score-known.log"
        if ($RequirePassport) { throw $message }
        Write-Warning $message
    }
} finally {
    Pop-Location
}
