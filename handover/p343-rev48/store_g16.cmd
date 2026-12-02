@echo off
rem P343 G1S16 crystal depth: 13 vessel scenes recomputed (stamp mismatch, no --force), physics 27, GPU.
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set P=D:\BqMoni_Claude\p343
set PR=D:\BqMoni_Claude\p343\wt\tools\effmaker\probes\build_p343
set DLL=D:\BqMoni_Claude\p343\wt\tools\effmaker\gpu\bin\rmgpu_f.dll
set "RC=1"
call :run_probe > "%P%\logs\store_g16.log" 2> "%P%\logs\store_g16.err"
set "MARKED="
call :write_marker > "%P%\logs\store_g16_done.txt"
if "%RC%"=="0" if not defined MARKED set "RC=1"
endlocal & exit /b %RC%

:run_probe
pushd "%P%" || exit /b 1
"%PR%\CorpusMatrixProbe.exe" --dir=%P%\store --gpu=%DLL% --target=0 --n=3000000
set "RC=%ERRORLEVEL%"
popd
exit /b

:write_marker
echo g16 exit %RC% %DATE% %TIME% || exit /b 1
set "MARKED=1"
exit /b
