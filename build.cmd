@echo off
dotnet build -c Release
if errorlevel 1 pause & exit /b 1
echo.
echo Gotovo: bin\Release\net48\LG_Daljinski.exe
pause
