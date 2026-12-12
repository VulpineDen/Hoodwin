Unicode true
RequestExecutionLevel user
SilentInstall silent
Name "Hoodwin rejection probe"
OutFile "${OUTPUT}"
!include MUI2.nsh
!include LogicLib.nsh
!include FileFunc.nsh
!include "${PACKAGING}\InstallerShell.nsh"
!insertmacro MUI_PAGE_INSTFILES
!include "${CATALOG}"

!macro CheckReason scenario
  ; Leave a stale response between invocations to verify it never replaces the current result.
  FileOpen $4 "$PLUGINSDIR\Hoodwin.result" w
  FileWriteUTF16LE $4 "stale"
  FileClose $4
  !insertmacro RunPackage '"${WORKER}" ${scenario} "$EXEDIR\${FIXTURE}\${scenario}"'
  FileOpen $4 "$EXEDIR\$(LanguageTag)-${scenario}.txt" w
  FileWriteUTF16LE $4 "$0$\r$\n$1"
  FileClose $4
!macroend

; NSIS applies $LANGUAGE after .onInit, as it does after the shipping language picker.
Function .onInit
  ${GetParameters} $0
  ${GetOptions} $0 "/lang=" $1
  StrCpy $LANGUAGE $1
FunctionEnd

Section
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "/oname=Hoodwin.Package.exe" "${HOST}"
  !insertmacro CheckReason collision
  !insertmacro CheckReason profile
  !insertmacro CheckReason owner
  !insertmacro CheckReason native
  !insertmacro CheckReason empty-receipt
SectionEnd
