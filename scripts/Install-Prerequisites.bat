@echo off
setlocal EnableExtensions
cd /d "%~dp0.."
echo ============================================================
echo Network Diagnostic Suite Professional - prerequisite setup
echo ============================================================
where dotnet >nul 2>&1
if errorlevel 1 (
  echo ERROR: .NET SDK was not found in PATH.
  echo Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0
  goto :fail
)
echo Installed SDKs:
dotnet --list-sdks
if errorlevel 1 (
  echo ERROR: Unable to enumerate installed .NET SDKs.
  goto :fail
)
for /f "tokens=1 delims=." %%V in ('dotnet --version 2^>nul') do set "SDK_MAJOR=%%V"
if not defined SDK_MAJOR (
  echo ERROR: Could not determine the selected .NET SDK version.
  goto :fail
)
echo Selected SDK: 
dotnet --version
if %SDK_MAJOR% LSS 10 (
  echo ERROR: .NET SDK 10.0 or newer is required for this project.
  goto :fail
)
echo.
echo Restoring NuGet packages for the solution...
dotnet restore "NetworkDiagnosticSuiteProfessional.sln"
if errorlevel 1 (
  echo ERROR: Restore failed. Check Internet access, NuGet configuration, and the SDK installation.
  goto :fail
)
echo.
echo Setup complete. Next step: run scripts\Build-And-Run.bat
goto :end
:fail
echo.
echo Setup did not complete successfully.
set "EXIT_CODE=1"
:end
echo.
pause
if defined EXIT_CODE exit /b %EXIT_CODE%
exit /b 0
