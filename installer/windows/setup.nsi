; =============================================================
; Network Diagnostic Suite Professional - NSIS installer v1.2.0
; Installs the full folder-based self-contained build (no temp
; extraction at runtime, fewer antivirus false positives).
; Build:  makensis -DPUBDIR=<path to publish output> [-DOUTDIR=<out dir>] setup.nsi
; This script lives in the Git repository (installer/windows/) and is
; also the script GitHub Actions uses to build the released setup.
; =============================================================
Unicode true
ManifestDPIAware true
RequestExecutionLevel admin

!define APPNAME "Network Diagnostic Suite Professional"
!define APPNAMEFULL "NetworkDiagnosticSuiteProfessional"
!define APPVERSION "1.2.0"
!define COMPANY "Network Diagnostic Suite Project"
!define EXENAME "NetworkDiagnosticSuiteProfessional.exe"
!define ARPKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAMEFULL}"
!define ESTSIZE 0x0003FC00 ; ~261 MB / 1024

!include "MUI2.nsh"
!include "FileFunc.nsh"

!ifndef PUBDIR
  !define PUBDIR "..\..\publish\win-x64"
!endif
!ifndef OUTDIR
  !define OUTDIR "."
!endif

Name "${APPNAME} ${APPVERSION}"
OutFile "${OUTDIR}\NetworkDiagnosticSuite-Setup-v${APPVERSION}.exe"
InstallDir "$PROGRAMFILES64\${APPNAMEFULL}"

!define MUI_ICON "..\..\assets\app.ico"
!define MUI_UNICON "..\..\assets\app.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "Run ${APPNAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Farsi"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  !insertmacro MUI_LANGDLL_DISPLAY
FunctionEnd

Section "Install"
  SetShellVarContext all
  SetOutPath "$INSTDIR"
  File /r "${PUBDIR}\*.*"

  ; Shortcuts (icon taken from the exe itself)
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortCut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}"
  CreateShortCut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}"

  ; Add/Remove Programs registration
  WriteRegStr HKLM "${ARPKEY}" "DisplayName" "${APPNAME} ${APPVERSION}"
  WriteRegStr HKLM "${ARPKEY}" "DisplayVersion" "${APPVERSION}"
  WriteRegStr HKLM "${ARPKEY}" "Publisher" "${COMPANY}"
  WriteRegStr HKLM "${ARPKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${ARPKEY}" "DisplayIcon" "$INSTDIR\${EXENAME}"
  WriteRegStr HKLM "${ARPKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${ARPKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKLM "${ARPKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${ARPKEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${ARPKEY}" "EstimatedSize" ${ESTSIZE}
  WriteUninstaller "$INSTDIR\Uninstall.exe"
SectionEnd

Section "Uninstall"
  SetShellVarContext all
  RMDir /r "$INSTDIR"
  RMDir /r "$SMPROGRAMS\${APPNAME}"
  Delete "$DESKTOP\${APPNAME}.lnk"
  DeleteRegKey HKLM "${ARPKEY}"
SectionEnd
