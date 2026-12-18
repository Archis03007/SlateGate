@echo off
rem Double-click to install SlateGate into SQL Server Management Studio 21/22 (no admin rights needed).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-SlateGate.ps1"
