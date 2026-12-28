@echo off
chcp 65001 >nul
setlocal
rem 打包 MyLauncher，给别人用：在 dist 文件夹里生成两个压缩包，解压就能运行。
rem   MyLauncher-版本-win-x64.zip          自带运行环境，约 60 MB，别人什么都不用装
rem   MyLauncher-版本-win-x64-needs-dotnet10.zip  只有程序，约几 MB，要先装 .NET 10 桌面运行时
rem 用法：双击本文件。只在本仓库里生成 dist 文件夹，不往电脑上装任何东西。打包前会先跑一遍测试。

cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 goto nodotnet

for /f "usebackq delims=" %%v in (`dotnet msbuild src\Launcher.App -getProperty:Version -nologo`) do set VER=%%v
if "%VER%"=="" set VER=dev
echo 版本：%VER%

echo.
echo [1/4] 跑测试……
dotnet test tests\Launcher.Core.Tests -c Release --nologo -v q
if errorlevel 1 goto failed

if exist dist rmdir /s /q dist
mkdir dist

echo.
echo [2/4] 打包自带运行环境的版本（第一次要联网下载，几分钟）……
dotnet publish src\Launcher.App -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o dist\full --nologo
if errorlevel 1 goto failed

echo.
echo [3/4] 打包只有程序的版本……
dotnet publish src\Launcher.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o dist\small --nologo
if errorlevel 1 goto failed

echo.
echo [4/4] 压缩……
powershell -NoProfile -Command "Compress-Archive -Path 'dist\full\*' -DestinationPath 'dist\MyLauncher-%VER%-win-x64.zip' -Force; Compress-Archive -Path 'dist\small\*' -DestinationPath 'dist\MyLauncher-%VER%-win-x64-needs-dotnet10.zip' -Force"
if errorlevel 1 goto failed
rmdir /s /q dist\full
rmdir /s /q dist\small

echo.
echo 打包好了，在 %cd%\dist：
dir /b dist
echo 可以把这两个压缩包上传到 GitHub 的 Release 页面。
goto end

:nodotnet
echo 没找到 dotnet。请先装好 .NET 10 SDK。
goto end

:failed
echo 打包失败，上面是出错信息。

:end
pause
