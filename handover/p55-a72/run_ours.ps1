# П55 (A72 оценка): наша сторона — G4RawProbe (сырой отклик, --no-light, бин 1 кэВ), умолчания
# физики 18 (склад), сборка worktree HEAD 343d17a6 -> build_p55_ref. Те же сцены/энергии, что у арбитра.
# -Tag ref: эталон; -Tag var: сборка с рычагом --posend=1 (п. 4) — только узлы с парами.
param([string]$Tag = 'ref')
$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false
$probe = "D:\BqMoni_Claude\p55\wt\tools\effmaker\probes\build_p55_$Tag\G4RawProbe.exe"
$geo = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8\tools\CORPUS\corpus\geometries'
$out = 'D:\BqMoni_Claude\p55\ours'
New-Item -ItemType Directory -Force $out | Out-Null
$codes = "$out\codes_$Tag.txt"
if ($Tag -eq 'ref') {
    $runs = @(
        @{ g = 'RC103_point0';  e = 1460.82;  n = 40000000; k = @() },
        @{ g = 'ASN16_lu_side'; e = 1460.82;  n = 8000000;  k = @() },
        @{ g = 'AS80_point0';   e = 1460.82;  n = 4000000;  k = @() },
        @{ g = 'AS80_th_disk';  e = 2614.511; n = 8000000;  k = @() },
        @{ g = 'RC103_point0';  e = 661.657;  n = 40000000; k = @() },
        @{ g = 'ASN16_lu_side'; e = 661.657;  n = 8000000;  k = @() },
        @{ g = 'AS80_point0';   e = 661.657;  n = 4000000;  k = @() },
        @{ g = 'RC103_point0';  e = 59.541;   n = 40000000; k = @() },
        @{ g = 'ASN16_lu_side'; e = 59.541;   n = 8000000;  k = @() },
        @{ g = 'RC103_point0';  e = 2614.511; n = 40000000; k = @() }
    )
} else {
    $runs = @(
        @{ g = 'AS80_th_disk';  e = 2614.511; n = 8000000;  k = @('--posend=0') },
        @{ g = 'AS80_th_disk';  e = 2614.511; n = 8000000;  k = @('--posend=1') },
        @{ g = 'ASN16_lu_side'; e = 2614.511; n = 8000000;  k = @('--posend=0') },
        @{ g = 'ASN16_lu_side'; e = 2614.511; n = 8000000;  k = @('--posend=1') },
        @{ g = 'RC103_point0';  e = 2614.511; n = 40000000; k = @('--posend=0') },
        @{ g = 'RC103_point0';  e = 2614.511; n = 40000000; k = @('--posend=1') },
        @{ g = 'ASN16_lu_side'; e = 1460.82;  n = 8000000;  k = @('--posend=1') }
    )
}
$code = 0
try {
    if (!(Test-Path -LiteralPath $probe -PathType Leaf)) { throw "Missing probe: $probe" }
    $attempt = Join-Path (Join-Path $out '.attempts') ([Guid]::NewGuid().ToString('N'))
    $previous = Join-Path $attempt 'previous'
    New-Item -ItemType Directory -Force -Path $previous -ErrorAction Stop | Out-Null
    foreach ($r in $runs) {
        $kt = ($r.k -join '') -replace '[-=]', ''
        $runTag = "$($r.g)_$($r.e)_$Tag$kt"
        $name = "ours_$runTag.csv"
        $result = Join-Path $out $name
        $staged = Join-Path $attempt $name
        if (Test-Path -LiteralPath $result) {
            if (!(Test-Path -LiteralPath $result -PathType Leaf)) { throw "Output path is not a file: $result" }
            [IO.File]::Move($result, (Join-Path $previous $name))
        }
        $t0 = Get-Date
        $global:LASTEXITCODE = 1
        & $probe "--geometry=$geo\$($r.g).in" "--energy=$($r.e)" "--n=$($r.n)" --no-light --bin=1 @($r.k) "--out=$staged" 2>&1 | Out-File -Encoding utf8 "$out\ours_$runTag.txt"
        $code = $global:LASTEXITCODE
        "ours $runTag code=$code n=$($r.n) $(Get-Date -Format 'HH:mm:ss') dt=$([int]((Get-Date)-$t0).TotalSeconds)s" | Out-File -Append $codes -ErrorAction Stop
        if ($code -ne 0) { exit $code }
        if (!(Test-Path -LiteralPath $staged -PathType Leaf) -or (Get-Item -LiteralPath $staged).Length -eq 0) {
            throw "Probe produced no CSV for $runTag (attempt $attempt)"
        }
        [IO.File]::Move($staged, $result)
    }
    "done ours $Tag $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append $codes -ErrorAction Stop
} catch {
    Write-Error -ErrorRecord $_
    if ($code -ne 0) { exit $code }
    exit 1
}
exit 0
