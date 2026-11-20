# Removes the Network Diagnostic Monitor Windows Service (v2.2.0).
# Run from an ELEVATED PowerShell. The service is stopped first; its settings
# and database (%AppData%\NetworkDiagnosticSuiteProfessional) are left in
# place — delete that folder manually if you want a full removal.
$ErrorActionPreference = "Stop"
$serviceName = "Network Diagnostic Monitor"
Stop-Service $serviceName -ErrorAction SilentlyContinue
sc.exe delete $serviceName
Write-Host "Service '$serviceName' deleted."
