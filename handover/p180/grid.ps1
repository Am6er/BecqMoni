# П180 S198: сетка (E_q, p) обрыва трека — LightScaleProbe на G1S_point5, параллельно, по K процессов
param([string]$Build = 'x1', [int]$N = 400000, [int]$K = 7, [string]$Sets = '1.0:2')
$exe = "D:\BqMoni_Claude\p180\build_p180_$Build\LightScaleProbe.exe"
$geo = 'D:\BqMoni_Claude\p180\wt\tools\CORPUS\corpus\geometries\G1S_point5.in'
$en = '10,20,30,33,33.2,33.5,34,34.5,35,35.5,36,36.5,37,38,40,50,100'
$queue = [System.Collections.Generic.Queue[string]]::new(); foreach ($s in $Sets.Split(',')) { $queue.Enqueue($s) }
if ($K -le 0) {
    Write-Error 'K must be greater than zero.'
    exit 2
}

$run = @()
$status = 0
while ($queue.Count -gt 0 -or $run.Count -gt 0) {
    $active = @()
    foreach ($job in $run) {
        if ($job.Process.HasExited) {
            $job.Process.WaitForExit()
            $code = $job.Process.ExitCode
            "$($job.Point) code=$code"
            if ($status -eq 0 -and $code -ne 0) { $status = $code }
        } else {
            $active += $job
        }
    }
    $run = $active
    while ($run.Count -lt $K -and $queue.Count -gt 0) {
        $point = $queue.Dequeue()
        $eq, $p = $point.Split(':')
        $out = "D:\BqMoni_Claude\p180\ls\g_eq${eq}_p$p.txt"
        try {
            $process = Start-Process -FilePath $exe -ArgumentList @("--geometry=$geo", "--n=$N", "--energies=$en", "--eq=$eq", "--eqp=$p") -RedirectStandardOutput $out -RedirectStandardError "$out.err" -NoNewWindow -PassThru -ErrorAction Stop
            $run += [pscustomobject]@{ Point = $point; Process = $process }
        } catch {
            Write-Error "grid ${point}: $_" -ErrorAction Continue
            if ($status -eq 0) { $status = 1 }
        }
    }
    if ($run.Count -gt 0) { Start-Sleep -Seconds 5 }
}
if ($status -eq 0) { 'done' }
exit $status
