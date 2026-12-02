@echo off
rem P343 corpus efficiency curves (physics 27): all stale by phys=26 stamp, guard recomputes without --force.
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set P=D:\BqMoni_Claude\p343
set W=D:\BqMoni_Claude\p343\wt
set PR=D:\BqMoni_Claude\p343\wt\tools\effmaker\probes\build_p343
set "RC=1"
call :run_probe > "%P%\logs\curves.log" 2> "%P%\logs\curves.err"
set "MARKED="
call :write_marker > "%P%\logs\curves_done.txt"
if "%RC%"=="0" if not defined MARKED set "RC=1"
endlocal & exit /b %RC%

:run_probe
pushd "%W%" || exit /b 1
"%PR%\CorpusEffProbe.exe" --dir=%W%\tools\CORPUS\corpus\geometries --spectra=%W%\tools\CORPUS\corpus\spectra --n=400000
set "RC=%ERRORLEVEL%"
popd
exit /b

:write_marker
echo curves exit %RC% %DATE% %TIME% || exit /b 1
set "MARKED=1"
exit /b
