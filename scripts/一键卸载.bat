@echo off
chcp 65001 >nul
setlocal
set "DST=%APPDATA%\Autodesk\ApplicationPlugins\CadDetailLibrary.bundle"

tasklist /FI "IMAGENAME eq acad.exe" 2>NUL | find /I "acad.exe" >NUL
if "%ERRORLEVEL%"=="0" (
    echo [提示] 检测到 AutoCAD 正在运行，请先关闭所有 AutoCAD 窗口后再卸载。
    pause
    exit /b 1
)

if exist "%DST%" (
    rmdir /s /q "%DST%"
    echo 已成功卸载 CadDetailLibrary 插件。
) else (
    echo 未检测到已安装的 CadDetailLibrary 插件。
)
pause
