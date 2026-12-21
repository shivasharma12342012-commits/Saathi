@echo off
setlocal
set "ROOT=%~dp0"
set "EXE=%ROOT%desktop-windows\bin\Release\net10.0-windows\Saathi.exe"
if not exist "%EXE%" (
    echo Saathi is not built yet. Running Setup...
    call "%ROOT%Setup.cmd"
    if errorlevel 1 exit /b 1
)
start "" "%EXE%" %*
