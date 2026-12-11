!include Win\COM.nsh

; Keep the exit status in $0 and the complete Unicode detail (including native OS errors) in $1.
!macro RunPackage command
  ClearErrors
  ${If} ${FileExists} "$PLUGINSDIR\Hoodwin.result"
    Delete "$PLUGINSDIR\Hoodwin.result"
  ${EndIf}
  ${If} ${Errors}
    StrCpy $0 26
    StrCpy $1 ""
  ${Else}
    nsExec::ExecToStack '"$PLUGINSDIR\Hoodwin.Package.exe" --wizard "$(LanguageTag)" ${command}'
    Pop $0
    Pop $1
    ClearErrors
    FileOpen $2 "$PLUGINSDIR\Hoodwin.result" r
    ${IfNot} ${Errors}
      StrCpy $1 ""
      ${Do}
        ClearErrors
        FileReadUTF16LE $2 $3
        ${If} ${Errors}
          ${ExitDo}
        ${EndIf}
        StrCpy $1 "$1$3"
      ${Loop}
      FileClose $2
      Delete "$PLUGINSDIR\Hoodwin.result"
    ${EndIf}
    ; A completed removal requires its original installation path before NSIS can acknowledge it.
    ${If} $0 == 33
    ${AndIf} $1 == ""
      StrCpy $0 26
    ${EndIf}
  ${EndIf}
!macroend

; Return the saved target in $3 without asking the shell to resolve or repair it.
!macro ReadLinkTarget link
  StrCpy $3 ""
  ${If} ${FileExists} "${link}"
    !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
    ${If} $0 P<> 0
      ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
      ${If} $1 P<> 0
        ${IPersistFile::Load} $1 '("${link}",${STGM_READ}).r2'
        ${If} $2 = 0
          ${IShellLink::GetPath} $0 '(.r3,${NSIS_MAX_STRLEN},0,0).r2'
          ${If} $2 != 0
            StrCpy $3 ""
          ${EndIf}
        ${EndIf}
        ${IUnknown::Release} $1 ""
      ${EndIf}
      ${IUnknown::Release} $0 ""
    ${EndIf}
  ${EndIf}
!macroend

!macro RemoveInstalledLink link
  !insertmacro ReadLinkTarget "${link}"
  ${If} $3 == "$INSTDIR\Hoodwin.exe"
    Delete "${link}"
  ${EndIf}
!macroend

!macro CreateInstalledLink link
  ; Keep an existing link, including any shortcut key the player assigned.
  !insertmacro ReadLinkTarget "${link}"
  ${If} $3 != "$INSTDIR\Hoodwin.exe"
  ${AndIfNot} ${FileExists} "${link}"
    SetOutPath "$INSTDIR"
    ClearErrors
    CreateShortcut "${link}" "$INSTDIR\Hoodwin.exe"
    IfErrors +2
    StrCpy $3 "$INSTDIR\Hoodwin.exe"
  ${EndIf}
  ${If} $3 != "$INSTDIR\Hoodwin.exe"
    MessageBox MB_ICONEXCLAMATION "$(^ErrorCreatingShortcut)${link}" /SD IDOK
  ${EndIf}
!macroend

!macro InstallStartMenuLink menu
  !insertmacro CreateInstalledLink "${menu}\Hoodwin.lnk"
  ${If} $3 == "$INSTDIR\Hoodwin.exe"
    !insertmacro RemoveInstalledLink "${menu}\Hoodwin (classic test).lnk"
  ${EndIf}
!macroend

!macro RemoveInstalledLinks menu desktop
  !insertmacro RemoveInstalledLink "${menu}\Hoodwin.lnk"
  !insertmacro RemoveInstalledLink "${menu}\Hoodwin (classic test).lnk"
  !insertmacro RemoveInstalledLink "${desktop}\Hoodwin.lnk"
!macroend

!macro FinishPageFunctions desktop
  Var LaunchCheckbox
  Var DesktopCheckbox

  Function ShowFinish
    IfAbort 0 +2
    Abort
    !insertmacro MUI_HEADER_TEXT "$(MUI_TEXT_FINISH_TITLE)" "$(MUI_TEXT_FINISH_SUBTITLE)"
    nsDialogs::Create 1018
    Pop $0
    ${NSD_CreateCheckbox} 0 8u 100% 18u "$(LaunchHoodwin)"
    Pop $LaunchCheckbox
    ${NSD_Check} $LaunchCheckbox
    ${NSD_CreateCheckbox} 0 32u 100% 18u "$(DesktopShortcut)"
    Pop $DesktopCheckbox
    ${NSD_Check} $DesktopCheckbox
    nsDialogs::Show
  FunctionEnd

  Function ApplyFinish
    ${NSD_GetState} $DesktopCheckbox $0
    ${If} $0 == ${BST_CHECKED}
      !insertmacro CreateInstalledLink "${desktop}\Hoodwin.lnk"
    ${EndIf}
    ${NSD_GetState} $LaunchCheckbox $0
    ${If} $0 == ${BST_CHECKED}
      SetOutPath "$INSTDIR"
      ClearErrors
      Exec '"$INSTDIR\Hoodwin.exe"'
      ${If} ${Errors}
        MessageBox MB_ICONEXCLAMATION "$(LaunchFailed)$\r$\n$INSTDIR\Hoodwin.exe"
      ${EndIf}
    ${EndIf}
  FunctionEnd
!macroend
