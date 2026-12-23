@echo off
chcp 65001 >nul
setlocal
set "SRC=%~dp0CadDetailLibrary.bundle"
set "DST=%APPDATA%\Autodesk\ApplicationPlugins\CadDetailLibrary.bundle"

if not exist "%SRC%\PackageContents.xml" (
    echo [错误] 未找到 CadDetailLibrary.bundle，请先解压完整压缩包再运行。
    pause
    exit /b 1
)

tasklist /FI "IMAGENAME eq acad.exe" 2>NUL | find /I "acad.exe" >NUL
if "%ERRORLEVEL%"=="0" (
    echo [提示] 检测到 AutoCAD 正在运行，请先关闭所有 AutoCAD 窗口后再安装。
    pause
    exit /b 1
)

if exist "%DST%" (
    rmdir /s /q "%DST%"
)
xcopy "%SRC%" "%DST%\" /E /I /Y /Q >nul

echo.
echo ========================================================
echo   AutoCAD 通用大样图库管理器 安装成功！
echo   安装路径: %DST%
echo   启动 AutoCAD 后，在命令行输入 CTLIB 即可打开图库。
echo   支持版本: AutoCAD 2018 ~ 2026+
echo ========================================================
echo.
pause
