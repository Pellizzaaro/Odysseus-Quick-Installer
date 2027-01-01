; Odysseus Quick Installer setup. Builds the app on this PC with the C# compiler that ships with Windows.
; Build from the repository root: makensis installer/setup.nsi
Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "Sections.nsh"
Var Update

Name "Odysseus Quick Installer"
OutFile "..\dist\Odysseus-Quick-Installer-0.1.13.exe"
InstallDir "$LOCALAPPDATA\OdysseusTray"
RequestExecutionLevel user
!define MUI_ICON "..\assets\icon.ico"
!define VERSION "0.1.13"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\OdysseusTray"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

!define MUI_WELCOMEPAGE_TEXT "If Odysseus, your private AI app, is not on this PC yet, setup installs it first. Then it adds:$\r$\n$\r$\n- An icon next to the clock that starts and stops it$\r$\n- A desktop panel that shows how hard your PC works$\r$\n$\r$\nSetup keeps your chats and models. Remove it whenever you like.$\r$\n$\r$\nClick Next to continue."
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_SUBTEXT "Tick what you want. If unsure, leave it as it is."
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\OdysseusTray.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open it now"
!define MUI_FINISHPAGE_TEXT "Finished. Look for the gauge icon next to the clock. If you do not see it, click the small ^ arrow there. Right-click the icon to see what it can do."
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_LANGUAGE "English"

!macro BuildApp OUT
  InitPluginsDir
  ; A folder of its own: csc looks in the current folder first, and setup's
  ; System.dll plugin in $PLUGINSDIR is not a .NET library.
  SetOutPath "$PLUGINSDIR\src"
  File "/oname=tray.cs" "..\src\Odysseus.cs"
  File "/oname=wizard.cs" "..\src\SetupWizard.cs"
  File "..\assets\fonts\Outfit.ttf"
  File "..\assets\fonts\Outfit-SemiBold.ttf"
  File "..\assets\icon.ico"
  StrCpy $1 "$WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
  IfFileExists "$1" +3
    MessageBox MB_ICONSTOP "Setup needs a part of Windows that it cannot find:$\r$\n$1" /SD IDOK
    Abort
  nsExec::ExecToLog '"$1" /nologo /target:winexe /platform:x64 "/out:${OUT}" "/win32icon:$PLUGINSDIR\src\icon.ico" "/resource:$PLUGINSDIR\src\Outfit.ttf,Outfit.ttf" "/resource:$PLUGINSDIR\src\Outfit-SemiBold.ttf,Outfit-SemiBold.ttf" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll "$PLUGINSDIR\src\tray.cs" "$PLUGINSDIR\src\wizard.cs"'
  Pop $0
  StrCmp $0 "0" +4
    SetDetailsView show
    MessageBox MB_ICONSTOP "Could not build Odysseus Quick Installer on this PC. Read the last line of the list to see why." /SD IDOK
    Abort
!macroend

Section "Install the app (needed)" SecApp
  SectionIn RO
  !insertmacro BuildApp "$PLUGINSDIR\src\OdysseusTray.exe"
  ; Odysseus first. Nothing is added to the PC until it is there.
  IfSilent 0 check
  StrCmp $Update "1" 0 ready
  check:
  DetailPrint "Checking for Odysseus..."
  ExecWait '"$PLUGINSDIR\src\OdysseusTray.exe" --prepare' $0
  StrCmp $0 "0" ready
    MessageBox MB_ICONINFORMATION "Odysseus is not set up yet, so Odysseus Quick Installer was not installed. Run setup again when you are ready."
    Abort
  ready:

  ; Close earlier versions, not the official Odysseus desktop app.
  nsExec::Exec 'taskkill /F /IM OdysseusTray.exe'
  Pop $0
  nsExec::Exec `"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "Get-Process Odysseus -ErrorAction SilentlyContinue | Where-Object { $$_.Path -eq (Join-Path $$env:USERPROFILE 'odysseus\Odysseus.exe') } | Stop-Process -Force"`
  Pop $0
  Sleep 2000

  CreateDirectory "$INSTDIR"
  ClearErrors
  CopyFiles /SILENT "$PLUGINSDIR\src\OdysseusTray.exe" "$INSTDIR\OdysseusTray.exe"
  IfErrors 0 +3
    MessageBox MB_ICONSTOP "The app could not be copied. Close Odysseus Quick Installer and run setup again." /SD IDOK
    Abort
  SetOutPath "$INSTDIR"

  ; Move the autostart entry and remove the exe left by earlier versions.
  ReadRegStr $0 HKCU "${RUNKEY}" "Odysseus"
  StrCmp $0 '"$PROFILE\odysseus\Odysseus.exe" --startup' 0 +3
    DeleteRegValue HKCU "${RUNKEY}" "Odysseus"
    WriteRegStr HKCU "${RUNKEY}" "OdysseusTray" '"$INSTDIR\OdysseusTray.exe" --startup'
  Delete "$PROFILE\odysseus\Odysseus.exe"

  WriteRegStr HKCU "${UNKEY}" "DisplayName" "Odysseus Quick Installer"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "Odysseus Quick Installer contributors"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\OdysseusTray.exe"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\OdysseusTray.exe" --uninstall'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
SectionEnd

Section "Put a shortcut on the desktop" SecDesktop
  Delete "$DESKTOP\Odysseus Tray.lnk"
  CreateShortcut "$DESKTOP\Odysseus Quick Installer.lnk" "$INSTDIR\OdysseusTray.exe"
SectionEnd

Section "List it in the Start menu" SecMenu
  Delete "$SMPROGRAMS\Odysseus Tray.lnk"
  CreateShortcut "$SMPROGRAMS\Odysseus Quick Installer.lnk" "$INSTDIR\OdysseusTray.exe"
SectionEnd

Section /o "Open when Windows starts" SecStartup
  WriteRegStr HKCU "${RUNKEY}" "OdysseusTray" '"$INSTDIR\OdysseusTray.exe" --startup'
SectionEnd

Section "Show a desktop panel" SecWidget
SectionEnd

; The app reads the last "widget=" line.
Section "-settings"
  StrCmp $Update "1" skip
  StrCpy $1 "0"
  SectionGetFlags ${SecWidget} $0
  IntOp $0 $0 & 1
  StrCmp $0 "1" 0 +2
    StrCpy $1 "1"
  FileOpen $2 "$INSTDIR\tray-settings.txt" a
  FileSeek $2 0 END
  FileWrite $2 "$\r$\nwidget=$1$\r$\n"
  FileClose $2
  skip:
SectionEnd

; Already installed: show the app's settings window (update, change settings or uninstall).
Function .onInit
  ; One setup window at a time.
  System::Call 'kernel32::CreateMutex(p 0, i 0, t "OdysseusTraySetup") p .r1 ?e'
  Pop $0
  StrCmp $0 "183" 0 +3
    MessageBox MB_ICONINFORMATION "Setup already runs. Finish that window first." /SD IDOK
    Abort
  IfSilent done
  IfFileExists "$INSTDIR\OdysseusTray.exe" 0 done
    !insertmacro BuildApp "$PLUGINSDIR\OdysseusTraySettings.exe"
    SetOutPath "$TEMP"
    ExecWait '"$PLUGINSDIR\OdysseusTraySettings.exe" --maintain' $0
    StrCmp $0 "10" 0 quit
    ; Update quietly and keep the settings chosen in the window.
    StrCpy $Update "1"
    SetSilent silent
    !insertmacro UnselectSection ${SecDesktop}
    !insertmacro UnselectSection ${SecMenu}
    !insertmacro UnselectSection ${SecStartup}
    Goto done
  quit:
    Quit
  done:
FunctionEnd

Function .onInstSuccess
  StrCmp $Update "1" 0 +2
    Exec '"$INSTDIR\OdysseusTray.exe"'
FunctionEnd

Function .onInstFailed
  StrCmp $Update "1" 0 +2
    MessageBox MB_ICONSTOP "The update did not finish. Your old version may be missing; run setup again."
FunctionEnd
