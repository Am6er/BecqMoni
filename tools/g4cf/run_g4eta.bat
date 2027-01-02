@echo off
python -B "%~dp0geant_runtime.py" g4eta %*
exit /b %errorlevel%
