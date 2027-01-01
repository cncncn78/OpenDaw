; OpenDaw 1.7.10 installer (NSIS 3.10, Modern UI 2)
; Per-user install into %LOCALAPPDATA%\Programs\OpenDaw, no administrator rights.
; Build from the repository root:
;   tools\nsis\nsis-3.10\makensis.exe tools\installer\OpenDaw.nsi
; The script expects ..\..\dist\OpenDaw to have been published already.

Unicode True
!include "MUI2.nsh"

; Compression must be selected before any pages/headers are emitted.
SetCompressor /SOLID lzma
SetCompressorDictSize 32
CRCCheck on

!define APP_NAME "OpenDaw"
!define APP_VERSION "1.7.10"
!define APP_PUBLISHER "OpenDaw contributors"
!define APP_EXE "OpenDaw.exe"
!define APP_ROOT "..\.."
!define APP_DIST "..\..\dist\OpenDaw"
!define APP_ICON "..\..\src\OpenUtau\Assets\open-utau.ico"

Name "${APP_NAME} ${APP_VERSION}"
Caption "安装 ${APP_NAME} ${APP_VERSION}"
OutFile "..\..\installer.exe"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "Software\${APP_NAME}" "InstallDir"
RequestExecutionLevel user
BrandingText "${APP_NAME} ${APP_VERSION}"
Icon "${APP_ICON}"
UninstallIcon "${APP_ICON}"

VIProductVersion "1.7.10.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=2052 "FileDescription" "${APP_NAME} ${APP_VERSION} Setup"
VIAddVersionKey /LANG=2052 "FileVersion" "1.7.10.0"
VIAddVersionKey /LANG=2052 "ProductVersion" "1.7.10"
VIAddVersionKey /LANG=2052 "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "OpenDaw contributors; third-party components keep their own licenses"
VIAddVersionKey /LANG=1033 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=1033 "FileDescription" "${APP_NAME} ${APP_VERSION} Setup"
VIAddVersionKey /LANG=1033 "FileVersion" "1.7.10.0"
VIAddVersionKey /LANG=1033 "ProductVersion" "1.7.10"
VIAddVersionKey /LANG=1033 "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=1033 "LegalCopyright" "OpenDaw contributors; third-party components keep their own licenses"

!define MUI_ABORTWARNING
!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_WELCOMEPAGE_TITLE "欢迎安装 ${APP_NAME} ${APP_VERSION}"
!define MUI_WELCOMEPAGE_TEXT "OpenDaw 将 DAW 与 OpenUtau 结合：Audio、Vocal、Instrument 三类轨道，10 个内置合成器，支持在轨头/属性中互换 Vocal 与 Instrument，并支持 VST3 / VST2 / SF2 乐器托管（第三方音源由用户自行安装）。$\r$\n$\r$\n本安装包只包含 OpenDaw 应用、内置合成器、运行所需的共享库与许可证；不附带第三方音源、SoundFont、声库、Demo 或文档。$\r$\n$\r$\n默认安装到当前用户的本地程序目录（无需管理员权限）：$\r$\n$LOCALAPPDATA\Programs\OpenDaw$\r$\n$\r$\n点击“下一步”继续。"
!define MUI_FINISHPAGE_TITLE "${APP_NAME} 安装完成"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} ${APP_VERSION} 已安装到：$\r$\n$INSTDIR$\r$\n$\r$\n开始菜单中提供 OpenDaw 与 Uninstall OpenDaw 快捷方式；桌面提供 OpenDaw 快捷方式。$\r$\n$\r$\n首次启动为便携数据目录，音源/声库请在应用内自行安装。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "运行 OpenDaw"
!define MUI_FINISHPAGE_NOREBOOTSUPPORT

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

Section "OpenDaw" SEC_MAIN
    SectionIn RO
    SetShellVarContext current
    SetOutPath "$INSTDIR"
    SetOverwrite on

    ; Copy the published portable tree. prefs.json is handled separately so an
    ; upgrade keeps the user's settings and a fresh install never contains
    ; recent-file paths pointing at the build machine.
    File /r /x "debug.log" /x "prefs.json" "${APP_DIST}\*.*"

    IfFileExists "$INSTDIR\prefs.json" prefs_ready
        File /oname=prefs.json "prefs-installer.json"
    prefs_ready:

    WriteUninstaller "$INSTDIR\uninstall.exe"

    CreateDirectory "$SMPROGRAMS\${APP_NAME}"
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\uninstall.exe" 0
    CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0

    WriteRegStr HKCU "Software\${APP_NAME}" "InstallDir" "$INSTDIR"
    WriteRegStr HKCU "Software\${APP_NAME}" "Version" "${APP_VERSION}"

    ; Claim .odpx only. .ustx deliberately belongs to OpenUtau and is never
    ; written, changed or removed by this installer/uninstaller.
    WriteRegStr HKCU "Software\Classes\.odpx" "" "OpenDaw.Project"
    WriteRegStr HKCU "Software\Classes\OpenDaw.Project" "" "OpenDaw Project"
    WriteRegStr HKCU "Software\Classes\OpenDaw.Project\DefaultIcon" "" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCU "Software\Classes\OpenDaw.Project\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'
    WriteRegStr HKCU "Software\RegisteredApplications" "OpenDaw" "Software\OpenDaw\Capabilities"
    WriteRegStr HKCU "Software\OpenDaw\Capabilities" "ApplicationName" "OpenDaw"
    WriteRegStr HKCU "Software\OpenDaw\Capabilities" "ApplicationDescription" "OpenDaw project"
    WriteRegStr HKCU "Software\OpenDaw\Capabilities" "ApplicationIcon" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCU "Software\OpenDaw\Capabilities\FileAssociations" ".odpx" "OpenDaw.Project"
    ; Clean up the legacy .odp association only if it still points at OpenDaw.
    ReadRegStr $0 HKCU "Software\Classes\.odp" ""
    StrCmp $0 "OpenDaw.Project" 0 +2
        DeleteRegKey HKCU "Software\Classes\.odp"
    DeleteRegValue HKCU "Software\OpenDaw\Capabilities\FileAssociations" ".odp"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "DisplayName" "${APP_NAME} ${APP_VERSION}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "Publisher" "${APP_PUBLISHER}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "UninstallString" '"$INSTDIR\uninstall.exe"'
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "NoModify" 1
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "NoRepair" 1
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}" "EstimatedSize" 185000
SectionEnd

Function un.onInit
    IfSilent un_init_done
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "卸载 OpenDaw 将删除安装目录中的全部内容，包括你自己安装的乐器、声库、工程、Demo 与设置（prefs.json）。$\r$\n$\r$\n如果只想升级或保留数据，请先备份，或直接取消卸载。$\r$\n$\r$\n仍要继续卸载吗？" IDYES un_init_done
    Abort
    un_init_done:
FunctionEnd

Section "Uninstall"
    SetShellVarContext current
    Delete "$DESKTOP\${APP_NAME}.lnk"
    Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
    Delete "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk"
    RMDir "$SMPROGRAMS\${APP_NAME}"
    ; Remove the .odpx association only when it still points at OpenDaw. Never
    ; touch .ustx or another app's .odpx association.
    ReadRegStr $0 HKCU "Software\Classes\.odpx" ""
    StrCmp $0 "OpenDaw.Project" 0 +2
        DeleteRegKey HKCU "Software\Classes\.odpx"
    ; Legacy .odp: only remove when it still points at OpenDaw.
    ReadRegStr $0 HKCU "Software\Classes\.odp" ""
    StrCmp $0 "OpenDaw.Project" 0 +2
        DeleteRegKey HKCU "Software\Classes\.odp"
    ReadRegStr $0 HKCU "Software\RegisteredApplications" "OpenDaw"
    StrCmp $0 "Software\OpenDaw\Capabilities" 0 +2
        DeleteRegValue HKCU "Software\RegisteredApplications" "OpenDaw"
    DeleteRegKey HKCU "Software\Classes\OpenDaw.Project"
    DeleteRegKey HKCU "Software\OpenDaw\Capabilities"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_NAME}"
    DeleteRegKey HKCU "Software\${APP_NAME}"
    RMDir /r "$INSTDIR"
SectionEnd
