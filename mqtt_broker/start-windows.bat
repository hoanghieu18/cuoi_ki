@echo off
setlocal
cd /d "%~dp0"

set "MOSQUITTO=%ProgramFiles%\Mosquitto\mosquitto.exe"
if not exist "%MOSQUITTO%" (
    echo Mosquitto not found at "%MOSQUITTO%".
    echo Install Mosquitto or update the MOSQUITTO path in this script.
    exit /b 1
)

for %%F in (tls\ca.crt tls\server.crt tls\server.key passwd acl) do (
    if not exist "%%F" (
        echo Required broker file missing: %%F
        exit /b 1
    )
)

"%MOSQUITTO%" -c mosquitto.windows.conf
