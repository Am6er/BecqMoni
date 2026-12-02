# П66 14.09.2026 — шаг 3 после счёта 18 матриц: приёмка склада полосы, кривые (CorpusEffProbe по корпусу основного
# дерева), снимок уже снят (store_swap.py backup), перенос в живой склад, приёмка живого склада, сводка и check_corpus.
# Все пробы — из build_p66 (сборка 16de7feb, физика 18). Коды — codes.txt, логи рядом.
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Continue'
$env:PYTHONIOENCODING = 'utf-8'; $env:PYTHONUTF8 = '1'
if (-not $env:OS) { $env:OS = 'Windows_NT' }
$root = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$art = "$root\handover\p66-rev23"
$pb = 'D:\BqMoni_Claude\p66\wt\tools\effmaker\probes\build_p66'
$store = 'D:\BqMoni_Claude\p66\store'
$log = "$art\codes.txt"
Set-Location $root
"after_count start $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" | Out-File -Append $log
# Native stderr is captured in the log and may accompany a successful exit.
$PSNativeCommandUseErrorActionPreference = $false
try {
    Push-Location $pb -ErrorAction Stop
    try {
        $global:LASTEXITCODE = 1
        .\MatrixAuditProbe.exe "--dir=$store" --phys=18 --hist=3000000 --noise=6.0 *> "$art\audit_store.log"
        $code = $global:LASTEXITCODE
        "audit store code=$code" | Out-File -Append $log
        if ($code -ne 0) { exit $code }

        $global:LASTEXITCODE = 1
        .\CorpusEffProbe.exe "--dir=$store" "--spectra=$root\tools\CORPUS\corpus\spectra" *> "$art\eff.log"
        $code = $global:LASTEXITCODE
        "eff code=$code $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append $log
        if ($code -ne 0) { exit $code }
    } finally {
        Pop-Location
    }
    $global:LASTEXITCODE = 1
    & python "$art\store_swap.py" swap *> "$art\store_swap.log"
    $code = $global:LASTEXITCODE
    "store swap code=$code" | Out-File -Append $log
    if ($code -ne 0) { exit $code }
} catch {
    Write-Error -ErrorRecord $_
    exit 1
}

# Post-install checks are independent. Keep their logs and return the first failure.
Push-Location $pb -ErrorAction Stop
$result = 1
try {
    $global:LASTEXITCODE = 1
    .\MatrixAuditProbe.exe "--dir=$root\tools\CORPUS\corpus\geometries" --phys=18 --hist=3000000 --noise=6.0 *> "$art\audit_live.log"
    $result = $global:LASTEXITCODE
} catch {
    Write-Error -ErrorRecord $_ -ErrorAction Continue
} finally {
    Pop-Location
}
"audit live code=$result" | Out-File -Append $log

$checks = [ordered]@{
    check_matrix_keys = 'check_matrix_keys.py'
    check_geometry_names = 'check_geometry_names.py'
    check_curve_generation = 'check_curve_generation.py'
    corpus_summary = 'CORPUS\scripts\corpus_summary.py'
    check_corpus_final = 'CORPUS\scripts\check_corpus.py'
    check_corpus_generator = 'check_corpus_generator.py'
}
foreach ($name in $checks.Keys) {
    $global:LASTEXITCODE = 1
    & python "$root\tools\$($checks[$name])" *> "$art\$name.log"
    $code = $global:LASTEXITCODE
    if ($name -eq 'check_corpus_final') { $label = 'check_corpus final' } else { $label = $name }
    "$label code=$code" | Out-File -Append $log
    if ($result -eq 0) { $result = $code }
}
"after_count end $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append $log
exit $result
