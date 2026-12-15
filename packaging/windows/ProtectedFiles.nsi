Unicode true
!ifdef INSTALL
  ; Setup requests runas explicitly when the destination requires it.
  RequestExecutionLevel user
  ; The worker already contains a compressed ZIP.
  SetCompress off
!else
  RequestExecutionLevel admin
!endif
SilentInstall silent
AutoCloseWindow true
Name "Hoodwin"
OutFile "${OUTPUT}"
Icon "${ICON}"
!include FileFunc.nsh
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Hoodwin"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "FileDescription" "Hoodwin program file maintenance"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "LegalCopyright" "Hoodwin"

Section
  !ifdef INSTALL
    ; Choose the scratch directory using the actual token, never a caller flag.
    System::Call 'shell32::IsUserAnAdmin() i.r0'
    StrCmp $0 0 player
  !endif
  ; Run the embedded file worker from an administrator-owned directory.
  ; Its executable, CLR configuration and DLL search directory must stay together.
  GetTempFileName $1 "$PROGRAMFILES64"
  IfErrors failed
  Delete "$1"
  ClearErrors
  CreateDirectory "$1"
  IfErrors failed
  !ifdef INSTALL
    Goto extract
    player:
    InitPluginsDir
    StrCpy $1 "$PLUGINSDIR"
    extract:
  !endif
  SetOutPath "$1"
  IfErrors failed
  File "/oname=Hoodwin.Package.exe" "${WORKER}"
  ${GetParameters} $0
  ExecWait '"$1\Hoodwin.Package.exe" files $0' $2
  IfErrors 0 +2
  StrCpy $2 1
  SetOutPath "$SYSDIR"
  Delete "$1\Hoodwin.Package.exe"
  RMDir "$1"
  SetErrorLevel $2
  Quit
  failed:
  SetErrorLevel 1
SectionEnd
