# store30: пишет store_run.cmd (ASCII, CRLF).
import os

S = r'D:\BqMoni_Claude\store30'
template = r'''@echo off
setlocal EnableExtensions
set "ERRORLEVEL="
rem store30 (AMBER274, physics 30): photon dense x2 first, photon rest 3M without --force (stamp keeps the A77 pair, T36 keeps dense),
rem then electron sections on GPU (sections.ps1), then corpus curves into the worktree spectra (the probe fills store response).
set "S={store}"
set "PR=%S%\wt\tools\effmaker\probes\build_s30"
set "DLL=%S%\wt\tools\effmaker\gpu\bin\rmgpu_f.dll"
cd /d "%S%" || goto setupFailed
if not exist "%S%\logs\" goto setupFailed
for %%M in (photon_dense photon_main sections curves) do if exist "%S%\logs\%%M_done.txt\" goto setupFailed
for %%M in (photon_dense photon_main sections curves) do (
    if exist "%S%\logs\%%M_done.txt" (
        del /q "%S%\logs\%%M_done.txt"
        if exist "%S%\logs\%%M_done.txt" goto setupFailed
    )
)

set "stageCode="
call :runStage "%PR%\CorpusMatrixProbe.exe" "--dir=%S%\photon" "--gpu=%DLL%" --target=0 --n=6000000 --only=RC103_point50,ASN16_point10_house,G1S_point25,G1S_point25_p24 > "%S%\logs\photon_dense.log" 2> "%S%\logs\photon_dense.err"
call :recordStage dense photon_dense
rem Photon exit 1 means the completed matrices exceeded the noise threshold.
if not "%stageCode%"=="0" if not "%stageCode%"=="1" exit /b %stageCode%

set "stageCode="
call :runStage "%PR%\CorpusMatrixProbe.exe" "--dir=%S%\photon" "--gpu=%DLL%" --target=0 --n=3000000 > "%S%\logs\photon_main.log" 2> "%S%\logs\photon_main.err"
call :recordStage main photon_main
if not "%stageCode%"=="0" if not "%stageCode%"=="1" exit /b %stageCode%

set "stageCode="
call :runStage "C:\Program Files\PowerShell\7\pwsh.exe" -NoProfile -File "%S%\scripts\sections.ps1" > "%S%\logs\sections.log" 2> "%S%\logs\sections.err"
call :recordStage sections sections
if not "%stageCode%"=="0" exit /b %stageCode%

set "stageCode="
call :runStage "%PR%\CorpusEffProbe.exe" "--dir=%S%\store" "--spectra=%S%\wt\tools\CORPUS\corpus\spectra" --n=400000 > "%S%\logs\curves.log" 2> "%S%\logs\curves.err"
call :recordStage curves curves
exit /b %stageCode%

:setupFailed
1>&2 echo Store directory, logs, or previous completion markers are unavailable.
exit /b 2

:runStage
%*
set "stageCode=%ERRORLEVEL%"
exit /b %stageCode%

:recordStage
if not defined stageCode (
    1>&2 echo %~1 stage could not open its logs.
    set "stageCode=2"
)
> "%S%\logs\%~2_done.txt" echo %~1 exit %stageCode% %DATE% %TIME% || goto markerFailed
exit /b 0

:markerFailed
1>&2 echo Could not write the completion marker for %~1.
if "%stageCode%"=="0" set "stageCode=2"
if "%stageCode%"=="1" if "%~1"=="dense" set "stageCode=2"
if "%stageCode%"=="1" if "%~1"=="main" set "stageCode=2"
exit /b 0
'''

with open(os.path.join(S, 'store_run.cmd'), 'w', encoding='ascii', newline='\r\n') as f:
    f.write(template.replace('{store}', S))
print('ok')
