@echo off
setlocal EnableExtensions
cd /d "%~dp0.."
echo ============================================================
echo Network Diagnostic Suite Professional - publish release
echo ============================================================
where dotnet >nul 2>&1
if errorlevel 1 (
  echo ERROR: .NET SDK was not found in PATH.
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
set "RID=win-x64"
echo Publishing a framework-dependent single-file executable for %RID%...
echo (The target machine needs the .NET 10 Desktop Runtime: https://dotnet.microsoft.com/download/dotnet/10.0)
echo.
dotnet publish "src\NetworkDiagnostic.GUI\NetworkDiagnostic.GUI.csproj" -c Release -r %RID% --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "publish\%RID%"
if errorlevel 1 (
  echo.
  echo ERROR: Publishing failed. Fix the errors above and run this script again.
  pause
  exit /b 1
)
echo.
echo Verifying the published output...
if not exist "publish\%RID%\NetworkDiagnosticSuiteProfessional.exe" (
  echo ERROR: Expected executable was not produced. Do not distribute this output.
  pause
  exit /b 1
)
dir "publish\%RID%"
echo.
echo Publish complete: publish\%RID%\NetworkDiagnosticSuiteProfessional.exe
echo This build was verified by this script; the exe must be run on Windows 10/11 with the .NET 10 Desktop Runtime.
pause
exit /b 0
