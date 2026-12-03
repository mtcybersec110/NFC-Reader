"""NFC Reader - a cross platform reader / writer for the PN532 / PCR532 NFC-RFID device.

The package contains three modules:

``protocol``
    The low level PN532 Host Serial Unit (HSU) driver.
``cards``
    The card model, the read / write logic and the NDEF business card.
``cli`` / ``gui``
    The command line and the graphical user interface.

Everything runs on Windows, Linux and macOS - the only dependency is
``pyserial``.
"""

from .cards import BusinessCard, CardInfo, CardReader
from .protocol import Pn532, Pn532Error, list_serial_ports

__version__ = "1.0.0"

__all__ = [
    "BusinessCard",
    "CardInfo",
    "CardReader",
    "Pn532",
    "Pn532Error",
    "list_serial_ports",
    "__version__",
]
