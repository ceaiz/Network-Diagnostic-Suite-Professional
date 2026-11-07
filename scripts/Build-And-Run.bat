@echo off
setlocal EnableExtensions
cd /d "%~dp0.."
echo ============================================================
echo Network Diagnostic Suite Professional - build and run
echo ============================================================
where dotnet >nul 2>&1
if errorlevel 1 (
  echo ERROR: .NET SDK was not found in PATH. Run scripts\Install-Prerequisites.bat first.
  pause
  exit /b 1
)
for /f "tokens=1 delims=." %%V in ('dotnet --version 2^>nul') do set "SDK_MAJOR=%%V"
if not defined SDK_MAJOR (
  echo ERROR: Could not determine the installed .NET SDK version.
  pause
  exit /b 1
)
if %SDK_MAJOR% LSS 10 (
  echo ERROR: .NET SDK 10.0 or newer is required.
  pause
  exit /b 1
)
echo Restoring packages...
dotnet restore "NetworkDiagnosticSuiteProfessional.sln"
if errorlevel 1 (
  echo ERROR: Restore failed.
  pause
  exit /b 1
)
echo Building (Release)...
dotnet build "NetworkDiagnosticSuiteProfessional.sln" -c Release --nologo
if errorlevel 1 (
  echo.
  echo ERROR: Build failed. Fix the errors above and run this script again.
  pause
  exit /b 1
)
echo.
echo Build succeeded. Launching the application...
dotnet run --project "src\NetworkDiagnostic.GUI\NetworkDiagnostic.GUI.csproj" -c Release --no-build
set "EXIT_CODE=%ERRORLEVEL%"
if not "%EXIT_CODE%"=="0" echo Application exited with code %EXIT_CODE%.
pause
exit /b %EXIT_CODE%
