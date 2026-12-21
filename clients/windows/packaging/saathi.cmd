@echo off
setlocal EnableDelayedExpansion
set "ERRORLEVEL="
set "HERE=%~dp0"
set "CLIENT=%HERE%bin\saathi-windows.exe"
set "BRAIN=%HERE%saathi-brain.cmd"
set "MISSING=%HERE%brain\python\python.exe"
set "SAATHI_OWNER_TOKEN="
set "SAATHI_OWNER_BRAIN="

echo Saathi for Windows (preview). It does not click or type yet.
echo It plans each task and shows what it would do.
echo.

if not exist "!CLIENT!" goto client_missing

"%CLIENT%" --fake >nul 2>&1
set "CODE=%errorlevel%"
if "%CODE%"=="0" goto ready
if "%CODE%"=="3" goto already_running
if not "%CODE%"=="1" goto client_failed

if not exist "!BRAIN!" goto brain_missing
if not exist "!MISSING!" goto python_missing

for /f "usebackq delims=" %%T in (`call "%MISSING%" -I -B -c "import secrets; print(secrets.token_hex(32))"`) do set "SAATHI_OWNER_TOKEN=%%T"
if not defined SAATHI_OWNER_TOKEN goto token_failed
set "SAATHI_OWNER_BRAIN=ws://127.0.0.1:8765/v1/session"

echo Starting the Saathi brain...
start "Saathi brain" /min "%HERE%saathi-brain.cmd" --only-named-hosted

set /a TRIES=0
:wait_brain
set /a TRIES+=1
"%CLIENT%" --fake >nul 2>&1 && goto ready
if !TRIES! GEQ 60 goto wait_timeout
timeout /t 1 /nobreak >nul 2>&1
goto wait_brain

:client_missing
echo The Saathi client is missing: !CLIENT!
pause
exit /b 1

:brain_missing
echo The Saathi brain launcher is missing: !BRAIN!
pause
exit /b 1

:python_missing
echo The bundled Python runtime is missing: !MISSING!
pause
exit /b 1

:token_failed
echo Could not generate a session token.
pause
exit /b 1

:wait_timeout
echo The Saathi brain did not start within a minute.
pause
exit /b 1

:already_running
echo Saathi is already running in another "Saathi brain" window.
pause
exit /b 1

:client_failed
echo The Saathi client failed with code !CODE!: !CLIENT!
pause
exit /b 1

:ready
echo Saathi is ready.
echo.
set "TASK="
set /p "TASK=What should Saathi do? "
if not defined TASK exit /b 0
set "TASK=!TASK:"=!"
if "!TASK!"=="" exit /b 0
"!CLIENT!" --text "!TASK!"
exit /b !errorlevel!
