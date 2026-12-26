@echo off
setlocal
cd /d "%~dp0"
echo ============================================
echo   NTU SMART PARKING - Khoi chay he thong
echo ============================================
if not exist ".venv\Scripts\python.exe" (
    echo [LOI] Chua co moi truong ao .venv. Hay chay cac lenh cai dat trong README.md truoc.
    pause
    exit /b 1
)
echo [0/2] Dong tien trinh Web cu tren cong 5555 (neu con chay)...
taskkill /F /IM NTUSmartParking.exe >nul 2>&1
for /f "tokens=5" %%a in ('netstat -ano ^| findstr ":5555 " ^| findstr "LISTENING"') do taskkill /F /PID %%a >nul 2>&1
echo [1/2] Khoi chay dich vu quet bien so (cong 8000)...
for /f "tokens=5" %%a in ('netstat -ano ^| findstr ":8000 " ^| findstr "LISTENING"') do goto :alpr_running
start "NTU ALPR Service (8000)" /D "%~dp0" cmd /k ".venv\Scripts\python.exe -m uvicorn alpr_ai_service.app.main:app --host 127.0.0.1 --port 8000"
timeout /t 3 /nobreak >nul
goto :start_web
:alpr_running
echo       Dich vu quet bien so cong 8000 dang chay san.
:start_web
echo [2/2] Bien dich va khoi chay Web Backend (cong 5555)...
start "NTU Smart Parking Web (5555)" /D "%~dp0Backend" cmd /k dotnet run --urls http://localhost:5555
timeout /t 5 /nobreak >nul
start http://localhost:5555
echo Da mo trinh duyet tai http://localhost:5555
endlocal
