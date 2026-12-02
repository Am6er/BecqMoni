@echo off
rem store30: corpus efficiency curves (physics 30) on CPU, below-normal priority, in parallel with the GPU store count.
rem The scene dir has no matrices on purpose: the probe prints MATRIX MISSING and exits 1 for that reason; store response is filled by mx_swap.py --into.
rem Return the probe's status unchanged, including the expected 1 for missing matrices.
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set S=D:\BqMoni_Claude\store30
set PR=D:\BqMoni_Claude\store30\wt\tools\effmaker\probes\build_s30
set "RC=1"
call :run_curves > "%S%\logs\curves_par.log" 2> "%S%\logs\curves_par.err"
set "MARKED="
call :write_marker > "%S%\logs\curves_par_done.txt"
if "%RC%"=="0" if not defined MARKED set "RC=1"
endlocal & exit /b %RC%

:run_curves
cd /d "%S%" || exit /b 1
start "" /b /wait /belownormal "%PR%\CorpusEffProbe.exe" --dir=%S%\curvesdir --spectra=D:\BqMoni_Claude\store30\wt\tools\CORPUS\corpus\spectra --n=400000
set "RC=%ERRORLEVEL%"
exit /b

:write_marker
echo curves_par exit %RC% %DATE% %TIME% || exit /b 1
set "MARKED=1"
exit /b
