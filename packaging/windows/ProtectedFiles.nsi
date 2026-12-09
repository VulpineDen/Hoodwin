Unicode true
RequestExecutionLevel admin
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
  ; Run the embedded file worker from an administrator-owned directory.
  ; Its executable, CLR configuration and DLL search directory must stay together.
  GetTempFileName $1 "$PROGRAMFILES64"
  IfErrors failed
  Delete "$1"
  ClearErrors
  CreateDirectory "$1"
  IfErrors failed
  SetOutPath "$1"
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
