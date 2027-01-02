Unicode true
Name "Tap Tap Cat"
!ifndef APP_SOURCE
    !define APP_SOURCE "..\dist\assistant\win-x64"
!endif
!ifndef SETUP_OUTPUT
    !define SETUP_OUTPUT "..\dist\assistant\TapTapCat-Setup-x64.exe"
!endif
OutFile "${SETUP_OUTPUT}"
!ifdef APP_VERSION
    VIProductVersion "${APP_VERSION}.0"
    VIAddVersionKey "ProductName" "Tap Tap Cat"
    VIAddVersionKey "FileDescription" "Tap Tap Cat installer"
    VIAddVersionKey "FileVersion" "${APP_VERSION}"
    VIAddVersionKey "ProductVersion" "${APP_VERSION}"
    VIAddVersionKey "LegalCopyright" "Tap Tap Cat contributors"
!endif
InstallDir "$LOCALAPPDATA\Programs\TapTapCat"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "x64.nsh"

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\TapTapCat.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Russian"

LangString Unsupported ${LANG_ENGLISH} "Tap Tap Cat requires Windows x64."
LangString Unsupported ${LANG_RUSSIAN} "Для Tap Tap Cat требуется Windows x64."
LangString CloseCat ${LANG_ENGLISH} "Exit Tap Tap Cat from the tray, then run Setup again."
LangString CloseCat ${LANG_RUSSIAN} "Закрой Tap Tap Cat через трей и запусти установщик снова."

Function .onInit
    ${IfNot} ${RunningX64}
        MessageBox MB_OK|MB_ICONSTOP "$(Unsupported)"
        Abort
    ${EndIf}
    System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\TapTapCat") p.r0'
    ${If} $0 != 0
        System::Call 'kernel32::CloseHandle(p r0)'
        MessageBox MB_OK|MB_ICONSTOP "$(CloseCat)"
        Abort
    ${EndIf}
FunctionEnd

Section
    SetOutPath "$INSTDIR\app"
    File /r "${APP_SOURCE}\*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\Tap Tap Cat.lnk" "$INSTDIR\app\TapTapCat.exe"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TapTapCat" "DisplayName" "Tap Tap Cat"
    !ifdef APP_VERSION
        WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TapTapCat" "DisplayVersion" "${APP_VERSION}"
    !endif
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TapTapCat" "DisplayIcon" "$INSTDIR\app\TapTapCat.exe"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TapTapCat" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Function un.onInit
    System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\TapTapCat") p.r0'
    ${If} $0 != 0
        System::Call 'kernel32::CloseHandle(p r0)'
        MessageBox MB_OK|MB_ICONSTOP "$(CloseCat)"
        Abort
    ${EndIf}
FunctionEnd

Section "Uninstall"
    Delete "$SMPROGRAMS\Tap Tap Cat.lnk"
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TapTapCat"
    RMDir /r "$INSTDIR\app"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
