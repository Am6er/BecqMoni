@echo off
rem P121 22.09.2026: Geant4 arbiter for AMBER60 (Na-22 511 back-to-back) and AMBER61 (Ba-133 K-series).
setlocal EnableExtensions
set "ERRORLEVEL="
set "chainCode=0"
set "statusPath=D:\BqMoni_Claude\p121\g4\chain_status.txt"
set "donePath=D:\BqMoni_Claude\p121\g4\chain_done.txt"
cd /d "D:\BqMoni_Claude\p121\g4" || goto setupFailed
set "journalLine="
set "journalWritten="
call :writeJournal >> "%statusPath%"
if not defined journalWritten goto setupFailed
if exist "%donePath%\" goto setupFailed
if exist "%donePath%" del /q "%donePath%"
if exist "%donePath%" goto setupFailed
set "journalLine=start %date% %time%"
set "journalWritten="
call :writeJournal > "D:\BqMoni_Claude\p121\g4\chain_start.txt"
if not defined journalWritten goto setupFailed
set "runTag=ion_ba133_contact"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene ion 56 133 5000000 356.0 81.0 302.9 383.8 276.4 31.0 30.6 35.0
set "runTag=mono_356.0_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 356.0 2000000
set "runTag=mono_81.0_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 81.0 1000000
set "runTag=mono_302.9_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 302.9 1000000
set "runTag=mono_383.8_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 383.8 1000000
set "runTag=mono_276.4_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 276.4 1000000
set "runTag=mono_31.0_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 31.0 1000000
set "runTag=mono_30.6_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 30.6 1000000
set "runTag=mono_35.0_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 35.0 1000000
set "runTag=ion_cs137_contact"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene ion 55 137 2000000 661.7 32.2 31.8
set "runTag=mono_661.7_contact"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact.scene mono 661.7 1000000
set "runTag=ion_na22_contact_pe"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact_pe.scene ion 11 22 5000000 1274.5 511.0
set "runTag=mono_1274.5_contact_pe"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact_pe.scene mono 1274.5 2000000
set "runTag=mono_511.0_contact_pe"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_contact_pe.scene mono 511.0 1000000
set "runTag=ion_ba133_p5"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene ion 56 133 20000000 356.0 81.0 302.9 383.8 31.0 30.6
set "runTag=mono_356.0_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 356.0 5000000
set "runTag=mono_81.0_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 81.0 2000000
set "runTag=mono_302.9_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 302.9 2000000
set "runTag=mono_383.8_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 383.8 2000000
set "runTag=mono_31.0_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 31.0 2000000
set "runTag=mono_30.6_p5"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5.scene mono 30.6 2000000
set "runTag=ion_na22_p5_pe"
call :runOne iontag seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5_pe.scene ion 11 22 20000000 1274.5 511.0
set "runTag=mono_1274.5_p5_pe"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5_pe.scene mono 1274.5 5000000
set "runTag=mono_511.0_p5_pe"
call :runOne seed 20260922 scene D:\BqMoni_Claude\p121\g4\G1S_point5_pe.scene mono 511.0 2000000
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
