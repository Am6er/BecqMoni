@echo off
rem P121: clean control for the arbiter CF method - Mn-54 (EC, one gamma 834.8, Cr K 5.4 keV cannot reach the crystal): CF must be 1.
setlocal EnableExtensions
set "ERRORLEVEL="
set "chainCode=0"
set "statusPath=D:\BqMoni_Claude\p121\g4\chain2_status.txt"
set "donePath=D:\BqMoni_Claude\p121\g4\chain2_done.txt"
cd /d "D:\BqMoni_Claude\p121\g4" || goto setupFailed
set "journalLine="
set "journalWritten="
call :writeJournal >> "%statusPath%"
if not defined journalWritten goto setupFailed
if exist "%donePath%\" goto setupFailed
if exist "%donePath%" del /q "%donePath%"
if exist "%donePath%" goto setupFailed
set "runTag=ion_mn54_contact"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene ion 25 54 2000000 834.8
set "runTag=mono_834.8_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 834.8 1000000
set "journalLine=exit %chainCode% %date% %time%"
set "journalWritten="
call :writeJournal > "%donePath%"
if not defined journalWritten if "%chainCode%"=="0" set "chainCode=2"
exit /b %chainCode%

:setupFailed
1>&2 echo Chain directory, status log, or completion markers are unavailable.
exit /b 2

:runOne
set "stageCode="
call :launch %* > "D:\BqMoni_Claude\p121\g4\%runTag%.log" 2> "D:\BqMoni_Claude\p121\g4\%runTag%.err"
if not defined stageCode set "stageCode=2"
if "%chainCode%"=="0" if not "%stageCode%"=="0" set "chainCode=%stageCode%"
set "journalLine=%runTag% exit %stageCode% %date% %time%"
set "journalWritten="
call :writeJournal >> "%statusPath%"
if not defined journalWritten if "%chainCode%"=="0" set "chainCode=2"
exit /b 0

:writeJournal
if defined journalLine echo(%journalLine%
set "journalWritten=1"
exit /b 0

:launch
call "D:\BqMoni_Claude\p121\run_g4cf_p121.bat" %*
set "stageCode=%ERRORLEVEL%"
exit /b %stageCode%
