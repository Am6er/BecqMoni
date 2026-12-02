@echo off
setlocal EnableExtensions
set "ERRORLEVEL="
rem P343 store run (M14, physics 27): dense scenes x2 histories first, then the rest without --force (T36 keeps dense, stamp keeps the A77 pair).
set P=D:\BqMoni_Claude\p343
set PR=D:\BqMoni_Claude\p343\wt\tools\effmaker\probes\build_p343
set DLL=D:\BqMoni_Claude\p343\wt\tools\effmaker\gpu\bin\rmgpu_f.dll
cd /d "%P%" || goto setupFailed
for %%M in (store_dense_done.txt store_main_done.txt) do if exist "%P%\logs\%%M\" goto setupFailed
for %%M in (store_dense_done.txt store_main_done.txt) do (
    if exist "%P%\logs\%%M" (
        del /q "%P%\logs\%%M"
        if exist "%P%\logs\%%M" goto setupFailed
    )
)
set "stageCode="
call :runProbe --n=6000000 --only=RC103_point50,ASN16_point10_house,G1S_point25,G1S_point25_p24 > "%P%\logs\store_dense.log" 2> "%P%\logs\store_dense.err"
if not defined stageCode (
    echo Dense stage could not open its logs. 1>&2
    set "stageCode=2"
)
set "denseCode=%stageCode%"
echo dense exit %denseCode% %DATE% %TIME% > "%P%\logs\store_dense_done.txt"
rem Exit 1 reports noisy nodes in a completed dense run. The main pass keeps those nodes.
if not "%denseCode%"=="0" if not "%denseCode%"=="1" exit /b %denseCode%
set "stageCode="
call :runProbe --n=3000000 > "%P%\logs\store_main.log" 2> "%P%\logs\store_main.err"
if not defined stageCode (
    echo Main stage could not open its logs. 1>&2
    set "stageCode=2"
)
echo main exit %stageCode% %DATE% %TIME% > "%P%\logs\store_main_done.txt"
exit /b %stageCode%

:setupFailed
1>&2 echo Store directory or previous completion markers are unavailable.
exit /b 2

:runProbe
"%PR%\CorpusMatrixProbe.exe" "--dir=%P%\store" "--gpu=%DLL%" --target=0 %*
set "stageCode=%ERRORLEVEL%"
exit /b %stageCode%
