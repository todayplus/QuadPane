; 4분할 탐색기 설치 프로그램 (NSIS 3, 유니코드)
; makensis -INPUTCHARSET UTF8 -DVER=1.4.0 -DSRC=<QuadPane.exe·사용설명서.html·app.ico가 있는 폴더> -DOUT=<결과 exe> installer.nsi
; 관리자 권한 없이 사용자 폴더(%LOCALAPPDATA%\Programs\QuadPane)에 설치 → 앱이 스스로 업데이트할 수 있음

Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"

!ifndef VER
  !define VER "1.4.0"
!endif
!ifndef SRC
  !define SRC "."
!endif
!ifndef OUT
  !define OUT "QuadPane_Setup.exe"
!endif
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\QuadPane"

Name "4분할 탐색기"
Caption "4분할 탐색기 v${VER} 설치"
OutFile "${OUT}"
InstallDir "$LOCALAPPDATA\Programs\QuadPane"
InstallDirRegKey HKCU "Software\QuadPane" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "4분할 탐색기 (QuadPane) v${VER}"
ShowInstDetails nevershow
ShowUninstDetails nevershow

!define MUI_ICON "${SRC}\app.ico"
!define MUI_UNICON "${SRC}\app.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "4분할 탐색기 v${VER} 설치"
!define MUI_WELCOMEPAGE_TEXT "4분할 창 · 창마다 탭 · 탭마다 미리보기가 있는 파일 탐색기를 이 PC에 설치합니다.$\r$\n$\r$\n관리자 권한 없이 내 사용자 폴더에 설치되며, 새 버전이 GitHub에 나오면 프로그램이 스스로 업데이트합니다.$\r$\n$\r$\n지금 쓰던 설정(탭·즐겨찾기·폴더 색)은 그대로 이어집니다."
!define MUI_FINISHPAGE_RUN "$INSTDIR\QuadPane.exe"
!define MUI_FINISHPAGE_RUN_TEXT "4분할 탐색기 실행"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\사용설명서.html"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "사용설명서 열기"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Korean"

VIProductVersion "${VER}.0"
VIAddVersionKey /LANG=${LANG_KOREAN} "ProductName" "4분할 탐색기 (QuadPane)"
VIAddVersionKey /LANG=${LANG_KOREAN} "FileDescription" "4분할 탐색기 설치"
VIAddVersionKey /LANG=${LANG_KOREAN} "FileVersion" "${VER}"
VIAddVersionKey /LANG=${LANG_KOREAN} "ProductVersion" "${VER}"
VIAddVersionKey /LANG=${LANG_KOREAN} "LegalCopyright" "© 2026 jkwoo"

Section "4분할 탐색기 (필수)" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"
  ; 실행 중이어도 설치되도록 옛 exe는 이름만 바꿔 둠 (다음에 켤 때 프로그램이 지움)
  Delete "$INSTDIR\QuadPane.old.exe"
  IfFileExists "$INSTDIR\QuadPane.exe" 0 +2
    Rename "$INSTDIR\QuadPane.exe" "$INSTDIR\QuadPane.old.exe"
  File "${SRC}\QuadPane.exe"
  File "${SRC}\사용설명서.html"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateShortcut "$SMPROGRAMS\4분할 탐색기.lnk" "$INSTDIR\QuadPane.exe" "" "$INSTDIR\QuadPane.exe" 0
  WriteRegStr HKCU "Software\QuadPane" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "4분할 탐색기 (QuadPane)"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${VER}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "jkwoo"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\QuadPane.exe"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${UNKEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegStr HKCU "${UNKEY}" "URLInfoAbout" "https://github.com/todayplus/QuadPane"
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNKEY}" "EstimatedSize" "$0"
SectionEnd

Section "바탕화면 바로가기" SecDesktop
  CreateShortcut "$DESKTOP\4분할 탐색기.lnk" "$INSTDIR\QuadPane.exe" "" "$INSTDIR\QuadPane.exe" 0
SectionEnd

LangString DESC_MAIN ${LANG_KOREAN} "프로그램과 사용설명서, 시작 메뉴 바로가기"
LangString DESC_DESK ${LANG_KOREAN} "바탕화면에 바로가기를 만듭니다"
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_MAIN)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} $(DESC_DESK)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  Delete "$INSTDIR\QuadPane.exe"
  IfFileExists "$INSTDIR\QuadPane.exe" 0 +3
    MessageBox MB_ICONEXCLAMATION|MB_OK "4분할 탐색기가 실행 중입니다. 모두 닫은 뒤 다시 지워 주세요."
    Abort
  Delete "$INSTDIR\QuadPane.old*.exe"
  Delete "$INSTDIR\사용설명서.html"
  Delete "$INSTDIR\uninstall.exe"
  RMDir /r "$INSTDIR\~qpupdate"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\4분할 탐색기.lnk"
  Delete "$DESKTOP\4분할 탐색기.lnk"
  DeleteRegKey HKCU "${UNKEY}"
  DeleteRegKey HKCU "Software\QuadPane"
  ; 설정(%APPDATA%\QuadPane)은 남김 — 다시 설치하면 그대로 이어짐
SectionEnd
