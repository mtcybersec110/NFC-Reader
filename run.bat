@echo off
REM ---------------------------------------------------------------------------
REM  Starts the NFC Reader (Windows).
REM
REM  Installs the missing Python dependency on the first run.
REM ---------------------------------------------------------------------------
setlocal
cd /d "%~dp0"

where python >nul 2>nul
if errorlevel 1 (
  echo.
  echo ERROR: Python 3 was not found on this computer.
  echo        Install it from https://www.python.org/downloads/ and tick
  echo        "Add python.exe to PATH" during the installation.
  echo.
  pause
  exit /b 1
)

python -c "import serial" >nul 2>nul
if errorlevel 1 (
  echo Installing the missing dependency pyserial ...
  python -m pip install --user -r requirements.txt
  if errorlevel 1 (
    echo.
    echo ERROR: the installation failed. Try it manually:
    echo        python -m pip install -r requirements.txt
    echo.
    pause
    exit /b 1
  )
)

python main.py %*
endlocal
