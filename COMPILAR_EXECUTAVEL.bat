@echo off
chcp 65001 >nul
title COMPILADOR DESKTOP - TELEPROMPTER BROADCAST STUDIO

echo ==============================================================
echo   COMPILANDO TELEPROMPTER STUDIO DESKTOP (.EXE NATIVO)
echo ==============================================================
echo.

cd /d "%~dp0"

set "CSC_BIN=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC_BIN%" (
    echo [ERRO] Compilador .NET Framework 64-bit nao encontrado em:
    echo %CSC_BIN%
    pause
    exit /b 1
)

"%CSC_BIN%" /target:winexe /out:TeleprompterStudio.exe /win32icon:teleprompter.ico "/resource:public\operator.html,operator.html" "/resource:public\prompter.html,prompter.html" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /optimize+ TeleprompterStudio.cs

if %ERRORLEVEL% EQU 0 (
    echo.
    echo [SUCESSO] Executavel TeleprompterStudio.exe gerado com sucesso!
) else (
    echo.
    echo [ERRO] Falha ao compilar TeleprompterStudio.exe.
)
echo.
pause

