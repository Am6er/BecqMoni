@echo off
rem Запуск g4cf: библиотеки и таблицы задаёт geant_runtime.py.
rem
rem Дамп физики 32 задаёт вещество окружающего мира. Для старого дампа
rem без строки world используется G4_AIR. Для воспроизведения контроля в вакууме:
rem     run_g4cf.bat vacuum scene <файл> hist <E_кэВ> <N> <шаг_бина>
rem
rem Ключ `corr` (П85, `AMBER42`, 15.09.2026) — угловые γ–γ корреляции каскада в
rem    RDM (`G4DeexPrecoParameters::SetCorrelatedGamma(true)` до `/run/initialize`);
rem    без ключа арбитр изотропен, как и был. Ставится там же, где `vacuum`, в
rem    любом порядке: run_g4cf.bat corr scene <файл> ion <Z> <A> <N> <окна…>.
rem    Читатель: строка `SETUP correlatedGamma=1` в stdout и сводка RDM
rem    «Enable correlated gamma emission 1». Шапка g4cf.cc — что именно читает флаг.

rem При запуске со сценой g4cf печатает материал, плотность и границу мира.

python -B "%~dp0geant_runtime.py" g4cf %*
exit /b %errorlevel%
