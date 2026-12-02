# П106 (M13, 19.09.2026): исполнитель плана плеч — тот же, что у П100/П92, пути своей полосы.
# Одна сторона за вызов (-Side ours|g4), план — CSV `plan_*.csv` со строками  side;geo;energy;n;tag;keys
# (keys — через пробел).
#   ours: G4RawProbe из build_p106 (сырой отклик, --no-light --bin=1, умолчания склада физики 20,
#         зерно штатное 20260902), геометрия D:\BqMoni_Claude\p106\geo\<geo>.in → ours\ours_<geo>_<E>_<tag>.csv
#   g4:   копия арбитра D:\BqMoni_Claude\p106\g4 (рычаги П106 killescown/killesccarry/killret*/killescbrem/
#         killescdelta + прежние), vacuum у всех, сцена scenes\<geo>.scene, hist <E> <n> 1 → g4out\g4_<geo>_<E>_<tag>.log
# Код возврата КАЖДОГО прогона — в codes_<side>.txt (правило A77: смотреть код, а не факт запуска).
# ⛔ Кодировку консоли не трогать (П20/П26): g4run.cmd ставит 1251 сам; наш вывод — utf8 файлом.
# -Probe — другой exe (сборка base для контроля), -Threads — --threads= пробе (замер цены: 1).
param([Parameter(Mandatory)][ValidateSet('ours','g4')][string]$Side,
      [Parameter(Mandatory)][string]$Plan,
      [string]$Probe = 'D:\BqMoni_Claude\p106\wt\tools\effmaker\probes\build_p106\G4RawProbe.exe',
      [string]$OursDir = 'D:\BqMoni_Claude\p106\ours')
$runner = Join-Path $PSScriptRoot 'ArchivePlanRunner.ps1'
if (![IO.File]::Exists($runner)) {
    $runner = Join-Path (Split-Path -Parent $PSScriptRoot) 'ArchivePlanRunner.ps1'
}
. $runner
exit (Invoke-ArchivePlan -Period P106 -Root 'D:\BqMoni_Claude\p106' -Side $Side -Plan $Plan -Probe $Probe -OursDir $OursDir)