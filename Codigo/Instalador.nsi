
Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"

!define APP_REG "Software\Microsoft\Windows\CurrentVersion\Uninstall\Passagens"
!define WEBVIEW_REG "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"

Name "Passagens ${VERSAO}"
OutFile "${DESTINO}\Instalar_Passagens_${VERSAO}_x64.exe"
InstallDir "$LOCALAPPDATA\Programs\Passagens"
VIProductVersion "${VERSAO}.0"
VIAddVersionKey /LANG=1046 "ProductName" "Passagens"
VIAddVersionKey /LANG=1046 "FileDescription" "Instalador do Passagens para Windows x64"
VIAddVersionKey /LANG=1046 "FileVersion" "${VERSAO}.0"
VIAddVersionKey /LANG=1046 "ProductVersion" "${VERSAO}"

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\Passagens.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Abrir o Passagens"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "PortugueseBR"

Function .onInit
    ${IfNot} ${IsNativeAMD64}
    ${OrIfNot} ${AtLeastWin10}
        MessageBox MB_OK|MB_ICONSTOP "Use o instalador em um PC com Windows 10 ou 11 de 64 bits (x64)." /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
    SetRegView 64
    ReadRegDWORD $0 HKLM "Software\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
    ${If} $0 < 528040
        MessageBox MB_OK|MB_ICONSTOP "O Passagens precisa do .NET Framework 4.8 ou mais recente. Atualize o Windows ou instale esse componente da Microsoft." /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
FunctionEnd

Function VersaoWebView
    SetRegView 32
    ReadRegStr $0 HKLM "${WEBVIEW_REG}" "pv"
    ${If} $0 == ""
    ${OrIf} $0 == "0.0.0.0"
        ReadRegStr $0 HKCU "${WEBVIEW_REG}" "pv"
    ${EndIf}
    SetRegView 64
FunctionEnd

Section "Passagens"
    SetShellVarContext current
    Call VersaoWebView
    ${If} $0 == ""
    ${OrIf} $0 == "0.0.0.0"
        DetailPrint "Instalando o Microsoft Edge WebView2…"
        InitPluginsDir
        SetOutPath "$PLUGINSDIR"
        File /oname=MicrosoftEdgeWebview2Setup.exe "${WEBVIEW}"
        ExecWait '"$PLUGINSDIR\MicrosoftEdgeWebview2Setup.exe" /silent /install'
        Call VersaoWebView
        ${If} $0 == ""
        ${OrIf} $0 == "0.0.0.0"
            MessageBox MB_OK|MB_ICONSTOP "O Microsoft Edge WebView2 não foi instalado. Verifique a conexão com a internet ou a política de instalação do computador e execute o instalador novamente." /SD IDOK
            SetErrorLevel 1
            Quit
        ${EndIf}
    ${EndIf}

    ClearErrors
    SetOutPath "$INSTDIR"
    File /oname=Passagens.exe "${APLICATIVO}"
    File /oname=Licenca-WebView2.txt "${LICENCA}"
    ${If} ${Errors}
        MessageBox MB_OK|MB_ICONSTOP "Não foi possível copiar o aplicativo. Feche o Passagens, caso esteja aberto, e tente novamente." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}

    WriteUninstaller "$INSTDIR\Desinstalar.exe"
    CreateShortcut "$SMPROGRAMS\Passagens.lnk" "$INSTDIR\Passagens.exe"
    WriteRegStr HKCU "${APP_REG}" "DisplayName" "Passagens"
    WriteRegStr HKCU "${APP_REG}" "DisplayVersion" "${VERSAO}"
    WriteRegStr HKCU "${APP_REG}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${APP_REG}" "DisplayIcon" "$INSTDIR\Passagens.exe,0"
    WriteRegStr HKCU "${APP_REG}" "UninstallString" '$\"$INSTDIR\Desinstalar.exe$\"'
    WriteRegDWORD HKCU "${APP_REG}" "NoModify" 1
    WriteRegDWORD HKCU "${APP_REG}" "NoRepair" 1
SectionEnd

Section "Uninstall"
    SetShellVarContext current
    SetRegView 64
    ClearErrors
    Delete "$INSTDIR\Passagens.exe"
    ${If} ${Errors}
        MessageBox MB_OK|MB_ICONSTOP "Feche o Passagens e execute a desinstalação novamente." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
    Delete "$INSTDIR\Licenca-WebView2.txt"
    Delete "$SMPROGRAMS\Passagens.lnk"
    DeleteRegKey HKCU "${APP_REG}"
    Delete "$INSTDIR\Desinstalar.exe"
    RMDir "$INSTDIR"
SectionEnd

