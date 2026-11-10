; BB for Windows — installer (NSIS 3, Modern UI 2)
;
;   makensis -DVERSION=1.5.0 -DSOURCE_DIR=..\dist\win-x64 -DOUTPUT=..\dist\BB-Setup.exe BB.nsi
;   add -DFULL=1 -DMODELS_DIR=… -DVOICES_DIR=… for the full edition (speech engine + voices inside).
;
; Installs for the current user (no administrator needed) into
; %LOCALAPPDATA%\Programs\BB. Microsoft's Visual C++ runtime is installed only
; if the PC doesn't have it yet (that step asks Windows for permission).

Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 64
RequestExecutionLevel user
ManifestDPIAware true

!ifndef VERSION
  !define VERSION "1.5.0"
!endif
!define APP_NAME "BB"
!define PUBLISHER "BrainsBalance"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BB"

Name "Brains"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\BB"
InstallDirRegKey HKCU "Software\BrainsBalance\BB" "InstallDir"
BrandingText "Brains ${VERSION} · BrainsBalance"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Brains"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "FileDescription" "Brains — the BrainsBalance buddy"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "© 2026 BrainsBalance"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"

!define MUI_ICON "..\src\BB.Windows\Assets\AppIcon.ico"
!define MUI_UNICON "..\src\BB.Windows\Assets\AppIcon.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Welcome to Brains"
!define MUI_WELCOMEPAGE_TEXT "Brains is your BrainsBalance buddy. It lives next to your cursor, sees your screen when you ask, talks back in English or Persian, points at things and writes for you.$\r$\n$\r$\nHold Ctrl + Win to talk, Right Ctrl to dictate and Alt + Win to write.$\r$\n$\r$\nClick Next to continue."
!define MUI_FINISHPAGE_RUN "$INSTDIR\BB.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open Brains now"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Brains needs 64-bit Windows 10 or Windows 11."
    Abort
  ${EndIf}
FunctionEnd

Section "BB" SectionMain
  ; Close a running BB so its files can be replaced.
  nsExec::Exec 'taskkill /f /im BB.exe'
  nsExec::Exec 'taskkill /f /im whisper-server.exe'
  Sleep 400

  SetOutPath "$INSTDIR"
  File /r "${SOURCE_DIR}\*.*"
!ifdef FULL
  SetOutPath "$INSTDIR\Models"
  File /r "${MODELS_DIR}\*.*"
  SetOutPath "$INSTDIR\Voices"
  File /r "${VOICES_DIR}\*.*"
!endif
  SetOutPath "$INSTDIR"

  ; Microsoft Visual C++ runtime (needed by the speech engine and screen reader).
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64" "Installed"
  SetRegView lastused
  ${If} $0 != 1
    InitPluginsDir
    File "/oname=$PLUGINSDIR\vc_redist.x64.exe" "redist\vc_redist.x64.exe"
    DetailPrint "Installing the Microsoft Visual C++ runtime…"
    ExecShellWait "runas" "$PLUGINSDIR\vc_redist.x64.exe" "/install /quiet /norestart" SW_HIDE
  ${EndIf}

  ; Shortcuts
  ; Shortcuts are called "Brains" (the old "BB" ones are removed).
  Delete "$SMPROGRAMS\BB.lnk"
  Delete "$DESKTOP\BB.lnk"
  CreateShortcut "$SMPROGRAMS\Brains.lnk" "$INSTDIR\BB.exe" "" "$INSTDIR\BB.exe" 0
  CreateShortcut "$DESKTOP\Brains.lnk" "$INSTDIR\BB.exe" "" "$INSTDIR\BB.exe" 0

  ; Refresh Windows' icon cache so the new BB icon shows everywhere right away.
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -show'
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -ClearIconCache'

  ; Uninstaller + Apps & features entry
  WriteUninstaller "$INSTDIR\Uninstall BB.exe"
  WriteRegStr HKCU "Software\BrainsBalance\BB" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Brains"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\BB.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall BB.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://brainsbalance.com"
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /f /im BB.exe'
  nsExec::Exec 'taskkill /f /im whisper-server.exe'
  Sleep 400
  Delete "$SMPROGRAMS\BB.lnk"
  Delete "$DESKTOP\BB.lnk"
  Delete "$SMPROGRAMS\Brains.lnk"
  Delete "$DESKTOP\Brains.lnk"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BB"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  DeleteRegKey HKCU "Software\BrainsBalance\BB"
  RMDir /r "$INSTDIR"
  ; Chats, keys and downloaded models in %APPDATA%\BB and %LOCALAPPDATA%\BB are kept,
  ; so reinstalling BB brings everything back.
SectionEnd
