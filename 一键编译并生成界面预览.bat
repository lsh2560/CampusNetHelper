@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo 正在编译并生成界面预览，请稍候...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tests\Build-StylePreview.ps1"
echo.
type "%~dp0preview-build\build-log.txt"
echo.
echo 预览图片在 tests\style-preview 文件夹；新版程序在 preview-build\CampusNetHelper.exe
