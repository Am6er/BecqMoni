@echo off
rem P103 18-19.09.2026 (physics 20, key elmix ON by default): store count, recipe --threads=10 --target=0 --n=3000000,
rem far scenes (RC103_point50, ASN16_point10_house, G1S_point25) --n=6000000 (Amber 18.09.2026: far points x2).
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set "RC=1"
set "MARKED="
call :write_marker start %date% %time% > "D:\BqMoni_Claude\p103\count_start.txt"
if not defined MARKED goto finish
set "RC=1"
call :run_far >> "D:\BqMoni_Claude\p103\count.log" 2>> "D:\BqMoni_Claude\p103\count.err"
set "MARKED="
call :write_marker far exit %RC% %date% %time% >> "D:\BqMoni_Claude\p103\count_far_done.txt"
if "%RC%"=="0" if not defined MARKED set "RC=1"
if not "%RC%"=="0" goto finish
set "RC=1"
call :run_count >> "D:\BqMoni_Claude\p103\count.log" 2>> "D:\BqMoni_Claude\p103\count.err"
:finish
set "MARKED="
call :write_marker exit %RC% %date% %time% > "D:\BqMoni_Claude\p103\count_done.txt"
if "%RC%"=="0" if not defined MARKED set "RC=1"
endlocal & exit /b %RC%
:run_far
cd /d "D:\BqMoni_Claude\p103\wt\tools\effmaker\probes\build_p103" || exit /b 1
"D:\BqMoni_Claude\p103\wt\tools\effmaker\probes\build_p103\CorpusMatrixProbe.exe" "--dir=D:\BqMoni_Claude\p103\store" --threads=10 --target=0 --n=6000000 "--only=RC103_point50,ASN16_point10_house,G1S_point25" "--dump=D:\BqMoni_Claude\p103\art\dumps\store_far.csv"
set "RC=%ERRORLEVEL%"
exit /b
:run_count
cd /d "D:\BqMoni_Claude\p103\wt\tools\effmaker\probes\build_p103" || exit /b 1
"D:\BqMoni_Claude\p103\wt\tools\effmaker\probes\build_p103\CorpusMatrixProbe.exe" "--dir=D:\BqMoni_Claude\p103\store" --threads=10 --target=0 --n=3000000 "--dump=D:\BqMoni_Claude\p103\art\dumps\store.csv"
set "RC=%ERRORLEVEL%"
exit /b
:write_marker
echo %* || exit /b 1
set "MARKED=1"
exit /b
