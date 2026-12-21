Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"
!include "FileFunc.nsh"

!ifdef CONFIG_FILE
  !include "${CONFIG_FILE}"
!endif

!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "2.0.0-rc.1"
!endif
!ifndef INSTALLER_VERSION
  !define INSTALLER_VERSION "2.0.0.0"
!endif
!ifndef MANIFEST_URL
  !define MANIFEST_URL "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.0.0-rc.1/fluxform-acquisition-manifest.json"
!endif
!ifndef ACQUISITION_EXE
  !define ACQUISITION_EXE "..\..\dist\installer\FLUXFORM.Acquisition.exe"
!endif
!ifndef INSTALLER_OUTPUT
  !define INSTALLER_OUTPUT "..\..\dist\installer\FLUXFORM-Setup.exe"
!endif
!ifndef BRAND_ICON
  !define BRAND_ICON "..\..\ff-icon.ico"
!endif

Name "FLUXFORM ${PRODUCT_VERSION}"
OutFile "${INSTALLER_OUTPUT}"
InstallDir "$PROGRAMFILES64\FLUXFORM"
RequestExecutionLevel admin
ShowInstDetails show
ShowUninstDetails show
BrandingText "FLUXFORM local-first identity studio"
Icon "${BRAND_ICON}"
UninstallIcon "${BRAND_ICON}"

!define MUI_ICON "${BRAND_ICON}"
!define MUI_UNICON "${BRAND_ICON}"
!define MUI_WELCOMEPAGE_TITLE "Set up FLUXFORM"
!define MUI_WELCOMEPAGE_TEXT "Build identities and send a clean video feed to OBS. Choose optional voice conversion and virtual camera support on the next page.$\r$\n$\r$\nVisual models and restoration components are separate. Render Studio downloads about 53 MiB directly from Python.org and PyPI.$\r$\n$\r$\nClose FLUXFORM before continuing."
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\FLUXFORM.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch FLUXFORM"
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_NOAUTOCLOSE

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
Page custom SharingPageCreate SharingPageLeave
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"

VIProductVersion "${INSTALLER_VERSION}"
VIAddVersionKey /LANG=1033 "ProductName" "FLUXFORM"
VIAddVersionKey /LANG=1033 "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright Deffy Pyah Urz"
VIAddVersionKey /LANG=1033 "CompanyName" "Deffy Pyah Urz"
VIAddVersionKey /LANG=1033 "FileDescription" "FLUXFORM bootstrap installer"
VIAddVersionKey /LANG=1033 "FileVersion" "${INSTALLER_VERSION}"

Var voiceArg
Var renderArg
Var vcamArg
Var modeArg
Var cmd
Var sharingPolicyArgs
Var sharingDialog
Var sharingMaster
Var sharingBackground
Var sharingLogon
Var sharingCountdownLabel
Var sharingNextHandle
Var sharingTicks


Function .onInit
  SetShellVarContext all
  ; Silent installs never opt in implicitly.  Explicit command-line policy is
  ; supported for managed deployments; absent/invalid values remain off.
  StrCpy $sharingPolicyArgs '--torrent-transport off --sharing off --sharing-background off --sharing-logon off --sharing-upload-kbps 0'
  StrCpy $7 "off"
  StrCpy $8 "off"
  StrCpy $9 "off"
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/TORRENTSHARING=" $R1
  ${IfNot} ${Errors}
    StrCpy $7 $R1
  ${EndIf}
  ClearErrors
  ${GetOptions} $R0 "/TORRENTBACKGROUND=" $R1
  ${IfNot} ${Errors}
    StrCpy $8 $R1
  ${EndIf}
  ClearErrors
  ${GetOptions} $R0 "/TORRENTLOGON=" $R1
  ${IfNot} ${Errors}
    StrCpy $9 $R1
  ${EndIf}
  ${If} $7 == "on"
    ${If} $8 != "on"
      StrCpy $8 "off"
    ${EndIf}
    ${If} $9 != "on"
      StrCpy $9 "off"
    ${EndIf}
    StrCpy $sharingPolicyArgs '--torrent-transport on --sharing on --sharing-background $8 --sharing-logon $9 --sharing-upload-kbps 0'
  ${EndIf}
FunctionEnd

Function un.onInit
  SetShellVarContext all
FunctionEnd

Function SharingPageCreate
  !insertmacro MUI_HEADER_TEXT "Help distribute FLUXFORM" "Optional peer-assisted release distribution"
  nsDialogs::Create 1018
  Pop $sharingDialog
  ${If} $sharingDialog == error
    Abort
  ${EndIf}

  ${NSD_CreateLabel} 0 0 100% 50u "FLUXFORM can use BitTorrent to download public release payload parts and, after installation, share those exact verified parts with other users.$\r$\n$\r$\nPeers can see your IP address. Sharing uses upload bandwidth and retains several GiB of release files in the FLUXFORM download cache. Only public release payload parts are shared; settings, identities, faces, voice data, recordings, diagnostics, and other user data are never included."
  Pop $0
  ${NSD_CreateCheckbox} 0 56u 100% 12u "Help distribute FLUXFORM release packages"
  Pop $sharingMaster
  ${NSD_SetState} $sharingMaster ${BST_UNCHECKED}
  ${NSD_CreateCheckbox} 16u 74u 100% 12u "Continue sharing after FLUXFORM exits"
  Pop $sharingBackground
  ${NSD_SetState} $sharingBackground ${BST_UNCHECKED}
  EnableWindow $sharingBackground 0
  ${NSD_CreateCheckbox} 16u 90u 100% 12u "Start the sharing helper when I sign in to Windows"
  Pop $sharingLogon
  ${NSD_SetState} $sharingLogon ${BST_UNCHECKED}
  EnableWindow $sharingLogon 0
  ${NSD_OnClick} $sharingMaster SharingMasterChanged
  ${NSD_CreateLabel} 0 112u 100% 12u "Please review this choice. Next will be available shortly."
  Pop $sharingCountdownLabel

  GetDlgItem $sharingNextHandle $HWNDPARENT 1
  EnableWindow $sharingNextHandle 0
  StrCpy $sharingTicks 30
  ${NSD_CreateTimer} SharingCountdown 100
  nsDialogs::Show
FunctionEnd

Function SharingMasterChanged
  ${NSD_GetState} $sharingMaster $0
  ${If} $0 == ${BST_CHECKED}
    EnableWindow $sharingBackground 1
    EnableWindow $sharingLogon 1
  ${Else}
    ${NSD_SetState} $sharingBackground ${BST_UNCHECKED}
    ${NSD_SetState} $sharingLogon ${BST_UNCHECKED}
    EnableWindow $sharingBackground 0
    EnableWindow $sharingLogon 0
  ${EndIf}
FunctionEnd

Function SharingCountdown
  ${If} $sharingTicks > 0
    IntOp $sharingTicks $sharingTicks - 1
    IntOp $0 $sharingTicks / 10
    IntOp $0 $0 + 1
    ${NSD_SetText} $sharingCountdownLabel "Please review this choice. Next will be available in $0 seconds."
  ${Else}
    ${NSD_KillTimer} SharingCountdown
    ${NSD_SetText} $sharingCountdownLabel "You may continue. Sharing remains optional and unchecked unless you enable it."
    EnableWindow $sharingNextHandle 1
  ${EndIf}
FunctionEnd

Function SharingPageLeave
  ${NSD_KillTimer} SharingCountdown
  ${NSD_GetState} $sharingMaster $0
  ${If} $0 == ${BST_CHECKED}
    ${NSD_GetState} $sharingBackground $1
    ${NSD_GetState} $sharingLogon $2
    StrCpy $3 "off"
    ${If} $1 == ${BST_CHECKED}
      StrCpy $3 "on"
    ${EndIf}
    StrCpy $4 "off"
    ${If} $2 == ${BST_CHECKED}
      StrCpy $4 "on"
    ${EndIf}
    StrCpy $sharingPolicyArgs '--torrent-transport on --sharing on --sharing-background $3 --sharing-logon $4 --sharing-upload-kbps 0'
  ${Else}
    StrCpy $sharingPolicyArgs '--torrent-transport off --sharing off --sharing-background off --sharing-logon off --sharing-upload-kbps 0'
  ${EndIf}
FunctionEnd

Section "Voice conversion (optional)" SEC_VOICE
SectionEnd

Section "Render Studio (local video exports)" SEC_RENDER
SectionEnd

Section "Virtual camera (Windows 11)" SEC_VCAM
SectionEnd

Section "FLUXFORM core (required)" SEC_CORE
  SectionIn RO
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "/oname=FLUXFORM.Acquisition.exe" "${ACQUISITION_EXE}"
  SetOutPath "$INSTDIR\sharing-runtime"
  File /r "${SEEDER_RUNTIME}\*"
  SetOutPath "$INSTDIR"

  SectionGetFlags ${SEC_VOICE} $0
  IntOp $0 $0 & ${SF_SELECTED}
  StrCpy $voiceArg "--skip voice"
  ${If} $0 <> 0
    StrCpy $voiceArg "--select voice"
  ${EndIf}

  SectionGetFlags ${SEC_RENDER} $0
  IntOp $0 $0 & ${SF_SELECTED}
  StrCpy $renderArg "--render-policy off"
  ${If} $0 <> 0
    StrCpy $renderArg "--render-policy on"
  ${EndIf}
  SectionGetFlags ${SEC_VCAM} $0
  IntOp $0 $0 & ${SF_SELECTED}
  StrCpy $vcamArg "--skip vcam"
  ${If} $0 <> 0
    StrCpy $vcamArg "--select vcam"
  ${EndIf}

  ${If} ${Silent}
    StrCpy $modeArg "--quiet"
  ${Else}
    StrCpy $modeArg "--progress-ui"
  ${EndIf}

  StrCpy $cmd '"$INSTDIR\FLUXFORM.Acquisition.exe" --manifest "${MANIFEST_URL}" --install-root "$INSTDIR" --result-json "$INSTDIR\install-result.json" --log "$INSTDIR\install.log" $modeArg $voiceArg $vcamArg $renderArg $sharingPolicyArgs'
  DetailPrint "Starting verified release acquisition"
  ExecWait $cmd $1

  ${If} $1 == 2
    DetailPrint "Release acquisition was cancelled"
    Abort "FLUXFORM setup was cancelled. Downloaded payload parts are retained so a later setup can resume."
  ${ElseIf} $1 <> 0
    DetailPrint "Release acquisition failed with exit code $1"
    Abort "FLUXFORM setup could not download, verify, or extract the release payload. See $INSTDIR\install.log. Downloaded payload parts are retained so setup can resume."
  ${EndIf}

  IfFileExists "$INSTDIR\app\FLUXFORM.exe" acquisition_verified
    DetailPrint "FLUXFORM.exe is missing after acquisition"
    Abort "The release payload did not produce the expected application executable."
  acquisition_verified:

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\FLUXFORM"
  CreateShortcut "$SMPROGRAMS\FLUXFORM\FLUXFORM.lnk" "$INSTDIR\app\FLUXFORM.exe" "" "$INSTDIR\app\FLUXFORM.exe" 0
  CreateShortcut "$SMPROGRAMS\FLUXFORM\Uninstall FLUXFORM.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0

  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "DisplayName" "FLUXFORM"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "Publisher" "Deffy Pyah Urz"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "DisplayIcon" "$INSTDIR\app\FLUXFORM.exe,0"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "NoModify" 1
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "NoRepair" 1
  ${If} $0 <> 0
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "EstimatedSize" 12000000
  ${Else}
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM" "EstimatedSize" 5200000
  ${EndIf}
  DetailPrint "FLUXFORM installation completed"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_VOICE} "Optional local VOXTRIX voice conversion runtime. Adds a large multi-GiB download; FLUXFORM video remains usable without it."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_RENDER} "Downloads verified Python, PyAV with FFmpeg and NumPy from Python.org and PyPI. AI models are separate."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_VCAM} "Optional Virtual camera (Windows 11) driver (~300 KiB). Registers a Windows camera device carrying the verified-or-black program output only while FLUXFORM runs. Selected by default — uncheck to skip."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_CORE} "Required FLUXFORM portable core. The small bootstrap installer downloads, verifies, and installs the release payload."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  IfFileExists "$INSTDIR\app\vcam\Uninstall-Vcam.ps1" vcam_uninstall_present vcam_uninstall_done
  vcam_uninstall_present:
    DetailPrint "Unregistering FLUXFORM Camera driver"
    ExecWait 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$INSTDIR\app\vcam\Uninstall-Vcam.ps1"'
  vcam_uninstall_done:
  IfFileExists "$INSTDIR\FLUXFORM.Acquisition.exe" run_engine_uninstall skip_engine_uninstall
  run_engine_uninstall:
    StrCpy $cmd '"$INSTDIR\FLUXFORM.Acquisition.exe" --uninstall --install-root "$INSTDIR" --result-json "$INSTDIR\uninstall-result.json" --log "$INSTDIR\uninstall.log" --quiet'
    DetailPrint "Removing FLUXFORM application payload"
    ExecWait $cmd $1
    ${If} $1 <> 0
      MessageBox MB_ICONSTOP|MB_OK "FLUXFORM could not remove the application payload. See $INSTDIR\uninstall.log."
      Abort
    ${EndIf}
  skip_engine_uninstall:

  Delete "$INSTDIR\FLUXFORM.Acquisition.exe"
  Delete "$INSTDIR\install-result.json"
  Delete "$INSTDIR\uninstall-result.json"
  Delete "$INSTDIR\install.log"
  Delete "$INSTDIR\uninstall.log"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$SMPROGRAMS\FLUXFORM\FLUXFORM.lnk"
  Delete "$SMPROGRAMS\FLUXFORM\Uninstall FLUXFORM.lnk"
  RMDir "$SMPROGRAMS\FLUXFORM"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\FLUXFORM"

  RMDir "$INSTDIR"
  ${IfNot} ${Silent}
    IfFileExists "$INSTDIR\app" data_remaining done
    data_remaining:
      MessageBox MB_ICONINFORMATION|MB_OK "FLUXFORM application files were removed. User-controlled data such as settings, identities, faces, recordings, diagnostics, custom profiles, and verified user-acquired voice assets remains under:$\n$\n$INSTDIR\app$\n$\nDelete that folder manually only if you no longer need that data."
    done:
  ${EndIf}
SectionEnd
