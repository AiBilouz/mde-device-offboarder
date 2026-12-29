@echo off
setlocal
if exist "%~dp0MdeDeviceOffboarder.exe" (
    start "" "%~dp0MdeDeviceOffboarder.exe" %*
    exit /b 0
)
where py >nul 2>nul
if %errorlevel%==0 (
    py -3 "%~dp0main.py" %*
) else (
    python "%~dp0main.py" %*
)
endlocal
