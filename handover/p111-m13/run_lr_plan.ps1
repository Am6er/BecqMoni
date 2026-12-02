# П111 (M13): наша сторона стенда пластин — LayerReturnProbe --brem (build_p111) по тем же связкам, что g4brem.
# Выход: D:\BqMoni_Claude\p111\lr\<name>.txt, коды — codes_lr.txt.
param([int]$N = 100000,
      [string]$Probe = 'D:\BqMoni_Claude\p111\wt\tools\effmaker\probes\build_p111\LayerReturnProbe.exe',
      [string]$OutDir = 'D:\BqMoni_Claude\p111\lr', [string]$Extra = '', [string]$Only = '')
$helper = Join-Path $PSScriptRoot 'ArchiveRunReceipt.ps1'
if (![IO.File]::Exists($helper)) { $helper = Join-Path (Split-Path -Parent $PSScriptRoot) 'ArchiveRunReceipt.ps1' }
. $helper
$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = 'D:\BqMoni_Claude\p111'
$cwd = (Get-Location).ProviderPath
$Probe = (Resolve-Path -LiteralPath $Probe -ErrorAction Stop).ProviderPath
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
[IO.Directory]::CreateDirectory($OutDir) | Out-Null
$codes = Join-Path $root 'codes_lr.txt'
$probeDir = Split-Path -Parent $Probe
$culture = [Globalization.CultureInfo]::InvariantCulture
$configs = @(
    @('ptfe20', 'slab_ptfe20',      '0'),
    @('al20',   'slab_al20',        '0'),
    @('ptfe1',  'slab_ptfe1',       '0,45,70'),
    @('ptfe03', 'slab_ptfe03',      '0'),
    @('al1',    'slab_al1',         '0'),
    @('rc103',  'RC103_point0_p55', '0,45,70')
)

function Get-LrSettings {
    param([string[]]$Arguments)
    $values = @{}
    foreach ($arg in $Arguments) {
        if ($arg -cmatch '^--(geometry|seed|n|energies|angles|elmix)=(.*)$') {
            $values[$Matches[1]] = $Matches[2]
        }
    }
    return $values
}

function Test-LrStage {
    param([string]$Path, [Collections.IDictionary]$Options)
    $content = [IO.File]::ReadAllText($Path)
    $header = [regex]::Match($content, '(?m)^.*\bN[ \t]*=[ \t]*(?<n>\d+),[^\r\n]*[ \t](?<seed>\d+)\r?$')
    $seed = if ($Options.Contains('seed')) { [uint64]$Options['seed'] } else { [uint64]20260917 }
    if (!$header.Success -or [long]$header.Groups['n'].Value -ne [long]$Options['n'] -or
        [uint64]$header.Groups['seed'].Value -ne $seed) { return $false }
    $blocks = [regex]::Matches($content,
        '(?m)^[ \t]*BREM T=(?<e>\S+) angle=(?<a>\S+) elmix=(?<m>[01])(?:[ \t]+(?<metrics>[^\r\n]*))?\r?\n[ \t]*HIST all(?<hist>(?:[ \t]+\S+){15})[ \t]*\r?$')
    $energies = $Options['energies'].Split(',')
    $angles = $Options['angles'].Split(',')
    $modes = if ($Options['elmix'] -eq 'both') { @('0','1') } else { @($Options['elmix']) }
    if ($blocks.Count -ne $energies.Count * $angles.Count * $modes.Count -or
        $blocks.Count -ne [regex]::Matches($content, '(?m)^[ \t]*BREM ').Count) { return $false }
    $i = 0
    foreach ($energy in $energies) {
        $wantEnergy = [double]::Parse($energy,$culture)
        foreach ($angle in $angles) {
            $wantAngle = [double]::Parse($angle,$culture)
            foreach ($mode in $modes) {
                $block = $blocks[$i++]
                $actualEnergy = [double]::Parse($block.Groups['e'].Value,$culture)
                $actualAngle = [double]::Parse($block.Groups['a'].Value,$culture)
                $energyDelta = [Math]::Abs($actualEnergy - $wantEnergy)
                $angleDelta = [Math]::Abs($actualAngle - $wantAngle)
                if ([double]::IsNaN($energyDelta) -or $energyDelta -gt 0.00051 -or
                    [double]::IsNaN($angleDelta) -or $angleDelta -gt 0.05001 -or
                    $block.Groups['m'].Value -ne $mode) { return $false }
                $metrics = @{}
                foreach ($pair in [regex]::Matches($block.Groups['metrics'].Value, '(\w+)=(\S+)')) {
                    $metrics[$pair.Groups[1].Value] = $pair.Groups[2].Value
                }
                foreach ($field in @('brem_all','brem_E','fwd','back','path','per_g','eta')) {
                    if (!$metrics.Contains($field)) { return $false }
                    $value = [double]::Parse($metrics[$field],$culture)
                    if ([double]::IsNaN($value) -or [double]::IsInfinity($value) -or $value -lt 0) { return $false }
                }
                foreach ($bin in $block.Groups['hist'].Value.Trim() -split '\s+') {
                    $count = [double]::Parse($bin,$culture)
                    if ([double]::IsNaN($count) -or [double]::IsInfinity($count) -or $count -lt 0) { return $false }
                }
            }
        }
    }
    return $true
}

$overall = 0
foreach ($c in $configs) {
    $name = $c[0]
    if ($Only -ne '' -and $name -ne $Only) { continue }
    $t0 = Get-Date
    $final = Join-Path $OutDir "$name.txt"
    $receipt = "$final.receipt.json"
    $argv = @("--geometry=$root\geo\$($c[1]).in",'--energies=100,300,500,1000,2000',"--angles=$($c[2])",
              "--n=$N",'--elmix=1','--brem')
    if ($Extra -ne '') { $argv += $Extra.Split(' ') }
    $settings = Get-LrSettings $argv
    $stage = $null
    $code = 1
    try {
        $geometry = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($settings['geometry'])
        $inputs = @{ probe=$Probe; geometry=$geometry }
        foreach ($dependency in @('BecquerelMonitor.exe','matdb.sqlite','nucdb.sqlite')) {
            $path = Join-Path $probeDir $dependency
            if ([IO.File]::Exists($path)) { $inputs[$dependency] = $path }
        }
        $id = New-ArchiveRunIdentity -Kind 'P111/lr' -WorkingDirectory $cwd -Arguments $argv -Inputs $inputs
        if (Test-ArchiveRunReceipt $receipt $id @($final)) {
            "lr $name SKIP (receipt)" | Out-File -Append -LiteralPath $codes
            continue
        }
        $stage = New-ArchiveRunStagePath $final
        $global:LASTEXITCODE = 1
        & $Probe @argv 2>&1 | Out-File -Encoding utf8 -LiteralPath $stage -ErrorAction Stop
        $code = $global:LASTEXITCODE
        if ($code -eq 0) {
            if (!(Test-LrStage $stage $settings)) { throw 'Incomplete LayerReturnProbe output.' }
            Publish-ArchiveRunReceipt $receipt $id @($final) @($stage)
        }
    } catch {
        $code = 1
        Write-Warning "lr $name $($_.Exception.Message)" -WarningAction Continue
    } finally {
        if ($stage) {
            try { [IO.File]::Delete($stage) }
            catch { Write-Warning "Could not remove staged LR report $stage" -WarningAction Continue }
        }
    }
    "lr $name code=$code N=$N extra=[$Extra] probe=$(Split-Path -Leaf $probeDir) $(Get-Date -Format 'HH:mm:ss') dt=$([int]((Get-Date)-$t0).TotalSeconds)s" | Out-File -Append -LiteralPath $codes
    if ($overall -eq 0 -and $code -ne 0) { $overall = $code }
}
if ($overall -eq 0) { "done lr $OutDir $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append -LiteralPath $codes }
exit $overall