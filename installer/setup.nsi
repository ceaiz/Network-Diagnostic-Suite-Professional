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
; ============================================================

Unicode true

!include "MUI2.nsh"

!ifndef APPVERSION
  ; Clearly-marked LOCAL fallback only — CI always passes the real version via -DAPPVERSION.
  !define APPVERSION "0.0.0-local"
!endif

!define APPNAME       "Network Diagnostic Suite Professional"
!define APPSUBKEY     "NetworkDiagnosticSuiteProfessional"
!define EXENAME       "NetworkDiagnosticSuiteProfessional.exe"
!define SRCDIR        "..\publish"
; Versioned installer name — must match .github/workflows/installer.yml and the docs.
!define OUTFILE       "installer\NetworkDiagnosticSuite-Setup-${APPVERSION}.exe"

Name "${APPNAME} ${APPVERSION}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APPSUBKEY}"
InstallDirRegKey HKCU "Software\${APPSUBKEY}" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "Run ${APPNAME} after setup"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; English is the app language => English is the default installer UI language.
; Farsi is offered as the alternative language in the installer language dialog.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Farsi"

; ------------------------------------------------------------
Section "Install"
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

; ------------------------------------------------------------
Section "Uninstall"
  SetShellVarContext current

  Delete "$INSTDIR\${EXENAME}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"

  Delete "$DESKTOP\${APPNAME}.lnk"

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPSUBKEY}"
  DeleteRegKey HKCU "Software\${APPSUBKEY}"
SectionEnd
