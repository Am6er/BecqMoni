# П66 14.09.2026 — лестница 0 -> A -> B -> C на полном корпусе и малой базе (изменение задания
# распорядителем 14.09.2026: объявляется плечо C = сосуды + уголь + S172).
#   pwsh -File handover\p66-rev23\run_arm.ps1 -Arm a   # плечо A: сборка 16de7feb (worktree wt), корпус rev22 (131) +
#                                                       #          17 сцен маринелли ОМАСН (матрицы + узлы) -> out_p66_full_a / out_p66_mini_a;
#                                                       #          скрипты и score.py — worktree wt (манифест 131)
#   pwsh -File handover\p66-rev23\run_arm.ps1 -Arm b   # плечо B: та же сборка 16de7feb, корпус 135 (уголь) — копия основного дерева
#                                                       #          в wt -> out_p66_full_b / out_p66_mini_b; скрипты wt, score.py основного (манифест 135)
#   pwsh -File handover\p66-rev23\run_arm.ps1 -Arm c   # плечо C: сборка a6f2b227 (worktree wt2: S172), корпус 135 — копия основного дерева
#                                                       #          в wt2 (robocopy /MIR), скрипты wt2 -> out_rev23_full / out_rev23_mini — новая база.
#                                                       #          ⚠ Из ОСНОВНОГО дерева оснастку с этой сборкой собрать нельзя: сторож оснастки (T226)
#                                                       #          сверяет исходники побайтно, а 107 файлов приложения лежат в основном дереве с LF при
#                                                       #          CRLF в worktree — «изменено 113» (mk_appwd_c_maintree.log), содержимое то же
#                                                       #          (check_declared_base сверяет с CRLF→LF).
# run_appwd.ps1 / run_mini.ps1 зовутся оператором `&` (T84/T91); клеймо .run.json пишут они сами (T249).
# Ключей пробы нет ни у одного плеча (умолчания приложения). Образец — П51 run_arm.ps1.
param([Parameter(Mandatory)][string]$Arm)
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Continue'
$env:PYTHONIOENCODING = 'utf-8'
if (-not $env:OS) { $env:OS = 'Windows_NT' }
$root = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$wt = 'D:\BqMoni_Claude\p66\wt'
$wt2 = 'D:\BqMoni_Claude\p66\wt2'
$art = "$root\handover\p66-rev23"
$log = "$art\codes.txt"
switch ($Arm) {
    'a' { $tree = $wt;   $bin = "$wt\BecquerelMonitor\bin\Release_p66";   $pb = "$wt\tools\effmaker\probes\build_p66";   $wd = "$wt\tools\CORPUS\scripts\wd_p66a";  $full = "$root\tools\pie\out_p66_full_a"; $mini = "$root\tools\pie\out_p66_mini_a"; $score = "$wt\tools\pie\score.py";   $minicsv = "$wt\tools\CORPUS\corpus\mini.csv" }
    'b' { $tree = $wt;   $bin = "$wt\BecquerelMonitor\bin\Release_p66";   $pb = "$wt\tools\effmaker\probes\build_p66";   $wd = "$wt\tools\CORPUS\scripts\wd_p66b";  $full = "$root\tools\pie\out_p66_full_b"; $mini = "$root\tools\pie\out_p66_mini_b"; $score = "$root\tools\pie\score.py"; $minicsv = "$root\tools\CORPUS\corpus\mini.csv" }
    'c' { $tree = $wt2;  $bin = "$wt2\BecquerelMonitor\bin\Release_p66c"; $pb = "$wt2\tools\effmaker\probes\build_p66c"; $wd = "$wt2\tools\CORPUS\scripts\wd_p66c"; $full = "$root\tools\pie\out_rev23_full";  $mini = "$root\tools\pie\out_rev23_mini";  $score = "$root\tools\pie\score.py"; $minicsv = "$root\tools\CORPUS\corpus\mini.csv" }
    default { "неизвестное плечо: $Arm" | Out-File -Append $log; exit 2 }
}
function Move-PreviousStamp([string]$directory, [string]$attempt) {
    $stamp = Join-Path $directory '.run.json'
    if (Test-Path -LiteralPath $stamp) {
        if (-not (Test-Path -LiteralPath $stamp -PathType Leaf)) {
            throw "Run stamp is not a file: $stamp"
        }
        Move-Item -LiteralPath $stamp -Destination "$stamp.previous-$attempt" -ErrorAction Stop
    }
    return $stamp
}

$PSNativeCommandUseErrorActionPreference = $false
$code = 0
try {
    Set-Location -LiteralPath $tree -ErrorAction Stop
    "arm $Arm start $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') tree=$tree bin=$bin" | Out-File -Append $log -ErrorAction Stop

    $global:LASTEXITCODE = 1
    & "$tree\tools\CORPUS\scripts\mk_appwd.ps1" -Bin $bin -ProbeBuild $pb -Wd $wd *> "$art\mk_appwd_$Arm.log"
    $code = $global:LASTEXITCODE
    "arm $Arm mk_appwd code=$code" | Out-File -Append $log -ErrorAction Stop
    if ($code -ne 0) { exit $code }

    $global:LASTEXITCODE = 1
    & "$tree\tools\CORPUS\scripts\check_appwd.ps1" -Wd $wd *> "$art\check_appwd_$Arm.log"
    $code = $global:LASTEXITCODE
    "arm $Arm check_appwd code=$code" | Out-File -Append $log -ErrorAction Stop
    if ($code -ne 0) { exit $code }

    $attempt = [Guid]::NewGuid().ToString('N')
    $fullStamp = Move-PreviousStamp $full $attempt
    $t0 = Get-Date
    $global:LASTEXITCODE = 1
    & "$tree\tools\CORPUS\scripts\run_appwd.ps1" -Out $full -Wd $wd -Bin $bin -ProbeBuild $pb *> "$art\run_full_$Arm.log"
    $code = $global:LASTEXITCODE
    "arm $Arm full code=$code $(Get-Date -Format 'HH:mm:ss') ($([int]((Get-Date)-$t0).TotalSeconds) s) out=$full" | Out-File -Append $log -ErrorAction Stop
    if ($code -ne 0) { exit $code }
    if (-not (Test-Path -LiteralPath $fullStamp -PathType Leaf)) {
        throw "Full run did not write $fullStamp"
    }

    $miniStamp = Move-PreviousStamp $mini $attempt
    $t0 = Get-Date
    $global:LASTEXITCODE = 1
    & "$tree\tools\CORPUS\scripts\run_mini.ps1" -Out $mini -Wd $wd -Bin $bin -ProbeBuild $pb *> "$art\run_mini_$Arm.log"
    $code = $global:LASTEXITCODE
    "arm $Arm mini code=$code $(Get-Date -Format 'HH:mm:ss') ($([int]((Get-Date)-$t0).TotalSeconds) s) out=$mini" | Out-File -Append $log -ErrorAction Stop
    if ($code -ne 0) { exit $code }
    if (-not (Test-Path -LiteralPath $miniStamp -PathType Leaf)) {
        throw "Mini run did not write $miniStamp"
    }

    foreach ($part in @('known', 'unknown')) {
        $global:LASTEXITCODE = 1
        & python $score --mode=spline "--out-dir=$full" "--part=$part" --members *> "$art\score_full_${Arm}_$part.txt"
        $code = $global:LASTEXITCODE
        "arm $Arm score full $part code=$code" | Out-File -Append $log -ErrorAction Stop
        if ($code -ne 0) { exit $code }

        $global:LASTEXITCODE = 1
        & python $score --mode=spline "--out-dir=$mini" "--part=$part" --members "--only=$minicsv" *> "$art\score_mini_${Arm}_$part.txt"
        $code = $global:LASTEXITCODE
        "arm $Arm score mini $part code=$code" | Out-File -Append $log -ErrorAction Stop
        if ($code -ne 0) { exit $code }
    }

    $fullReport = Join-Path $art "run_out_${Arm}_full.json"
    $miniReport = Join-Path $art "run_out_${Arm}_mini.json"
    foreach ($report in @($fullReport, $miniReport)) {
        if (Test-Path -LiteralPath $report -PathType Container) {
            throw "Run stamp destination is a directory: $report"
        }
    }
    [IO.File]::Copy($fullStamp, $fullReport, $true)
    [IO.File]::Copy($miniStamp, $miniReport, $true)
    "arm $Arm end $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append $log -ErrorAction Stop
} catch {
    Write-Error -ErrorRecord $_
    if ($code -ne 0) { exit $code }
    exit 1
}
exit 0
