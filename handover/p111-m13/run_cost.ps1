# П111 — цена ключа lbang: CorpusMatrixProbe --threads=1 --nodes=3 --n=600000 --target=0 на копии RC103_point0, парами ABAB
# (ВЫКЛ/ВКЛ/ВЫКЛ/ВКЛ), как П106 §5.1. Печатает мкс на историю из лога пробы. ⚠ Машина в этот час делится с чужим счётом
# (MatrixRecomputeProbe другой полосы) — отношение ВКЛ/ВЫКЛ читать по парам, абсолют не сравнивать с П106.
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$PSNativeCommandUseErrorActionPreference = $false
if (-not $env:OS) { $env:OS = 'Windows_NT' }
$probes = 'D:\BqMoni_Claude\p111\wt\tools\effmaker\probes\build_p111'
$live = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8\tools\CORPUS\corpus\geometries'
$root = 'D:\BqMoni_Claude\p111'
$art = "$root\bitwise"
$codes = "$art\codes_cost.txt"
$matrix = "$root\mx\cost\RC103_point0.rmx"
New-Item -ItemType Directory -Force "$root\mx\cost" -ErrorAction Stop | Out-Null
Copy-Item -LiteralPath "$live\RC103_point0.in", "$live\index.csv" -Destination "$root\mx\cost\" -Force -ErrorAction Stop
$status = 0
Push-Location -LiteralPath $probes -ErrorAction Stop
try {
    foreach ($i in 1, 2) {
        foreach ($lb in 0, 1) {
            $t0 = Get-Date
            $nativeCode = 1
            $code = 1
            $runLog = "$art\cost_${i}_lbang$lb.log"
            try {
                if (Test-Path -LiteralPath $matrix) {
                    if (-not (Test-Path -LiteralPath $matrix -PathType Leaf)) { throw "ожидалась матрица $matrix" }
                    Remove-Item -LiteralPath $matrix -ErrorAction Stop
                }
                $global:LASTEXITCODE = 1
                & .\CorpusMatrixProbe.exe "--dir=$root\mx\cost" --only=RC103_point0 "--lbang=$lb" --threads=1 --nodes=3 --n=600000 --target=0 --force *> $runLog
                $nativeCode = $global:LASTEXITCODE
                $code = $nativeCode
                $us = (Select-String -LiteralPath $runLog -Pattern '\d+[.,]\d+\s+мкс на историю' -ErrorAction Stop | Select-Object -First 1).Line
                if (-not $us) {
                    $us = 'не напечатана метрика «мкс на историю»'
                    if ($code -eq 0) { $code = 1 }
                }
            } catch {
                $us = $_.Exception.Message
                if ($code -eq 0) { $code = 1 }
            }
            $dt = ((Get-Date) - $t0).TotalSeconds
            try {
                "cost pair $i lbang=$lb code=$nativeCode dt=$([int]$dt)s :: $us" | Out-File -Append $codes -ErrorAction Stop
            } catch {
                Write-Error $_ -ErrorAction Continue
                if ($code -eq 0) { $code = 1 }
            }
            if ($status -eq 0 -and $code -ne 0) { $status = $code }
        }
    }
} finally {
    Pop-Location
}
if (Test-Path -LiteralPath $codes -PathType Leaf) { Get-Content -LiteralPath $codes }
exit $status
