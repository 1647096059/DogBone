@echo off
setlocal
echo DogBone - Upgrade existing Inventor installation
echo Please save your work and close Inventor before upgrading.
echo.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Upgrade.ps1" %*
set "dogbone_upgrade_exit=%errorlevel%"
echo.
if "%dogbone_upgrade_exit%"=="0" (
    echo Upgrade completed. You can now open Inventor.
) else (
    echo Upgrade failed. Please keep the error message above.
)
pause
exit /b %dogbone_upgrade_exit%
