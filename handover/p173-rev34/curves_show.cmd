@echo off
rem p173 28.09.2026 -- physics 24 branch p147-physics24 (merged master cbd722fc + floor 0.10), worktree D:\BqMoni_Claude\p147\wt.
rem Step 1: corpus efficiency curves of all 49 scenes, CorpusEffProbe --n=400000 --force, store D:\BqMoni_Claude\p161\store
rem (same recipe as P162/P164 rev34/rev34b: positive control -- curves must equal rev34b bitwise, EfficiencyMaker untouched).
rem Step 2: FSA showcase store rebuild_store.ps1 -Force (physics 24, like P162). Does not gate anything.
rem PATH is set EXPLICITLY, %PATH% is NOT appended (P140 finding (a)).
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set PATH=C:\Users\moroz\AppData\Local\Python\pythoncore-3.14-64;C:\Program Files\PowerShell\7;C:\WINDOWS\system32;C:\WINDOWS;C:\WINDOWS\System32\Wbem;C:\WINDOWS\System32\WindowsPowerShell\v1.0;C:\Program Files\Git\cmd
set PYTHONIOENCODING=utf-8
set PWSH="C:\Program Files\PowerShell\7\pwsh.exe"
set WT=D:\BqMoni_Claude\p147\wt
set PROBES=D:\BqMoni_Claude\p147\wt\tools\effmaker\probes\build_rel_p173
set STORE=D:\BqMoni_Claude\p161\store
set LOGS=D:\BqMoni_Claude\p173\logs
set "MARKER_FAILED=0"
set "MARKED="
call :write_marker start %date% %time% > "%LOGS%\_start.txt"
if not defined MARKED set "MARKER_FAILED=1"

rem ===== step 1: curves =====
set "RC=1"
call :run_curves >> "%LOGS%\curves.log" 2>> "%LOGS%\curves.err"
set "MARKED="
call :write_marker exit %RC% %date% %time% > "%LOGS%\1_curves_done.txt"
if not defined MARKED set "MARKER_FAILED=1"

rem ===== step 2: showcase store =====
set "RC2=1"
call :run_show >> "%LOGS%\show.log" 2>&1
set "MARKED="
call :write_marker exit %RC2% %date% %time% > "%LOGS%\2_show_done.txt"
if not defined MARKED set "MARKER_FAILED=1"
set "MARKED="
call :write_marker curves %RC% show %RC2% %date% %time% > "%LOGS%\ALL_DONE.txt"
if not defined MARKED set "MARKER_FAILED=1"
set "RESULT=%RC%"
if "%RESULT%"=="0" set "RESULT=%RC2%"
if "%RESULT%"=="0" if "%MARKER_FAILED%"=="1" set "RESULT=1"
endlocal & exit /b %RESULT%

:run_curves
cd /d "%PROBES%" || exit /b 1
"%PROBES%\CorpusEffProbe.exe" "--dir=%STORE%" "--spectra=%WT%\tools\CORPUS\corpus\spectra" --n=400000 --force
set "RC=%errorlevel%"
exit /b

:run_show
cd /d "%WT%" || exit /b 1
%PWSH% -NoProfile -Command "& '%WT%\tools\fsa_showcase\rebuild_store.ps1' -Probes '%PROBES%' -Force; exit $LASTEXITCODE"
set "RC2=%errorlevel%"
exit /b

:write_marker
echo %* || exit /b 1
set "MARKED=1"
exit /b
