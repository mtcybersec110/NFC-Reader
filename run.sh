#!/bin/sh
# ---------------------------------------------------------------------------
# Starts the NFC Reader (Linux / macOS).
#
# Installs the missing Python dependency on the first run.
# ---------------------------------------------------------------------------
set -e
cd "$(dirname "$0")"

PYTHON=python3
if ! command -v "$PYTHON" >/dev/null 2>&1; then
    PYTHON=python
fi

if ! command -v "$PYTHON" >/dev/null 2>&1; then
    echo
    echo "ERROR: Python 3 was not found."
    echo "       Ubuntu/Debian : sudo apt install python3 python3-tk python3-serial"
    echo "       Fedora        : sudo dnf install python3 python3-tkinter python3-pyserial"
    echo "       macOS         : brew install python-tk"
    echo
    exit 1
fi

if ! "$PYTHON" -c "import serial" >/dev/null 2>&1; then
    echo "Installing the missing dependency pyserial ..."
    "$PYTHON" -m pip install --user -r requirements.txt
fi

exec "$PYTHON" main.py "$@"
