@echo off
cd /d "%~dp0"
py -3 modelconverter.py %*
if errorlevel 1 pause
