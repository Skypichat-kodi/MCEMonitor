@echo off
setlocal enabledelayedexpansion

REM ============================================
REM  Build APK MCEMonitorClient (Android Release)
REM ============================================

REM --- Configuration ---
set PROJECT_DIR=Z:\Compilations Programmes\Projet MCEMonitor\AndroidClient\MCEMonitorClient.Maui
set DEST_DIR=Z:\Compilations Programmes\Projet MCEMonitor\MCEMonitor Ver 1.0\Android APK
set KEYSTORE=mcemonitor.keystore
set ALIAS=mcemonitor

REM --- Mot de passe du keystore ---
set /p KEYPASS=Mot de passe keystore :

REM ============================================
REM  Verifications
REM ============================================
if not exist "%PROJECT_DIR%" (
    echo [ERREUR] Dossier projet introuvable :
    echo   %PROJECT_DIR%
    pause
    exit /b 1
)

if not exist "%PROJECT_DIR%\%KEYSTORE%" (
    echo [ERREUR] Keystore introuvable :
    echo   %PROJECT_DIR%\%KEYSTORE%
    echo.
    echo Cree-le avec :
    echo   keytool -genkeypair -v -keystore %KEYSTORE% -alias %ALIAS% -keyalg RSA -keysize 2048 -validity 10000
    pause
    exit /b 1
)

if "%KEYPASS%"=="" (
    echo [ERREUR] Mot de passe keystore vide.
    pause
    exit /b 1
)

REM ============================================
REM  Verification / restauration des workloads
REM ============================================
echo.
echo ============================================
echo   Verification des charges de travail .NET
echo ============================================
echo.

cd /d "%PROJECT_DIR%"

dotnet workload restore
if errorlevel 1 (
    echo.
    echo ============================================
    echo   [ERREUR] Restauration des workloads echouee
    echo ============================================
    echo.
    echo Essaie manuellement :
    echo   dotnet workload install maui-android
    echo.
    echo Si necessaire, lance le terminal en administrateur.
    pause
    exit /b 1
)

echo.
echo Workloads OK.
echo.

REM ============================================
REM  Version : celle de la suite, calculee comme GitVersion
REM  Le dernier tag vX.Y.Z, puis le nombre de commits depuis.
REM  Tant qu il reste des commits apres le tag, GitVersion incremente le
REM  correctif : v3.5.4 + 50 commits donnent 3.5.5, ce que les assemblies
REM  .NET annoncent. Le script reprenait le tag brut, d ou un APK reste en
REM  3.5.4 pendant que le reste de la suite annoncait 3.5.5.
REM ============================================
set APP_VERSION=0.0.0
set APP_CODE=1
set TAG_VERSION=
set COMMITS=0

for /f "delims=" %%v in ('git describe --tags --abbrev^=0 --match "v*" 2^>nul') do set TAG_VERSION=%%v

if not "!TAG_VERSION!"=="" (
    for /f "delims=" %%c in ('git rev-list --count !TAG_VERSION!..HEAD 2^>nul') do set COMMITS=%%c

    set TAG_VERSION=!TAG_VERSION:v=!

    for /f "tokens=1,2,3 delims=." %%x in ("!TAG_VERSION!") do (
        set MAJ=%%x
        set MIN=%%y
        set COR=%%z
    )

    if !COMMITS! GTR 0 set /a COR+=1

    set APP_VERSION=!MAJ!.!MIN!.!COR!
    set /a APP_CODE=MAJ*10000 + MIN*100 + COR
)

echo Version APK : !APP_VERSION!  (versionCode !APP_CODE!)


REM ============================================
REM  Compilation
REM ============================================
echo.
echo ============================================
echo   Compilation APK Release Android
echo   Projet : MCEMonitorClient.Maui
echo ============================================
echo.

dotnet publish -f net8.0-android -c Release ^
    -p:ApplicationDisplayVersion=!APP_VERSION! ^
    -p:ApplicationVersion=!APP_CODE! ^
    -p:AndroidKeyStore=true ^
    -p:AndroidSigningKeyStore=%KEYSTORE% ^
    -p:AndroidSigningKeyAlias=%ALIAS% ^
    -p:AndroidSigningKeyPass=%KEYPASS% ^
    -p:AndroidSigningStorePass=%KEYPASS% ^
    -p:AndroidPackageFormat=apk

if errorlevel 1 (
    echo.
    echo ============================================
    echo   [ERREUR] La compilation a echoue
    echo ============================================
    pause
    exit /b 1
)

REM ============================================
REM  Copie de l'APK
REM ============================================
set APK_SRC=%PROJECT_DIR%\bin\Release\net8.0-android\publish\com.mcemonitor.client-Signed.apk

if not exist "%APK_SRC%" (
    echo.
    echo [ERREUR] APK non trouve :
    echo   %APK_SRC%
    pause
    exit /b 1
)

if not exist "%DEST_DIR%" (
    echo Creation du dossier destination...
    mkdir "%DEST_DIR%"
)

copy /Y "%APK_SRC%" "%DEST_DIR%\MCEMonitorClient.apk" >nul

if errorlevel 1 (
    echo [ERREUR] Copie de l'APK echouee.
    pause
    exit /b 1
)

echo.
echo ============================================
echo   BUILD TERMINE
echo.
echo   APK : %DEST_DIR%\MCEMonitorClient.apk
echo ============================================
echo.

pause
endlocal