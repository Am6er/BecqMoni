# П180 S203: набор независимых прогонов G4RawProbe (зёрна), маринелли RC-103; один процесс = одно ядро
param([Parameter(Mandatory)][string]$Build, [Parameter(Mandatory)][string]$Tag, [Parameter(Mandatory)][double]$E,
      [int]$N = 25000000, [int]$K = 8, [string]$Extra = '')
$exe = "D:\BqMoni_Claude\p180\build_p180_$Build\G4RawProbe.exe"
$geo = 'D:\BqMoni_Claude\p180\wt\tools\CORPUS\corpus\geometries\RC103_marinelli05_kcl.in'
$dir = 'D:\BqMoni_Claude\p180\s203'
if ([double]::IsNaN($E) -or [double]::IsInfinity($E)) {
    Write-Error 'E must be finite.'
    exit 2
}
$energy = $E.ToString('G17', [Globalization.CultureInfo]::InvariantCulture)
$fractional = $E -ne [Math]::Truncate($E)
if ($fractional) {
    # Derive fractional-energy seeds from the actual double, without rounding to a whole keV.
    $minimum = 100000000
    $span = [int]::MaxValue - $minimum + 1
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = $sha.ComputeHash([BitConverter]::GetBytes($E)) }
    finally { $sha.Dispose() }
    $seedOffset = [long][BitConverter]::ToUInt32($digest, 0)
} else {
    $seedBase = 180000 + [int]$E * 100
}

$procs = @()
$status = 0
for ($i = 0; $i -lt $K; $i++) {
    $seed = if ($fractional) { $minimum + ($seedOffset + $i) % $span } else { $seedBase + $i }
    $out = "$dir\${Tag}_E${energy}_s$i"
    $args = @("--geometry=$geo", "--energy=$energy", "--n=$N", '--bin=0.1', '--no-light', '--peakw', "--seed=$seed", "--out=$out.csv")
    if ($Extra) { $args += $Extra.Split(' ') }
    try {
        $process = Start-Process -FilePath $exe -ArgumentList $args -RedirectStandardOutput "$out.txt" -RedirectStandardError "$out.err" -NoNewWindow -PassThru -ErrorAction Stop
        $procs += $process
    } catch {
        Write-Error "run_set s${i}: $_" -ErrorAction Continue
        if ($status -eq 0) { $status = 1 }
        continue
    }
}
$procs | Wait-Process
foreach ($p in $procs) {
    $p.WaitForExit()
    $code = $p.ExitCode
    "code=$code"
    if ($status -eq 0 -and $code -ne 0) { $status = $code }
}
exit $status
