; Run the shipped finish page and shell actions against fixture directories.
Unicode true
RequestExecutionLevel user
Name "Hoodwin"
OutFile "${OUTPUT}"
AutoCloseWindow true
SetFont "Segoe UI" 9
BrandingText "Hoodwin"
!include MUI2.nsh
!include FileFunc.nsh
!include LogicLib.nsh
!include nsDialogs.nsh
!include "${PACKAGING}\InstallerShell.nsh"
!define MUI_ICON "${ICON}"
!define MUI_BGCOLOR "24262D"
!define MUI_TEXTCOLOR "FFFFFF"
!insertmacro MUI_PAGE_INSTFILES
Page custom ShowFinish ApplyFinish
!include "${CATALOG}"
!insertmacro FinishPageFunctions "$EXEDIR\Desktop"

Function .onInit
  StrCpy $INSTDIR "$EXEDIR\Chosen Folder"
  ${GetParameters} $0
  ${GetOptions} $0 "/lang=" $1
  StrCpy $LANGUAGE $1
FunctionEnd

Section
  ${GetParameters} $0
  ${GetOptions} $0 "/remove" $1
  ${IfNot} ${Errors}
    Delete "$INSTDIR\Hoodwin.exe"
    !insertmacro RemoveInstalledLinks "$EXEDIR\Start Menu" "$EXEDIR\Desktop"
  ${Else}
    !insertmacro InstallStartMenuLink "$EXEDIR\Start Menu"
  ${EndIf}
SectionEnd
