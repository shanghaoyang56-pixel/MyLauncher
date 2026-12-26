@echo off
chcp 65001 >nul
setlocal
rem 一键发布 MyLauncher：提前编好机器码（ReadyToRun），启动和第一次搜索不用临时编译，内存更少、打开更快。
rem 用法：双击本文件。只在本仓库里生成 publish 文件夹，不往电脑上装任何东西。

cd /d "%~dp0"

tasklist /fi "imagename eq MyLauncher.exe" 2>nul | find /i "MyLauncher.exe" >nul
if not errorlevel 1 goto running

where dotnet >nul 2>nul
if errorlevel 1 goto nodotnet

echo 正在发布。第一次会下载预编译工具，需要联网，大约一两分钟。
dotnet publish src\Launcher.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
if errorlevel 1 goto failed

echo.
echo 发布好了：%cd%\publish\MyLauncher.exe
echo 以后运行这个 exe 就行。想开机自启，打开它以后在设置的“启动和收起”里打开“开机自动启动”。
goto end

:running
echo MyLauncher 正在运行。请先在任务栏托盘图标上右键选“退出”，再运行本脚本。
goto end

:nodotnet
echo 没找到 dotnet。请先装好 .NET 10 SDK。
goto end

:failed
echo 发布失败，上面是出错信息。

:end
pause
