# Installs the Network Diagnostic Monitor Windows Service (v2.2.0).
#
# Usage (from an ELEVATED PowerShell, after publishing):
#   dotnet publish src\NetworkDiagnostic.Service -c Release -o <publish-dir>
#   .\install-service.ps1 -PublishDir <publish-dir>
#
# ── Service account caveats (read before choosing the account) ─────────────
# * DPAPI CurrentUser secrets: the Telegram bot token, webhook URL and SNMP
#   passwords in settings.json are DPAPI-protected for the Windows user who
#   saved them in the GUI. A service running as LocalSystem (or any other
#   account) CANNOT decrypt them and will read them as empty — notifications
#   will silently have no usable channel. For Telegram/settings parity, run
#   the service under the SAME user account that runs the GUI (the -UserName
#   parameter below; you will be prompted for that account's password), or
#   accept that the service monitors and records but cannot send Telegram
#   alerts.
# * The service reads the GUI's own files (%AppData%\NetworkDiagnosticSuiteProfessional
#   of the service account): under a different account that is a DIFFERENT
#   folder, with its own settings.json/data.db. Same account = same files.
# * Session 0: the service has no UI — no tray icon, no toasts, no floating
#   widget. The web dashboard (when enabled in settings) is its only surface.
# * Do not run the GUI's monitoring and the service's monitoring at the same
#   time against the same database unless you accept duplicate sessions.
#
# This script only registers the service (manual start). Start it with:
#   Start-Service "Network Diagnostic Monitor"

param(
    [Parameter(Mandatory = $true)]
    [string]$PublishDir,
    [string]$UserName = ""   # e.g. ".\Amir" — leave empty for LocalSystem (see caveats above)
)

$ErrorActionPreference = "Stop"
$serviceName = "Network Diagnostic Monitor"
$exe = Join-Path $PublishDir "NetworkDiagnostic.Service.exe"
if (-not (Test-Path $exe)) { throw "Service executable not found: $exe (publish first)" }

$binPath = "`"$exe`""
if ($UserName) {
    # sc.exe create with obj= sets the logon account; the password is prompted
    # by the Service Control Manager flow — supply it via the /password prompt
    # of `sc.exe config` if your environment requires it.
    sc.exe create $serviceName binPath= $binPath obj= $UserName start= demand DisplayName= "Network Diagnostic Monitor"
} else {
    sc.exe create $serviceName binPath= $binPath start= demand DisplayName= "Network Diagnostic Monitor"
}
sc.exe description $serviceName "Continuous network monitoring for Network Diagnostic Suite Professional (headless host)."
Write-Host "Service '$serviceName' created (manual start). Start it with: Start-Service `"$serviceName`""
