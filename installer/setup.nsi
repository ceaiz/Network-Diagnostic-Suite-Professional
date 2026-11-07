; =============================================================
;  Network Diagnostic Suite Professional - NSIS installer
;  Version 1.2.0 (final & complete) - Farsi UI, Unicode
;  Build:  makensis -DPUBDIR=<publish-output-dir> setup.nsi
; =============================================================

!ifndef APPVERSION
  !define APPVERSION "1.2.0"
!endif
!define APPNAME     "Network Diagnostic Suite Professional"
!define PUBLISHER   "NetworkDiagnosticSuite Professional"
!define EXENAME     "NetworkDiagnosticSuiteProfessional.exe"
!define REGKEY      "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetworkDiagnosticSuiteProfessional"
!define COMPANYKEY  "Software\NetworkDiagnosticSuiteProfessional"

Unicode true
ManifestDPIAware true
RequestExecutionLevel admin
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

VIProductVersion "1.2.0.0"
VIFileVersion "1.2.0.0"
VIAddVersionKey /LANG=1065 "ProductName" "${APPNAME}"
VIAddVersionKey /LANG=1065 "FileDescription" "Network Diagnostic Suite Professional Setup"
VIAddVersionKey /LANG=1065 "FileVersion" "${APPVERSION}.0"
VIAddVersionKey /LANG=1065 "ProductVersion" "${APPVERSION}.0"
VIAddVersionKey /LANG=1065 "LegalCopyright" "MIT License"
VIAddVersionKey /LANG=1065 "CompanyName" "${PUBLISHER}"

Name "${APPNAME} ${APPVERSION}"
OutFile "NetworkDiagnosticSuite-Setup.exe"
InstallDir "$PROGRAMFILES64\${APPNAME}"
InstallDirRegKey HKLM "${COMPANYKEY}" "InstallDir"

!define MUI_ICON "..\assets\app.ico"
!define MUI_UNICON "..\assets\app.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "اجرای برنامه بعد از نصب"
!define MUI_WELCOMEPAGE_TITLE "به نصب خوش آمدید"
!define MUI_FINISHPAGE_TITLE "نصب تکمیل شد"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; Farsi first = default UI language (no language picker dialog).
!insertmacro MUI_LANGUAGE "Farsi"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Section "Install" SecInstall
  SetOutPath "$INSTDIR"
  File "${PUBDIR}\${EXENAME}"

  SetOutPath "$INSTDIR\LatoFont"
  File /nonfatal "${PUBDIR}\LatoFont\*.ttf"
  File /nonfatal "${PUBDIR}\LatoFont\OFL.txt"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Start menu + desktop shortcuts
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortCut  "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXENAME}"

  ; Add/Remove Programs registration
  WriteRegStr   HKLM "${REGKEY}" "DisplayName"     "${APPNAME} ${APPVERSION}"
  WriteRegStr   HKLM "${REGKEY}" "DisplayVersion"  "${APPVERSION}"
  WriteRegStr   HKLM "${REGKEY}" "Publisher"       "${PUBLISHER}"
  WriteRegStr   HKLM "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKLM "${REGKEY}" "DisplayIcon"     "$INSTDIR\${EXENAME}"
  WriteRegStr   HKLM "${REGKEY}" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegStr   HKLM "${REGKEY}" "QuietUninstallString" "$INSTDIR\Uninstall.exe /S"
  WriteRegDWORD HKLM "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${REGKEY}" "NoRepair" 1
  WriteRegStr   HKLM "${COMPANYKEY}" "InstallDir" "$INSTDIR"

  ; Estimated size (KB) written after install completes
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKLM "${REGKEY}" "EstimatedSize" $0
SectionEnd

Section "Uninstall"
  Delete "$INSTDIR\${EXENAME}"
  Delete "$INSTDIR\LatoFont\*.ttf"
  Delete "$INSTDIR\LatoFont\OFL.txt"
  RMDir  "$INSTDIR\LatoFont"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir  "$INSTDIR"

  Delete "$DESKTOP\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall.lnk"
  RMDir  "$SMPROGRAMS\${APPNAME}"

  DeleteRegKey HKLM "${REGKEY}"
  DeleteRegKey HKLM "${COMPANYKEY}"

  ; User data under %APPDATA% is intentionally kept so a reinstall keeps history.
SectionEnd
