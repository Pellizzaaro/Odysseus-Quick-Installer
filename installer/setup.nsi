; Odysseus Quick Installer setup. Builds the app on this PC with the C# compiler that ships with Windows.
; Build from the repository root: makensis installer/setup.nsi
Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "Sections.nsh"
Var Update
Var Open

Name "Odysseus Quick Installer"
OutFile "..\dist\Odysseus-Quick-Installer-0.1.25.exe"
InstallDir "$LOCALAPPDATA\OdysseusTray"
RequestExecutionLevel user
!define MUI_ICON "..\assets\icon.ico"
; Setup's own pages use Outfit; .onInit loads it from setup itself before they appear.
SetFont "Outfit" 10
!define VERSION "0.1.25"
VIProductVersion "0.1.25.0"
VIAddVersionKey "ProductName" "Odysseus Quick Installer"
VIAddVersionKey "FileDescription" "Odysseus Quick Installer"
VIAddVersionKey "CompanyName" "Luiz Pellizzaro"
VIAddVersionKey "LegalCopyright" "Copyright 2027 Luiz Pellizzaro"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
BrandingText "Odysseus Quick Installer ${VERSION}"
!define MUI_WELCOMEFINISHPAGE_BITMAP "..\assets\setup-side.bmp"
; Without this Windows enlarges the whole window as a picture on scaled screens.
ManifestDPIAware true
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\OdysseusTray"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

!define MUI_WELCOMEPAGE_TITLE "Set up Odysseus Quick Installer"
!define MUI_WELCOMEPAGE_TEXT "Install Odysseus, start or stop it from the tray, and watch how hard your PC works."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ShowWelcome
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "Choose what to add"
!define MUI_PAGE_HEADER_SUBTEXT "If unsure, leave it as it is."
!define MUI_COMPONENTSPAGE_TEXT_TOP "Tick what you want, then press Install."
!define MUI_COMPONENTSPAGE_TEXT_COMPLIST "Add:"
!insertmacro MUI_PAGE_COMPONENTS
!define MUI_PAGE_HEADER_TEXT "Preparing"
!define MUI_PAGE_HEADER_SUBTEXT "Keep this window open. A new window opens soon."
!insertmacro MUI_PAGE_INSTFILES
; No finish page: the app's own window says what to do next, and setup then closes by itself.
AutoCloseWindow true
ShowInstDetails show
!insertmacro MUI_LANGUAGE "English"

; The side picture is four times the size it shows at. NSIS would drop pixels to shrink it,
; so draw it again with smooth (halftone) scaling at the exact size of its place.
!macro SharpPicture CONTROL
  System::Call '*(i,i,i,i) p.r0'
  System::Call 'user32::GetClientRect(p ${CONTROL}, p r0)'
  System::Call '*$0(i,i,i.r1,i.r2)'
  System::Free $0
  System::Call 'user32::LoadImage(p 0, t "$PLUGINSDIR\modern-wizard.bmp", i 0, i 0, i 0, i 0x10) p.r3'
  System::Call 'user32::GetDC(p 0) p.r4'
  System::Call 'gdi32::CreateCompatibleDC(p r4) p.r5'
  System::Call 'gdi32::CreateCompatibleDC(p r4) p.r6'
  System::Call 'gdi32::CreateCompatibleBitmap(p r4, i r1, i r2) p.r7'
  System::Call 'gdi32::SelectObject(p r5, p r3) p.r8'
  System::Call 'gdi32::SelectObject(p r6, p r7) p.r9'
  System::Call 'gdi32::SetStretchBltMode(p r6, i 4)'
  System::Call 'gdi32::SetBrushOrgEx(p r6, i 0, i 0, p 0)'
  System::Call 'gdi32::StretchBlt(p r6, i 0, i 0, i r1, i r2, p r5, i 0, i 0, i 656, i 1256, i 0x00CC0020)'
  System::Call 'gdi32::SelectObject(p r5, p r8)'
  System::Call 'gdi32::SelectObject(p r6, p r9)'
  System::Call 'gdi32::DeleteDC(p r5)'
  System::Call 'gdi32::DeleteDC(p r6)'
  System::Call 'user32::ReleaseDC(p 0, p r4)'
  System::Call 'gdi32::DeleteObject(p r3)'
  SendMessage ${CONTROL} 0x0172 0 $7
!macroend

Function ShowWelcome
  !insertmacro SharpPicture $mui.WelcomePage.Image
FunctionEnd

; One plain line in the list; the commands themselves stay hidden.
!macro Say TEXT
  SetDetailsPrint both
  DetailPrint "${TEXT}"
  SetDetailsPrint none
!macroend

; A bar that keeps moving (1) while the time left is unknown, or the normal one (0).
!macro Moving ON
  FindWindow $R0 "#32770" "" $HWNDPARENT
  GetDlgItem $R0 $R0 1004
  System::Call 'user32::GetWindowLong(p R0, i -16) i.R1'
  !if ${ON} = 1
    IntOp $R1 $R1 | 8
  !else
    SendMessage $R0 0x40A 0 0
    IntOp $R1 $R1 & 0xFFFFFFF7
  !endif
  System::Call 'user32::SetWindowLong(p R0, i -16, i R1)'
  !if ${ON} = 1
    SendMessage $R0 0x40A 1 30
  !endif
!macroend

!macro BuildApp OUT
  InitPluginsDir
  SetDetailsPrint none ; InitPluginsDir turns the printing back on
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
  SetDetailsPrint listonly ; shows compiler errors, if any
  nsExec::ExecToLog '"$1" /nologo /target:winexe /platform:x64 "/out:${OUT}" "/win32icon:$PLUGINSDIR\src\icon.ico" "/resource:$PLUGINSDIR\src\Outfit.ttf,Outfit.ttf" "/resource:$PLUGINSDIR\src\Outfit-SemiBold.ttf,Outfit-SemiBold.ttf" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll "$PLUGINSDIR\src\tray.cs" "$PLUGINSDIR\src\wizard.cs"'
  Pop $0
  StrCmp $0 "0" +4
    SetDetailsView show
    MessageBox MB_ICONSTOP "Could not build Odysseus Companion on this PC. Read the last line of the list to see why." /SD IDOK
    Abort
!macroend

Section "Odysseus Companion (required)" SecApp
  SectionIn RO
  !insertmacro Moving 1
  !insertmacro Say "Building the app on your PC. This takes a few seconds..."
  !insertmacro BuildApp "$PLUGINSDIR\src\OdysseusTray.exe"
  ; Odysseus first. Nothing is added to the PC until it is there.
  IfSilent 0 check
  StrCmp $Update "1" 0 ready
  check:
  !insertmacro MUI_HEADER_TEXT "Setting up Odysseus" "Follow the window that opens. Keep this one open; it waits for you."
  !insertmacro Say "Built the app."
  !insertmacro Say "Checking what your PC already has..."
  !insertmacro Say "If Odysseus is missing, a new window asks how to install it."
  !insertmacro Say "This window continues by itself when that one is done."
  ExecWait '"$PLUGINSDIR\src\OdysseusTray.exe" --prepare' $0
  StrCpy $Open "1"
  StrCmp $0 "0" ready
  StrCpy $Open "0"
  StrCmp $0 "2" ready
  StrCmp $0 "3" 0 +2
    Quit
    MessageBox MB_ICONINFORMATION "Odysseus is not set up yet, so Odysseus Companion was not installed. Run setup again when you are ready."
    Abort
  ready:
  !insertmacro MUI_HEADER_TEXT "Finishing" "Keep this window open. It closes by itself."
  !insertmacro Say "Odysseus is ready."
  !insertmacro Say "Adding Odysseus Companion..."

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
    MessageBox MB_ICONSTOP "The app could not be copied. Close Odysseus Companion and run setup again." /SD IDOK
    Abort
  SetOutPath "$INSTDIR"

  ; Move the autostart entry and remove the exe left by earlier versions.
  ReadRegStr $0 HKCU "${RUNKEY}" "Odysseus"
  StrCmp $0 '"$PROFILE\odysseus\Odysseus.exe" --startup' 0 +3
    DeleteRegValue HKCU "${RUNKEY}" "Odysseus"
    WriteRegStr HKCU "${RUNKEY}" "OdysseusTray" '"$INSTDIR\OdysseusTray.exe" --startup'
  Delete "$PROFILE\odysseus\Odysseus.exe"

  WriteRegStr HKCU "${UNKEY}" "DisplayName" "Odysseus Companion"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "Luiz Pellizzaro"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\OdysseusTray.exe"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\OdysseusTray.exe" --uninstall'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  !insertmacro Say "Adding the desktop shortcut..."
  Delete "$DESKTOP\Odysseus Tray.lnk"
  Delete "$DESKTOP\Odysseus Quick Installer.lnk"
  CreateShortcut "$DESKTOP\Odysseus Companion.lnk" "$INSTDIR\OdysseusTray.exe"
SectionEnd

Section "Start menu entry" SecMenu
  !insertmacro Say "Adding the Start menu entry..."
  Delete "$SMPROGRAMS\Odysseus Tray.lnk"
  Delete "$SMPROGRAMS\Odysseus Quick Installer.lnk"
  CreateShortcut "$SMPROGRAMS\Odysseus Companion.lnk" "$INSTDIR\OdysseusTray.exe"
SectionEnd

Section /o "Open when Windows starts" SecStartup
  WriteRegStr HKCU "${RUNKEY}" "OdysseusTray" '"$INSTDIR\OdysseusTray.exe" --startup'
SectionEnd

Section "Desktop widget" SecWidget
SectionEnd

; The app reads the last "widget=" line.
Section "-settings"
  !insertmacro Moving 0
  !insertmacro Say "Saving your choices..."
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
  InitPluginsDir
  SetOutPath "$PLUGINSDIR\font"
  File "..\assets\fonts\Outfit.ttf"
  System::Call 'gdi32::AddFontResourceExW(w "$PLUGINSDIR\font\Outfit.ttf", i 0x10, p 0)'
  SetOutPath "$TEMP"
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

; Let go of the font so that setup can delete its temporary files.
Function .onGUIEnd
  System::Call 'gdi32::RemoveFontResourceExW(w "$PLUGINSDIR\font\Outfit.ttf", i 0x10, p 0)'
FunctionEnd

Function .onInstSuccess
  StrCmp $Update "1" open
  StrCmp $Open "1" 0 done
  open:
    Exec '"$INSTDIR\OdysseusTray.exe"'
  done:
FunctionEnd

Function .onInstFailed
  StrCmp $Update "1" 0 +2
    MessageBox MB_ICONSTOP "The update did not finish. Your old version may be missing; run setup again."
FunctionEnd
