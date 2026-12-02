# П60: полный счёт матрицы сцены ASN16_rn_side (широкая грань, вата ρ 0.15) — физика 18 умолчаниями,
# как у живого склада (П50). Сборка плеча А (HEAD 1b8663d4): код переноса правкой П60 не трогается.
$sw = [Diagnostics.Stopwatch]::StartNew()
$global:LASTEXITCODE = 1
$code = 1
try {
    Push-Location 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8\tools\effmaker\probes\build_p60a' -ErrorAction Stop
    try {
        & .\CorpusMatrixProbe.exe --dir=D:\BqMoni_Claude\p60\store --threads=10 --target=0 *> D:\BqMoni_Claude\p60\count.log
        $code = $global:LASTEXITCODE
    } finally {
        Pop-Location
    }
} catch {
    if ($global:LASTEXITCODE -ne 0) { $code = $global:LASTEXITCODE }
    Write-Error $_ -ErrorAction Continue
}
try {
    "code $code, $([int]$sw.Elapsed.TotalSeconds) s" | Out-File D:\BqMoni_Claude\p60\count_done.txt -ErrorAction Stop
} catch {
    Write-Error $_ -ErrorAction Continue
    if ($code -eq 0) { $code = 1 }
}
exit $code
