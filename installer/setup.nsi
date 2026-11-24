; ============================================================
;  Network Diagnostic Suite Professional  -  NSIS installer
;  Compiled by GitHub Actions (run from the repository root):
;      makensis -DAPPVERSION=<version> installer\setup.nsi
;  <version> is derived from the pushed tag and verified against Directory.Build.props.
;  For local builds without -DAPPVERSION the placeholder "0.0.0-local" is used.
;
;  IMPORTANT PATH CONTRACT (must match .github/workflows/installer.yml):
;    - The workflow publishes with:  --output publish   (repo root)
;    - This script reads:            ..\publish\NetworkDiagnosticSuiteProfessional.exe
;      (relative to this file => <repo-root>\publish\)
;    - Since v2.3.0 the GUI publish output also carries the Windows Service
;      host in ..\publish\Service\ (the GUI csproj's PublishServiceHost target
;      publishes the Service project there), installed to $INSTDIR\Service.
;    - Since v2.4.0 the Service host is an OPTIONAL component (components
;      page, selected by default): users who only run the GUI can deselect
;      it and skip its installed footprint. The download itself is unchanged
;      (NSIS always ships every component in the one setup exe).
; ============================================================

Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"

!ifndef APPVERSION
  ; Clearly-marked LOCAL fallback only — CI always passes the real version via -DAPPVERSION.
  !define APPVERSION "0.0.0-local"
!endif

!define APPNAME       "Network Diagnostic Suite Professional"
!define APPSUBKEY     "NetworkDiagnosticSuiteProfessional"
!define EXENAME       "NetworkDiagnosticSuiteProfessional.exe"
!define SVCNAME       "Network Diagnostic Monitor"
!define SRCDIR        "..\publish"
; Versioned installer name — must match .github/workflows/installer.yml and the docs.
!define OUTFILE       "NetworkDiagnosticSuite-Setup-${APPVERSION}.exe"

Name "${APPNAME} ${APPVERSION}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APPSUBKEY}"
InstallDirRegKey HKCU "Software\${APPSUBKEY}" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "Run ${APPNAME} after setup"
; Windows Service note (v2.3.0): this installer runs per-user
; (RequestExecutionLevel user), so it CANNOT register the service — it only
; copies the service files. The finish page says so, and offers the shipped
; README-SERVICE.txt (English + Farsi) with the elevated registration steps.
!define MUI_FINISHPAGE_TEXT "Setup has finished installing ${APPNAME} on your computer.$\r$\n$\r$\nNote (only if you installed the optional Windows Service host component): the service files were copied to the Service subfolder, but the service is NOT registered — registering a Windows service needs elevation and this installer runs per-user. To register it, open an elevated PowerShell in the Service folder and run install-service.ps1 (see README-SERVICE.txt there)."
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\Service\README-SERVICE.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Show the Windows Service setup instructions (registration needs elevation)"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; English is the app language => English is the default installer UI language.
; Farsi is offered as the alternative language in the installer language dialog.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Farsi"

; ------------------------------------------------------------
; v2.4.0: two components on the components page. The app itself is required
; (SectionIn RO); the Windows Service host is optional (selected by default,
; preserving the v2.3.0 behaviour) so GUI-only users can skip its footprint.
Section "Network Diagnostic Suite" SecApp
  SectionIn RO
  SetShellVarContext current

  SetOutPath "$INSTDIR"
  File "${SRCDIR}\${EXENAME}"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Start Menu shortcuts
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"

  ; Desktop shortcut
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"

  ; Registry (per-user, HKCU)
  WriteRegStr HKCU "Software\${APPSUBKEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "DisplayVersion" "${APPVERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "Publisher" "${APPSUBKEY}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "DisplayIcon" "$INSTDIR\${EXENAME}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}" "NoRepair" 1
SectionEnd

; Windows Service host (v2.3.0; optional component since v2.4.0): files
; only — the service exe, its runtime files, install-service.ps1 /
; uninstall-service.ps1 and README-SERVICE.txt, all from the publish
; output's Service\ subfolder. Registration is NOT done here (needs
; elevation; this installer is per-user): the bundled install-service.ps1,
; run from an elevated PowerShell, is the registration path — the finish
; page tells the user exactly that.
Section "Windows Service host" SecService
  SetShellVarContext current

  SetOutPath "$INSTDIR\Service"
  File /r "${SRCDIR}\Service\*.*"
  SetOutPath "$INSTDIR"

  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\Windows Service folder.lnk" "$INSTDIR\Service"
SectionEnd

; Component descriptions (components page). Both installer languages are
; defined so neither shows an empty description.
LangString DESC_SecApp ${LANG_ENGLISH} "The Network Diagnostic Suite Professional application (required)."
LangString DESC_SecApp ${LANG_FARSI} "برنامهٔ Network Diagnostic Suite Professional (اجباری)."
LangString DESC_SecService ${LANG_ENGLISH} "Headless monitoring as a Windows Service: engine, dashboard and notifications without the GUI. Files are copied only — registering the service needs the elevated install-service.ps1 in the Service folder."
LangString DESC_SecService ${LANG_FARSI} "پایش بدون رابط گرافیکی به‌صورت سرویس ویندوز. فقط فایل‌ها کپی می‌شوند؛ ثبت سرویس نیازمند اجرای install-service.ps1 با دسترسی مدیر از پوشهٔ Service است."

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} $(DESC_SecApp)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecService} $(DESC_SecService)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ------------------------------------------------------------
Section "Uninstall"
  SetShellVarContext current

  ; Best-effort service removal (v2.3.0): stop + delete the Windows Service
  ; ONLY if it exists (guarded by the sc query exit code). This uninstaller
  ; runs per-user, so without elevation sc.exe will refuse and the attempt
  ; just logs — the file removal below still proceeds, and the elevated
  ; uninstall-service.ps1 in the Service folder is the reliable deregistration
  ; path (run it BEFORE uninstalling if the service was registered).
  nsExec::ExecToLog 'sc query "${SVCNAME}"'
  Pop $0
  ${If} $0 == 0
    nsExec::ExecToLog 'sc stop "${SVCNAME}"'
    ; v2.5 audit fix: 'sc stop' is asynchronous — wait (bounded, ~20 s) for
    ; the service to actually reach STOPPED before deleting it and removing
    ; its files, instead of racing a still-running service (locked files
    ; made the deletes below silently no-op, leaving a partial install).
    StrCpy $1 0
    ${Do}
      IntOp $1 $1 + 1
      ${If} $1 > 20
        ${ExitDo}
      ${EndIf}
      nsExec::ExecToStack 'cmd /c sc query "${SVCNAME}" | find "STOPPED"'
      Pop $0
      Pop $2
      ${If} $0 == 0
        ${ExitDo}
      ${EndIf}
      Sleep 1000
    ${Loop}
    nsExec::ExecToLog 'sc delete "${SVCNAME}"'
  ${EndIf}

  Delete "$INSTDIR\${EXENAME}"
  RMDir /r "$INSTDIR\Service"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Windows Service folder.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"

  Delete "$DESKTOP\${APPNAME}.lnk"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}"
  DeleteRegKey HKCU "Software\${APPSUBKEY}"
SectionEnd
