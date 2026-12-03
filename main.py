#!/usr/bin/env python3
"""Entry point of the NFC Reader.

Start the graphical application::

    python main.py

or use one of the command line modes::

    python main.py --list-ports
    python main.py --selftest COM4 115200
    python main.py --writetest COM4 115200 6 DEADBEEF
    python main.py --card COM4 115200 "Max" "+491701234567" "max@example.com" "https://example.com"
    python main.py --readcard COM4 115200

The Windows build (``NFCReader.exe``) and the Python build use exactly the same
protocol, so both can talk to the same reader and the same cards.
"""

from __future__ import annotations

import sys

from nfcreader.cli import main

if __name__ == "__main__":
    sys.exit(main())
