; Cantibeam Windows installer (NSIS 3).
; Build with build/build-installer.ps1, or:
;   makensis /DVERSION=2027.1 /DFILE_VERSION=2027.1.0.0 /DSOURCE_DIR=..\artifacts\publish\win-x64 installer\cantibeam.nsi

Unicode true
SetCompressor /SOLID lzma
ManifestDPIAware true

!ifndef VERSION
  !define VERSION "2027.1"
!endif
; Windows version resources need exactly four numbers.
!ifndef FILE_VERSION
  !define FILE_VERSION "2027.1.0.0"
!endif
!ifndef REPOSITORY_URL
  !define REPOSITORY_URL "https://github.com/dib0/Cantibeam"
!endif
!ifndef SOURCE_DIR
  !define SOURCE_DIR "..\artifacts\publish\win-x64"
!endif
!ifndef OUTPUT_DIR
  !define OUTPUT_DIR "..\artifacts\installer"
!endif

!define APP_NAME "Cantibeam"
!define APP_EXE "Cantibeam.exe"
!define PUBLISHER "Cantibeam contributors"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}"
!define PROGID "Cantibeam.Schedule"

!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

Name "${APP_NAME} ${VERSION}"
OutFile "${OUTPUT_DIR}\cantibeam-${VERSION}-win-x64-setup.exe"

; Signing (build-installer.ps1 passes SIGN_SCRIPT when a certificate is given): the uninstaller is signed
; before it is packed into the installer, then the installer itself.
!ifdef SIGN_SCRIPT
  !if ${NSIS_PACKEDVERSION} < 0x03008000
    !error "Signing the uninstaller needs NSIS 3.08 or later."
  !endif
  !finalize 'pwsh -NoProfile -ExecutionPolicy Bypass -File "${SIGN_SCRIPT}" "%1"' = 0
  !uninstfinalize 'pwsh -NoProfile -ExecutionPolicy Bypass -File "${SIGN_SCRIPT}" "%1"' = 0
!endif
InstallDir "$PROGRAMFILES64\${APP_NAME}"
InstallDirRegKey HKLM "Software\${APP_NAME}" "InstallDir"
RequestExecutionLevel admin
BrandingText "${APP_NAME} ${VERSION}"

VIProductVersion "${FILE_VERSION}"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${FILE_VERSION}"
VIAddVersionKey "FileDescription" "${APP_NAME} installer"
VIAddVersionKey "LegalCopyright" "GPL-3.0. Based on Quelea."
VIAddVersionKey "CompanyName" "${PUBLISHER}"

!define MUI_ICON "..\src\Cantibeam.App\Assets\cantibeam.ico"
!define MUI_UNICON "..\src\Cantibeam.App\Assets\cantibeam.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${APP_NAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Dutch"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "${APP_NAME} requires 64-bit Windows."
    Abort
  ${EndIf}
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Section "!${APP_NAME}" SecMain
  SectionIn RO
  ; Close a running copy so its executable can be replaced.
  nsExec::Exec 'taskkill /IM "${APP_EXE}" /F'

  SetOutPath "$INSTDIR"
  File "${SOURCE_DIR}\${APP_EXE}"
  ; VLC's libraries for video and audio playback (a fresh copy, so no stale plugins remain).
  RMDir /r "$INSTDIR\libvlc"
  File /r "${SOURCE_DIR}\libvlc"
  File "/oname=LICENSE.txt" "..\LICENSE"
  File "/oname=README.md" "..\README.md"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe"

  WriteRegStr HKLM "Software\${APP_NAME}" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr HKLM "${UNINSTALL_KEY}" "URLInfoAbout" "${REPOSITORY_URL}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "URLUpdateInfo" "${REPOSITORY_URL}/releases"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "HelpLink" "${REPOSITORY_URL}/issues"
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "EstimatedSize" "$0"
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
SectionEnd

Section "Open .cbschedule files with ${APP_NAME}" SecAssoc
  WriteRegStr HKLM "Software\Classes\.cbschedule" "" "${PROGID}"
  WriteRegStr HKLM "Software\Classes\${PROGID}" "" "Cantibeam schedule"
  WriteRegStr HKLM "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKLM "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

LangString DESC_Main ${LANG_ENGLISH} "The ${APP_NAME} application."
LangString DESC_Main ${LANG_DUTCH} "Het programma ${APP_NAME}."
LangString DESC_Desktop ${LANG_ENGLISH} "Put a shortcut on the desktop."
LangString DESC_Desktop ${LANG_DUTCH} "Een snelkoppeling op het bureaublad plaatsen."
LangString DESC_Assoc ${LANG_ENGLISH} "Double-click a schedule file to open it in ${APP_NAME}."
LangString DESC_Assoc ${LANG_DUTCH} "Dubbelklik op een liturgiebestand om het in ${APP_NAME} te openen."

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_Main)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} $(DESC_Desktop)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecAssoc} $(DESC_Assoc)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  nsExec::Exec 'taskkill /IM "${APP_EXE}" /F'
  Delete "$INSTDIR\${APP_EXE}"
  RMDir /r "$INSTDIR\libvlc"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"
  Delete "$DESKTOP\${APP_NAME}.lnk"

  ; Only remove the association if it still points at us.
  ReadRegStr $0 HKLM "Software\Classes\.cbschedule" ""
  ${If} $0 == "${PROGID}"
    DeleteRegKey HKLM "Software\Classes\.cbschedule"
  ${EndIf}
  DeleteRegKey HKLM "Software\Classes\${PROGID}"
  DeleteRegKey HKLM "${UNINSTALL_KEY}"
  DeleteRegKey HKLM "Software\${APP_NAME}"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  ; Songs, schedules and settings in %APPDATA%\Cantibeam are deliberately kept.
SectionEnd
