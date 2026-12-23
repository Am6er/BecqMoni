param([Parameter(Mandatory)][string]$Work,
    [ValidateSet('control','trial')][string]$Build,
    [ValidateSet('N','A','B','C','D')][string]$Method = 'N',
    [ValidateSet('matrix','curve')][string]$Mode,
    [switch]$Pilot)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../../..").Path
$work = (Resolve-Path $Work).Path
if (!$work.StartsWith('D:\BqMoni_Claude\') -or ($Build -eq 'control' -and $Method -ne 'N')) {throw $work}
$bin = "$work/$Build/bin"
$wd = [IO.Path]::GetFullPath("$work/$Build/analysis-wd")
$probes = if ($Build -eq "control") { "$work/probes" } else { "$work/trial-probes" }
$tag = "$Build-$Method-$Mode"
$keys = @(Get-Content "$root/tools/CORPUS/corpus/mini.csv" | Where-Object {$_ -and ! $_.StartsWith('#')} |
    ConvertFrom-Csv | Where-Object {$_.part -eq 'known' -and $_.spectrum -notmatch '^ASN16_Cs137'} |
    ForEach-Object {$_.spectrum})
if ($Pilot) { $keys = @('AS80_Cs137_0cm', 'G1S16_Eu152_P5'); $tag += '-pilot' }
if (!$keys.Count -or ($keys -match '^ASN16_Cs137')) {throw 'Selection'}
$out = [IO.Path]::GetFullPath("$work/$tag")
if (Test-Path $out) {throw "Existing run $out"}
if (!(Test-Path $wd)) {
    . "$root/tools/CORPUS/scripts/appwd_plan.ps1"
    $plan = New-AppWdPlanOrDie -Repo $root -Bin $bin -Wd $wd -ProbeBuild $probes
    $null = Invoke-AppWdPlan -Plan $plan
    $bad = Invoke-AppWdGuard -Plan $plan -Building
    if ($bad) { throw "Workspace guard failed: $bad" }
    Write-AppWdStamp -Plan $plan -Files $plan.Pairs.Count
}
$extra = @("--only=$($keys -join ',')", '--part=known')
if ($Mode -eq 'curve') { $extra += '--no-matrix' }
$env:BQ_REAL_ARM = $Method
$env:BQ_REAL_FULL = if ($Mode -eq 'matrix') {'1'} else {'0'}
$env:BQ_REAL_TRACE = "$work/$tag.tsv"
if (Test-Path $env:BQ_REAL_TRACE) {throw 'Existing trace'}
Push-Location $root
try {
    & "$root/tools/CORPUS/scripts/run_appwd.ps1" -Out $out -Bin $bin -Wd $wd -ProbeBuild $probes -Extra $extra
    if ($LASTEXITCODE) {throw "corpus $LASTEXITCODE"}
    $runs = @(Get-ChildItem "$out/*_spline_runs.csv"|Import-Csv)
    if ($runs.Count -ne $keys.Count -or (Compare-Object $runs.spectrum $keys) -or ($runs | Where-Object error)) {
        $runs | Where-Object error | Format-Table spectrum,error
        throw 'Missing or refused input'
    }
    if ($Build -eq 'trial' -and @(Get-Content $env:BQ_REAL_TRACE|Where-Object {$_ -match '^R\s'}).Count -ne $keys.Count) { throw 'Trace count' }
} finally {Pop-Location; Remove-Item Env:BQ_REAL_ARM,Env:BQ_REAL_FULL,Env:BQ_REAL_TRACE -ErrorAction Ignore}
