; DLL compiled from https://github.com/aranor01/FindProcDLL
!addplugindir /x86-ansi "plugins\x86-ansi"
!addplugindir /x86-unicode "plugins\x86-unicode"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "StrContains.nsh"
!include "FileFunc.nsh"

; define name of installer
OutFile "installer.exe"

!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DLSS Swapper LLE"

!define UninstLog "uninstall.log"
Var UninstLog

Var DEFAULT_INSTALL_PATH
Var IS_ADMIN

!macro NormalizeInstDir
  StrLen $2 $INSTDIR
  ${If} $2 > 3
    StrCpy $1 $INSTDIR "" -1
    ${If} $1 == "\"
      StrCpy $INSTDIR $INSTDIR -1
    ${EndIf}
  ${EndIf}
!macroend

!macro EnsureDlssInstallDir
  !insertmacro NormalizeInstDir
  ${StrContains} $0 "dlss" $INSTDIR
  ${If} $0 == ""
    StrCpy $1 $INSTDIR "" -1
    ${If} $1 == "\"
      StrCpy $1 "DLSS Swapper LLE"
      StrCpy $INSTDIR "$INSTDIR$1"
    ${Else}
      StrCpy $INSTDIR "$INSTDIR\DLSS Swapper LLE"
    ${EndIf}
  ${EndIf}
!macroend

; Delete only files and empty directories recorded in uninstall.log (never recursively deleting INSTDIR).
!macro RemoveLoggedFilesFromInstDir
  !define _RLF_ID ${__LINE__}
  Push $R0
  Push $R1
  SetFileAttributes "$INSTDIR\${UninstLog}" NORMAL
  ClearErrors
  FileOpen $UninstLog "$INSTDIR\${UninstLog}" r
  ${IfNot} ${Errors}
    StrCpy $R1 -1
    _rlf_count_${_RLF_ID}:
      ClearErrors
      FileRead $UninstLog $R0
      IntOp $R1 $R1 + 1
      StrCpy $R0 $R0 -2
      Push $R0
      IfErrors 0 _rlf_count_${_RLF_ID}
    Pop $R0

    _rlf_loop_${_RLF_ID}:
      StrCmp $R1 0 _rlf_done_${_RLF_ID}
      Pop $R0
      ${If} $R0 != ""
        IfFileExists "$INSTDIR\$R0\*.*" _rlf_dir_${_RLF_ID} 0
        IfFileExists "$INSTDIR\$R0" _rlf_file_${_RLF_ID} _rlf_next_${_RLF_ID}
        _rlf_dir_${_RLF_ID}:
          RMDir "$INSTDIR\$R0"
          Goto _rlf_next_${_RLF_ID}
        _rlf_file_${_RLF_ID}:
          Delete "$INSTDIR\$R0"
        _rlf_next_${_RLF_ID}:
      ${EndIf}
      IntOp $R1 $R1 - 1
      Goto _rlf_loop_${_RLF_ID}
    _rlf_done_${_RLF_ID}:
    FileClose $UninstLog
  ${EndIf}
  Delete "$INSTDIR\${UninstLog}"
  Pop $R1
  Pop $R0
  !undef _RLF_ID
!macroend

Function .onInit
  SetRegView 64
  UserInfo::GetAccountType
  Pop $0
  ${If} $0 == "Admin"
    StrCpy $IS_ADMIN "1"
    SetShellVarContext all
  ${Else}
    StrCpy $IS_ADMIN "0"
    SetShellVarContext current
  ${EndIf}

  ; Default install location (without trailing backslash).
  StrCpy $DEFAULT_INSTALL_PATH "$PROGRAMFILES64\DLSS Swapper LLE"

  ; Preserve an explicit command-line /D=... target; otherwise reuse existing InstallLocation or default.
  ${If} $INSTDIR == ""
    StrCpy $INSTDIR "$DEFAULT_INSTALL_PATH"
    ClearErrors
    ReadRegStr $0 SHCTX "${UNINST_KEY}" "InstallLocation"
    ${If} ${Errors}
      ClearErrors
      ReadRegStr $0 HKCU "${UNINST_KEY}" "InstallLocation"
    ${EndIf}
    ${IfNot} ${Errors}
      ${If} $0 != ""
        StrCpy $INSTDIR "$0"
      ${EndIf}
    ${EndIf}
  ${EndIf}
  !insertmacro NormalizeInstDir

  FindProcDLL::FindProc "DLSS Swapper LLE.exe"
  StrCmp $R0 0 NotRunning
    MessageBox MB_OK|MB_ICONEXCLAMATION "DLSS Swapper LLE is currently running. Please close it before continuing with installation." /SD IDOK
  NotRunning:
FunctionEnd

; On uninstall, confirm you want to uninstall. Shared app data is confirmed separately and preserved on silent uninstall.
Function un.onInit
  SetRegView 64
  UserInfo::GetAccountType
  Pop $0
  ${If} $0 == "Admin"
    StrCpy $IS_ADMIN "1"
    SetShellVarContext all
  ${Else}
    StrCpy $IS_ADMIN "0"
    SetShellVarContext current
  ${EndIf}

  FindProcDLL::FindProc "DLSS Swapper LLE.exe"
  StrCmp $R0 0 NotRunning
    MessageBox MB_OK|MB_ICONSTOP "DLSS Swapper LLE is currently running. Please close it before attempting to uninstall." /SD IDOK
    SetErrorLevel 2
    Quit
  NotRunning:

  MessageBox MB_YESNO "Are you sure you want to uninstall $(^Name)?$\r$\n$\r$\nShared downloaded and imported files are preserved unless you confirm removing them in a separate prompt, and are always preserved on silent uninstall. Changes to your games will remain as they are." /SD IDYES IDYES NoAbort
    Abort
  NoAbort:
FunctionEnd

; Install directory should have "dlss" in it, if not we should add it.
; See issue #169 for what the consequences are if a user selects a directory
; to install to which already contains other files.
Function .onVerifyInstDir
  !insertmacro EnsureDlssInstallDir
FunctionEnd

; Block installing over a portable folder (StoredData present, or existing app without uninstall.log)
; before adjusting the folder name or entering the InstFiles page.
Function OnDirectoryPageLeave
  !insertmacro NormalizeInstDir

  IfFileExists "$INSTDIR\StoredData\*.*" PortableBlocked 0
  IfFileExists "$INSTDIR\StoredData" PortableBlocked 0
  IfFileExists "$INSTDIR\DLSS Swapper LLE.exe" 0 CheckDlssDirName
    IfFileExists "$INSTDIR\${UninstLog}" CheckDlssDirName UnmanagedBlocked

  CheckDlssDirName:
  ${StrContains} $0 "dlss" $INSTDIR
  ${If} $0 == ""
    !insertmacro EnsureDlssInstallDir
    MessageBox MB_OK "Install path updated to $INSTDIR"
  ${EndIf}

  IfFileExists "$INSTDIR\StoredData\*.*" PortableBlocked 0
  IfFileExists "$INSTDIR\StoredData" PortableBlocked 0
  IfFileExists "$INSTDIR\DLSS Swapper LLE.exe" 0 DirectorySafe
    IfFileExists "$INSTDIR\${UninstLog}" DirectorySafe UnmanagedBlocked

  PortableBlocked:
    MessageBox MB_OK|MB_ICONSTOP 'Cannot install into "$INSTDIR" because it contains a portable StoredData library.$\r$\n$\r$\nInstalling over a portable folder is blocked to protect your database, settings, and downloaded/imported DLLs. Back up StoredData or choose a separate installation folder.'
    Abort

  UnmanagedBlocked:
    MessageBox MB_OK|MB_ICONSTOP 'Cannot install into "$INSTDIR" because it contains an existing portable or unmanaged copy of DLSS Swapper LLE (missing ${UninstLog}).$\r$\n$\r$\nPlease choose a separate installation folder.'
    Abort

  DirectorySafe:
FunctionEnd


; Request highest privileges (Admin for all-users Program Files + 64-bit HKLM; falls back for non-admin).
RequestExecutionLevel highest


; App version information
Name "DLSS Swapper LLE"
!define MUI_ICON "..\..\src\Assets\icon.ico"
!define MUI_VERSION "1.0.6"
!define MUI_PRODUCT "DLSS Swapper LLE"
VIProductVersion "1.0.6.0"
VIAddVersionKey "ProductName" "DLSS Swapper LLE"
VIAddVersionKey "ProductVersion" "1.0.6"
VIAddVersionKey "FileDescription" "DLSS Swapper LLE installer"
VIAddVersionKey "FileVersion" "1.0.6.0"
VIAddVersionKey "LegalCopyright" "Copyright (c) DLSS Swapper contributors"

; Pages
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE OnDirectoryPageLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES


; These indented statements modify settings for MUI_PAGE_FINISH
!define MUI_FINISHPAGE_NOAUTOCLOSE
!insertmacro MUI_PAGE_FINISH


; Uninstaller pages
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES


; Languages
!insertmacro MUI_LANGUAGE "English"


!macro CreateDirectoryToInstaller Path
  CreateDirectory "$INSTDIR\${Path}"
  FileWrite $UninstLog "${Path}$\r$\n"
!macroend


!macro AddFileToInstaller FileName FullFileName
  FileWrite $UninstLog "${FileName}$\r$\n"
  File "/oname=${FileName}" "${FullFileName}"
!macroend


; Main installation section — all safety guards run BEFORE creating $INSTDIR or touching uninstall.log.
Section

  !insertmacro NormalizeInstDir

  ; Check target directory for portable StoredData or unmanaged app BEFORE appending "\DLSS Swapper LLE".
  IfFileExists "$INSTDIR\StoredData\*.*" BlockPortableData 0
  IfFileExists "$INSTDIR\StoredData" BlockPortableData 0
  IfFileExists "$INSTDIR\DLSS Swapper LLE.exe" 0 EnforceSafeName
    IfFileExists "$INSTDIR\${UninstLog}" EnforceSafeName 0
      MessageBox MB_OK|MB_ICONSTOP 'Cannot install into "$INSTDIR" because it contains an existing portable or unmanaged copy of DLSS Swapper LLE (missing ${UninstLog}).$\r$\n$\r$\nPlease choose a separate installation directory.' /SD IDOK
      SetErrorLevel 3
      Quit

  EnforceSafeName:
  ; Enforce "dlss" path safety even on silent /S /D=... installs.
  !insertmacro EnsureDlssInstallDir

  FindProcDLL::FindProc "DLSS Swapper LLE.exe"
  StrCmp $R0 0 NotRunning
    MessageBox MB_OK|MB_ICONSTOP "DLSS Swapper LLE is currently running. Please close it and run the installer again." /SD IDOK
    SetErrorLevel 2
    Quit
  NotRunning:

  ; Hard guard: never overwrite or clean a folder containing portable StoredData.
  IfFileExists "$INSTDIR\StoredData\*.*" BlockPortableData 0
  IfFileExists "$INSTDIR\StoredData" BlockPortableData 0
  Goto CheckExistingApp

  BlockPortableData:
    MessageBox MB_OK|MB_ICONSTOP 'Cannot install into "$INSTDIR" because it contains a portable StoredData library.$\r$\n$\r$\nBack up StoredData and install DLSS Swapper LLE into a separate directory.' /SD IDOK
    SetErrorLevel 3
    Quit

  CheckExistingApp:
  ; Check if an existing DLSS Swapper LLE binary is already present in $INSTDIR.
  IfFileExists "$INSTDIR\DLSS Swapper LLE.exe" ExistingAppFound FreshInstall

  ExistingAppFound:
    ; Reject portable or unmanaged installs that lack an installer-generated uninstall.log.
    IfFileExists "$INSTDIR\${UninstLog}" ExistingManagedInstall 0
      MessageBox MB_OK|MB_ICONSTOP 'Cannot install into "$INSTDIR" because it contains an existing portable or unmanaged copy of DLSS Swapper LLE (missing ${UninstLog}).$\r$\n$\r$\nPlease choose a separate installation directory.' /SD IDOK
      SetErrorLevel 3
      Quit

  ExistingManagedInstall:
    StrCmp $INSTDIR $DEFAULT_INSTALL_PATH UpgradeManagedInstall PromptUpgradeCustomPath

    PromptUpgradeCustomPath:
      MessageBox MB_YESNO|MB_ICONEXCLAMATION 'An existing installation of DLSS Swapper LLE was found in "$INSTDIR". Upgrade this installation?$\r$\n$\r$\nShared imported and downloaded DLLs in %LOCALAPPDATA%\DLSS Swapper will remain.' /SD IDYES IDYES UpgradeManagedInstall
      Quit

    UpgradeManagedInstall:
      ; Remove only files/directories logged by the previous NSIS install (never recursively deleting INSTDIR).
      !insertmacro RemoveLoggedFilesFromInstDir

  FreshInstall:

  CreateDirectory "$INSTDIR"
  SetOutPath $INSTDIR
  FileOpen $UninstLog "$INSTDIR\${UninstLog}" w

  ; Adds files from list that was auto-generated by package_Installer.cmd via NSIS\create_nsh_file_list.ps1
  !include "FileList.nsh"

  ; create the uninstaller
  WriteUninstaller "$INSTDIR\uninstall.exe"
  FileWrite $UninstLog "uninstall.exe$\r$\n"

  ; Close the log file and mark it readonly/system/hidden.
  FileClose $UninstLog
  SetFileAttributes "$INSTDIR\${UninstLog}" READONLY|SYSTEM|HIDDEN

  ; Calculate install size. This will be updated in app to include data from LOCALAPPDATA\DLSS Swapper
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0

  ; Create Start Menu shortcut
  CreateShortcut "$SMPROGRAMS\DLSS Swapper LLE.lnk" "$INSTDIR\DLSS Swapper LLE.exe"

  ; Remove any stale pre-v1.0.4 per-user uninstall entry on elevated all-users installs.
  ${If} $IS_ADMIN == "1"
    DeleteRegKey HKCU "${UNINST_KEY}"
  ${EndIf}

  WriteRegStr SHCTX "${UNINST_KEY}" "DisplayName" "DLSS Swapper LLE"
  WriteRegStr SHCTX "${UNINST_KEY}" "DisplayVersion" "1.0.6"
  WriteRegStr SHCTX "${UNINST_KEY}" "Publisher" "ordinarybob"
  WriteRegStr SHCTX "${UNINST_KEY}" "DisplayIcon" "$\"$INSTDIR\DLSS Swapper LLE.exe$\""
  WriteRegStr SHCTX "${UNINST_KEY}" "UninstallString" "$\"$INSTDIR\uninstall.exe$\""
  WriteRegStr SHCTX "${UNINST_KEY}" "QuietUninstallString" "$\"$INSTDIR\uninstall.exe$\" /S"
  WriteRegStr SHCTX "${UNINST_KEY}" "InstallLocation" $INSTDIR
  WriteRegDWORD SHCTX "${UNINST_KEY}" "EstimatedSize" "$0"
SectionEnd


; uninstaller section start
Section "Uninstall"

  ; Can't uninstall if uninstall log is missing!
  IfFileExists "$INSTDIR\${UninstLog}" +3
    MessageBox MB_OK|MB_ICONSTOP "${UninstLog} not found.$\r$\nUninstallation cannot proceed." /SD IDOK
      Abort

  !insertmacro RemoveLoggedFilesFromInstDir
  RMDir "$INSTDIR"

  ; Preserve shared app data on silent uninstall and require explicit confirmation interactively.
  IfSilent skip_appdata
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Remove shared DLSS Swapper app data in $LOCALAPPDATA\DLSS Swapper?$\r$\n$\r$\nChoose No if you also use upstream DLSS Swapper or want to keep your saved library and downloaded DLLs." IDNO skip_appdata
    RMDir /r "$LOCALAPPDATA\DLSS Swapper\"
  skip_appdata:

  ; Remove registry keys
  DeleteRegKey SHCTX "${UNINST_KEY}"

  ; Remove start menu shortcut.
  Delete "$SMPROGRAMS\DLSS Swapper LLE.lnk"

SectionEnd
