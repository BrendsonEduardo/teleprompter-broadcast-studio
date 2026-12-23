@echo off
chcp 65001 >nul
title TELEPROMPTER BROADCAST STUDIO - MASTER LAUNCHER

if exist "%~dp0TeleprompterStudio.exe" (
    start "" "%~dp0TeleprompterStudio.exe"
    exit /b 0
)

echo ==============================================================
echo   TELEPROMPTER BROADCAST STUDIO (PROMPTER_MASTER_OUT)
echo ==============================================================
echo.

set "NODE_BIN="
where node >nul 2>nul
if %ERRORLEVEL% EQU 0 (
    set "NODE_BIN=node"
) else if exist "C:\Program Files\nodejs\node.exe" (
    set "NODE_BIN=C:\Program Files\nodejs\node.exe"
)

if defined NODE_BIN (
    echo [OK] Node.js detectado! Iniciando Servidor Broadcast na porta 3000...
    start "" "http://localhost:3000/operator.html"
    start "" "http://localhost:3000/prompter.html"
    "%NODE_BIN%" "%~dp0server.js"
) else (
    echo [AVISO] Node.js nao esta instalado neste computador.
    echo [OK] Iniciando o MVP em Modo Direto 60Hz no navegador...
    echo.
    start "" "%~dp0public\operator.html"
    start "" "%~dp0public\prompter.html"
    pause
)
