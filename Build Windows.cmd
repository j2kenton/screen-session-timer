@echo off
setlocal
set "PSModulePath="
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\RunUpdate.ps1" -BuildFromSource
if "%ERRORLEVEL%"=="2" goto cancelled
if not "%ERRORLEVEL%"=="0" goto failed
if not exist "%~dp0bin\Screen Session Timer.exe" goto failed
if not exist "%~dp0bin\Update Screen Session Timer.exe" goto failed

echo.
echo Built both applications in "%~dp0bin"
echo   Screen Session Timer.exe
echo   Update Screen Session Timer.exe
pause
exit /b 0

:cancelled
pause
exit /b 2

:failed
echo.
echo The build failed. Check the output above.
echo Ready-to-run Windows download
echo https://github.com/j2kenton/screen-session-timer/releases/latest
pause
exit /b 1
