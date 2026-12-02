# П111 (M13, 19.09.2026): исполнитель плана прогонов — тот же, что у П106/П100/П92, пути своей полосы.
# Одна сторона за вызов (-Side ours|g4), план — CSV `plan_*.csv` со строками  side;geo;energy;n;tag;keys
#   ours: G4RawProbe из build_p111 (сырой отклик, --no-light --bin=1, умолчания склада физики 21, зерно штатное),
#         геометрия D:\BqMoni_Claude\p111\geo\<geo>.in → ours\ours_<geo>_<E>_<tag>.csv (+ .txt — печать пробы)
#   g4:   копия арбитра D:\BqMoni_Claude\p111\g4 (tools/g4cf/g4cf.cc HEAD, рычаги П106), vacuum, сцена scenes\<geo>.scene,
#         hist <E> <n> 1 → g4out\g4_<geo>_<E>_<tag>.log
# Код возврата КАЖДОГО прогона — в codes_<side>.txt (правило A77).
param([Parameter(Mandatory)][ValidateSet('ours','g4')][string]$Side,
      [Parameter(Mandatory)][string]$Plan,
      [string]$Probe = 'D:\BqMoni_Claude\p111\wt\tools\effmaker\probes\build_p111\G4RawProbe.exe',
      [string]$OursDir = 'D:\BqMoni_Claude\p111\ours')
$runner = Join-Path $PSScriptRoot 'ArchivePlanRunner.ps1'
if (![IO.File]::Exists($runner)) {
    $runner = Join-Path (Split-Path -Parent $PSScriptRoot) 'ArchivePlanRunner.ps1'
}
. $runner
exit (Invoke-ArchivePlan -Period P111 -Root 'D:\BqMoni_Claude\p111' -Side $Side -Plan $Plan -Probe $Probe -OursDir $OursDir -CreateBothOutputDirectories)