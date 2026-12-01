@echo off
dotnet build -c Release
if errorlevel 1 pause & exit /b 1
echo.
echo Done: bin\Release\net48\LG_TV_Remote.exe
pause
