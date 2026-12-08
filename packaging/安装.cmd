@echo off
setlocal
echo DogBone - Install for Inventor 2027
echo Please save your work and close Inventor before installing.
echo.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Install.ps1" %*
set "dogbone_install_exit=%errorlevel%"
echo.
if "%dogbone_install_exit%"=="0" (
    echo Installation completed. You can now open Inventor.
) else (
    echo Installation failed. Please keep the error message above.
)
pause
exit /b %dogbone_install_exit%
