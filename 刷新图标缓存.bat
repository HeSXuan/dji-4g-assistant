@echo off
chcp 65001 >nul
echo 正在刷新 Windows 图标缓存...
ie4uinit.exe -show
timeout /t 2 >nul
echo 完成。如果桌面/资源管理器里还是旧图标：
echo   1) 在空白处按 F5 刷新
echo   2) 或把 EXE 复制到另一个文件夹再看
echo   3) 桌面快捷方式请删除后重新创建
pause
