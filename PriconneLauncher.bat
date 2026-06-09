@echo off
setlocal
title Priconne Private Server Launcher
chcp 65001 >nul

REM ── Rutas (ajusta GAME_EXE si tu juego está en otra carpeta) ──
set "SERVER_EXE=%~dp0src\PriconneServer\bin\Debug\net10.0\PriconneServer.exe"
set "GAME_EXE=C:\Users\jhon\priconner\PrincessConnectReDive.exe"

echo ============================================
echo   Priconne Private Server - Launcher
echo ============================================

REM ── 1) Arrancar el servidor si no está ya escuchando en 5080 ──
netstat -ano | findstr ":5080" | findstr "LISTENING" >nul
if %errorlevel%==0 (
    echo [OK] El servidor ya esta corriendo en 5080.
) else (
    echo [..] Arrancando servidor privado...
    start "PriconneServer" /min "%SERVER_EXE%"
    echo [..] Esperando a que el servidor este listo...
    :waitloop
    timeout /t 1 >nul
    netstat -ano | findstr ":5080" | findstr "LISTENING" >nul
    if errorlevel 1 goto waitloop
    echo [OK] Servidor listo.
)

REM ── 2) Lanzar el juego directamente (BepInEx se inyecta solo) ──
echo [..] Lanzando el juego...
start "" "%GAME_EXE%"

echo.
echo Todo listo. Puedes cerrar esta ventana.
timeout /t 4 >nul
endlocal
