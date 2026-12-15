Unicode true
ManifestDPIAware true
ManifestSupportedOS all
RequestExecutionLevel user
Name "Hoodwin"
BrandingText "Hoodwin"
SetFont "Segoe UI" 9
OutFile "${OUTPUT}"
InstallDir "$PROGRAMFILES64\Hoodwin"
!ifdef GENERATOR
  SetCompressor /SOLID lzma
!else
  SetCompressor lzma
!endif
!include MUI2.nsh
!include LogicLib.nsh
!include WordFunc.nsh
!include FileFunc.nsh
!include nsDialogs.nsh
!include x64.nsh
!include WinVer.nsh
!include InstallerShell.nsh
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Hoodwin.ClassicInstallerTest"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_BGCOLOR "24262D"
!define MUI_TEXTCOLOR "FFFFFF"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Hoodwin"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "FileDescription" "Hoodwin Setup"
VIAddVersionKey "LegalCopyright" "Hoodwin"
Var Choice
!ifdef GENERATOR
Var DeleteRadio
!define SESSION_ERROR "$(RemovalSession)"
!else
Var CurrentVersion
Var InstalledRoot
!define SESSION_ERROR '$(StartAsPlayer)$\r$\n$\"$EXEPATH$\"'
!endif

!ifdef GENERATOR
UninstPage custom un.DataChoice un.ReadDataChoice
!insertmacro MUI_UNPAGE_INSTFILES
!else
!define MUI_PAGE_HEADER_TEXT "Microsoft .NET / Windows SDK"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW DisplayTerms
!insertmacro MUI_PAGE_LICENSE "${TERMS}"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW DisplayDestination
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE RetainDestination
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
AutoCloseWindow true
Page custom ShowFinish ApplyFinish
!endif
!include "${CATALOG}"

!macro ExtractHelpers
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "/oname=Hoodwin.Package.exe" "${WORKER}"
  !ifndef GENERATOR
    ; Copy the already compressed archive without a second solid stream in TEMP.
    SetCompress off
  !endif
  File "/oname=Hoodwin.Files.exe" "${PROTECTED_WORKER}"
  !ifndef GENERATOR
    SetCompress auto
  !endif
!macroend

!macro PickLanguage
  ; A fresh installation has no registry record. Check only this helper's launch.
  ClearErrors
  ${If} ${Silent}
    ExecWait '"$PLUGINSDIR\Hoodwin.Package.exe" language' $0
  ${Else}
    System::Call 'kernel32::GetCurrentProcessId() i.r1'
    ExecWait '"$PLUGINSDIR\Hoodwin.Package.exe" pick $1' $0
  ${EndIf}
  IfErrors 0 +2
  Abort
  StrCmp $0 0 0 +2
  Abort
  StrCpy $LANGUAGE $0
!macroend

!macro EnterPlayerSession
  !insertmacro ExtractHelpers
  System::Call 'shell32::IsUserAnAdmin() i.r0'
  ${If} $0 != 0
    ${IfNot} ${Silent}
      ${GetParameters} $0
      ClearErrors
      ${GetOptions} $0 "/HoodwinDesktop" $1
      ${If} ${Errors}
        ClearErrors
        !ifdef GENERATOR
          ExecWait '"$PLUGINSDIR\Hoodwin.Package.exe" desktop-uninstall "$INSTDIR"' $0
        !else
          ; A final backslash would escape the closing quote in the worker's argv.
          StrCpy $2 $INSTDIR
          StrCpy $3 $2 1 -1
          ${If} $3 == "\"
            StrCpy $2 "$2."
          ${EndIf}
          ExecWait '"$PLUGINSDIR\Hoodwin.Package.exe" desktop-install "$EXEPATH" "$2"' $0
        !endif
        ${IfNot} ${Errors}
        ${AndIf} $0 == 0
          SetErrorLevel 0
          Quit
        ${EndIf}
      ${EndIf}
      !insertmacro PickLanguage
      MessageBox MB_OK|MB_ICONSTOP|MB_SETFOREGROUND|MB_TOPMOST "${SESSION_ERROR}"
    ${EndIf}
    SetErrorLevel 27
    Quit
  ${EndIf}
!macroend

!macro ShowFirstPage
  ; Consume any initial minimized show state before requesting normal activation.
  ShowWindow $HWNDPARENT ${SW_SHOW}
  ShowWindow $HWNDPARENT ${SW_RESTORE}
  BringToFront
!macroend

!macro FinishProfileRemoval site
  finishProfile${site}:
  !insertmacro RunPackage 'finish-profile "$INSTDIR"'
  ${If} $0 != 0
    StrCpy $2 "$(Failure) ($0)$\r$\n$1"
    ${If} $0 == 32
      StrCpy $2 "$(ProfileCleanupPending)$\r$\n$\r$\n$1"
    ${EndIf}
    DetailPrint "$2"
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$2" /SD IDCANCEL IDRETRY finishProfile${site}
    SetErrorLevel 1
    Quit
  ${EndIf}
!macroend

!macro CompleteRemovedInstallation site
  ; $1 is the installation path recorded by the player before the profile was staged.
  StrCpy $INSTDIR $1
  ${IfNot} ${FileExists} "$INSTDIR\Hoodwin.exe"
    !insertmacro RemoveInstalledLinks "$SMPROGRAMS" "$DESKTOP"
    ReadRegStr $2 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $2 == $INSTDIR
      DeleteRegKey HKCU "${UNINSTALL_KEY}"
    ${EndIf}
  ${EndIf}
  !insertmacro FinishProfileRemoval ${site}
!macroend

!macro FinishRecoveredRemoval site
  !insertmacro CompleteRemovedInstallation ${site}
  SetErrorLevel 0
  Quit
!macroend

; A committed removal may have deleted Uninstall.exe before a profile cleanup was interrupted.
; Opening either wizard finishes that work before offering a new installation or maintenance action.
!macro ResumeProfileRemoval
  resumeProfile:
  !insertmacro RunPackage 'resume-profile'
  ${If} $0 == 33
    !insertmacro FinishRecoveredRemoval OnInit
  ${ElseIf} $0 != 0
    StrCpy $2 "$(Failure) ($0)$\r$\n$1"
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$2" /SD IDCANCEL IDRETRY resumeProfile
    SetErrorLevel 1
    Quit
  ${EndIf}
!macroend

!macro RunMaintenance mode
  retry:
  StrCpy $0 ""
  !if "${mode}" == "install"
    ${IfNot} ${Silent}
      StrCpy $0 " --replace-existing $HWNDPARENT"
    ${EndIf}
  !endif
  !insertmacro RunPackage '${mode} "$INSTDIR" "$Choice"$0'
  ${If} $0 == 33
    !if "${mode}" == "uninstall"
      !insertmacro CompleteRemovedInstallation Maintenance
    !else
      !insertmacro FinishRecoveredRemoval Maintenance
    !endif
  ${ElseIf} $0 != 0
    !if "${mode}" == "install"
      ; The player chose Cancel in the file replacement dialog.
      !define FILE_CONFLICT_CANCELLED 31
      ${If} $0 == ${FILE_CONFLICT_CANCELLED}
        SetErrorLevel 1
        Quit
      ${EndIf}
      ${If} $0 == 24
        DetailPrint "$(Prerequisite) $1"
        IfSilent failed
        ClearErrors
        ExecWait '"$PLUGINSDIR\Hoodwin.Package.exe" recover "$Choice" $0' $3
        IfErrors failed
        StrCmp $3 0 retry
        StrCmp $3 $0 0 failed
        SetErrorLevel 1
        Quit
      ${EndIf}
    !endif
    StrCpy $2 "$(Failure) ($0)$\r$\n$1"
    ${Select} $0
      ${Case} 21
        StrCpy $2 "$(CloseApp)"
      ${Case} 27
        StrCpy $2 "${SESSION_ERROR}"
      ${Case} 29
        StrCpy $2 "$(FileBusy)$\r$\n$1"
      ${Case} 30
        StrCpy $2 "$(ManualExit)"
    ${EndSelect}
    DetailPrint "$2"
    IfSilent failed
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION|MB_SETFOREGROUND "$2" IDRETRY retry
    failed:
    SetErrorLevel 1
    Abort
  ${Else}
    !if "${mode}" == "uninstall"
      !insertmacro RemoveInstalledLinks "$SMPROGRAMS" "$DESKTOP"
      DeleteRegKey HKCU "${UNINSTALL_KEY}"
    !endif
  ${EndIf}
!macroend

!ifdef GENERATOR
Section
  WriteUninstaller "${UNINSTALLER}"
SectionEnd

Function un.onInit
  SetRegView 64
  SetShellVarContext current
  !insertmacro EnterPlayerSession
  !insertmacro PickLanguage
  !insertmacro ResumeProfileRemoval
  ; A directly launched uninstaller also works when its maintenance entry is missing.
  IfFileExists "$INSTDIR\.hoodwin-owner" +2
  Abort
  StrCpy $0 $INSTDIR
  ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $1 != ""
  ${AndIf} $1 != $0
    Abort
  ${EndIf}
  StrCpy $INSTDIR $0
  StrCpy $Choice "keep"
FunctionEnd

Function un.DataChoice
  !insertmacro MUI_HEADER_TEXT "$(^UninstallCaption)" " "
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 100% 46u "$(SharedData)"
  Pop $0
  ${NSD_CreateRadioButton} 0 53u 100% 18u "$(Keep)"
  Pop $0
  ${NSD_Check} $0
  ${NSD_CreateRadioButton} 0 76u 100% 18u "$(DeleteData)"
  Pop $DeleteRadio
  !insertmacro ShowFirstPage
  nsDialogs::Show
FunctionEnd

Function un.ReadDataChoice
  ${NSD_GetState} $DeleteRadio $0
  ${If} $0 == ${BST_CHECKED}
    StrCpy $Choice "delete"
  ${Else}
    StrCpy $Choice "keep"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  !insertmacro RunMaintenance uninstall
SectionEnd

!else
!insertmacro FinishPageFunctions "$DESKTOP"

Function .onInit
  SetRegView 64
  SetShellVarContext current
  ${If} ${Silent}
    ${GetParameters} $0
    ClearErrors
    ${GetOptionsS} $0 "/ACCEPTMICROSOFTTERMS=" $1
    ${If} ${Errors}
    ${OrIf} $1 != "1"
      !define MICROSOFT_TERMS_REQUIRED 34
      SetErrorLevel ${MICROSOFT_TERMS_REQUIRED}
      Quit
    ${EndIf}
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
  ${OrIfNot} ${IsNativeAMD64}
  ${OrIf} ${IsServerOS}
    MessageBox MB_OK|MB_ICONSTOP "$(WindowsRequired)" /SD IDOK
    SetErrorLevel 1
    Quit
  ${EndIf}
  ; Older Windows 10 installations can need Framework before the language picker can run.
  !define NET_FRAMEWORK_48_RELEASE 528040
  framework:
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < ${NET_FRAMEWORK_48_RELEASE}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(Prerequisite)$\r$\nMicrosoft .NET Framework 4.8$\r$\nhttps://dotnet.microsoft.com/download/dotnet-framework/net48" /SD IDCANCEL IDRETRY framework
    SetErrorLevel 1
    Quit
  ${EndIf}
  !insertmacro EnterPlayerSession
  ReadRegStr $InstalledRoot HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ReadRegStr $CurrentVersion HKCU "${UNINSTALL_KEY}" "DisplayVersion"
  !insertmacro PickLanguage
  !insertmacro ResumeProfileRemoval
  ${If} $InstalledRoot != ""
    StrCpy $INSTDIR $InstalledRoot
    ${VersionCompare} $CurrentVersion "${VERSION}" $0
    ${If} $0 == 1
      SetErrorLevel 1
      MessageBox MB_ICONSTOP "$(Failure)$\r$\n$CurrentVersion > ${VERSION}" /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
FunctionEnd

Function DisplayTerms
  !insertmacro ShowFirstPage
FunctionEnd

Function DisplayDestination
  ${If} $InstalledRoot != ""
    GetDlgItem $0 $HWNDPARENT 1
    ${If} $CurrentVersion == "${VERSION}"
      SendMessage $0 ${WM_SETTEXT} 0 "STR:$(Repair)"
    ${Else}
      SendMessage $0 ${WM_SETTEXT} 0 "STR:$(UpdateApp)"
    ${EndIf}
    GetDlgItem $0 $MUI.DirectoryPage 1019
    EnableWindow $0 0
    GetDlgItem $0 $MUI.DirectoryPage 1001
    EnableWindow $0 0
  ${EndIf}
  !insertmacro ShowFirstPage
FunctionEnd

Function RetainDestination
  ${If} $InstalledRoot != ""
    StrCpy $INSTDIR $InstalledRoot
  ${EndIf}
FunctionEnd

Section
  AddSize ${RUNTIME_KIB}
  StrCpy $Choice "$(LanguageTag)"
  !insertmacro RunMaintenance install
  !insertmacro InstallStartMenuLink "$SMPROGRAMS"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Hoodwin"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\Hoodwin.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd
!endif
