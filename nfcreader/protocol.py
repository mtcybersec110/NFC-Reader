"""Low level driver for a PN532 / PCR532 NFC reader in Host Serial Unit (HSU) mode.

The wire format was verified byte for byte against a real PN532 behind a USB
CDC bridge and against the traffic of the legitimate ``libnfc`` driver::

    Host  -> PN532 : 00 00 FF | LEN | LCS | D4 | CMD... | DCS | 00
    PN532 -> Host  : 00 00 FF | LEN | LCS | D5 | RSP... | DCS | 00
    ACK              : 00 00 FF 00 FF 00
    NACK             : 00 00 FF FF FF 00 00

* ``LEN`` counts the TFI **plus** the payload, i.e. ``LEN = len(payload) + 1``.
* ``LCS = 0x100 - LEN``.
* ``DCS = 0x100 - (TFI + sum(payload))`` - the TFI is included in the sum.
* The trailing ``0x00`` is the postamble.
* The response code is always **command code + 1**.

This module only needs ``pyserial`` and therefore runs on Windows, Linux and
macOS unchanged.
"""

from __future__ import annotations

import threading
import time
from typing import Callable, List, Optional

import serial

__all__ = ["Pn532", "Pn532Error", "list_serial_ports"]


class Pn532Error(Exception):
    """Raised for protocol level problems (timeout, NACK, unexpected frame)."""


# --- PN532 command codes ---------------------------------------------------
CMD_GET_FIRMWARE_VERSION = 0x02
CMD_SAM_CONFIGURATION = 0x14
CMD_IN_AUTHENTICATE = 0x22
CMD_IN_DATA_EXCHANGE = 0x40
CMD_IN_LIST_PASSIVE_TARGET = 0x4A

# --- PN532 response codes (command + 1) ------------------------------------
RSP_GET_FIRMWARE_VERSION = 0x03
RSP_SAM_CONFIGURATION = 0x15
RSP_IN_AUTHENTICATE = 0x23
RSP_IN_DATA_EXCHANGE = 0x41
RSP_IN_LIST_PASSIVE_TARGET = 0x4B

# --- card (ISO14443A) command bytes ---------------------------------------
CARD_MIFARE_READ = 0x30
CARD_MIFARE_WRITE = 0xA0
CARD_ULTRALIGHT_WRITE = 0xA2
CARD_ULTRALIGHT_MULTI_WRITE = 0xA3
CARD_ULTRALIGHT_PWD_AUTH = 0x24
CARD_ULTRALIGHT_AUTH = 0x22
CARD_MIFARE_AUTH_A = 0x60
CARD_MIFARE_AUTH_B = 0x61

TFI_HOST_TO_PN532 = 0xD4
TFI_PN532_TO_HOST = 0xD5

#: TFI of the PN532 error frame ("command not supported").
TFI_ERROR_FRAME = 0x7F

#: The HSU wake up sequence - without it the reader answers *nothing*.
WAKEUP = bytes([0x55, 0x55] + [0x00] * 14)


def list_serial_ports() -> List[str]:
    """Returns the serial ports of this machine (Windows ``COMx``, POSIX ``/dev/...``)."""
    try:
        from serial.tools import list_ports

        found = [p.device for p in list_ports.comports()]
    except Exception:
        found = []
    return sorted(found)


class Pn532:
    """A PN532 on a serial port.

    :param log: optional callable that receives one protocol log line at a time.
    """

    def __init__(self, log: Optional[Callable[[str], None]] = None) -> None:
        self._port: Optional[serial.Serial] = None
        self._lock = threading.RLock()
        self._log = log
        self.firmware: Optional[str] = None
        self.last_error: Optional[str] = None

    # ------------------------------------------------------------------ setup

    def open(self, port_name: str, baudrate: int = 115200, timeout: float = 0.1) -> None:
        """Opens the serial port (8N1, no flow control)."""
        self.close()
        self._port = serial.Serial(
            port=port_name,
            baudrate=baudrate,
            bytesize=serial.EIGHTBITS,
            parity=serial.PARITY_NONE,
            stopbits=serial.STOPBITS_ONE,
            timeout=timeout,
            write_timeout=1.0,
            rtscts=False,
            dsrdtr=False,
        )
        try:
            self._port.dtr = True
            self._port.rts = True
        except Exception:
            pass
        self.log("opened %s @ %d baud, 8N1" % (port_name, baudrate))

    def close(self) -> None:
        if self._port is not None:
            try:
                self._port.close()
            except Exception:
                pass
            self._port = None

    @property
    def is_open(self) -> bool:
        return self._port is not None and self._port.is_open

    @property
    def port_name(self) -> Optional[str]:
        return self._port.port_name if self._port is not None else None

    # ------------------------------------------------------------------ logging

    def log(self, text: str) -> None:
        if self._log is not None:
            self._log(text)

    def _log_hex(self, label: str, data: bytes) -> None:
        if self._log is None:
            return
        self.log("%s: %s" % (label, " ".join("%02X" % b for b in data)))

    # ------------------------------------------------------------------ low level

    def _read_exactly(self, count: int, deadline: float) -> bytes:
        """Reads exactly ``count`` bytes, giving up at ``deadline``.

        The serial port keeps a fixed short timeout (0.1 s) so that pyserial
        does not have to reconfigure the port for every single byte.
        """
        assert self._port is not None
        buf = bytearray()
        while len(buf) < count:
            if time.monotonic() > deadline:
                raise Pn532Error("Timeout waiting for data from the reader.")
            chunk = self._port.read(count - len(buf))
            if chunk:
                buf += chunk
        return bytes(buf)

    def _read_frame(self, timeout: float):
        """Reads one complete PN532 frame.

        Returns the body ``[TFI, PAYLOAD, DCS, postamble]`` or ``None`` for a NACK.
        """
        assert self._port is not None
        deadline = time.monotonic() + timeout

        # hunt for the 00 00 FF preamble
        b1 = b2 = -1
        while True:
            if time.monotonic() > deadline:
                raise Pn532Error("Timeout waiting for data from the reader.")
            chunk = self._port.read(1)
            if not chunk:
                continue
            b = chunk[0]
            if b2 == 0x00 and b1 == 0x00 and b == 0xFF:
                break
            b2, b1 = b1, b

        length = self._read_exactly(1, deadline)[0]
        lcs = self._read_exactly(1, deadline)[0]

        if length == 0x00 and lcs == 0xFF:                 # ACK
            self._read_exactly(1, deadline)
            return b"\x00\x00"
        if length == 0xFF and lcs == 0xFF:                 # NACK
            self._read_exactly(2, deadline)
            return None
        if ((length + lcs) & 0xFF) != 0:
            self.log("resync (bad length checksum LEN=0x%02X)" % length)
            return self._read_frame(timeout)

        body = self._read_exactly(length + 2, deadline)
        return body

    @staticmethod
    def build_command(cmd: bytes) -> bytes:
        """Builds the host -> PN532 frame."""
        length = (len(cmd) + 1) & 0xFF
        lcs = (~length + 1) & 0xFF
        checksum = (TFI_HOST_TO_PN532 + sum(cmd)) & 0xFF
        dcs = (~checksum + 1) & 0xFF
        return bytes([0x00, 0x00, 0xFF, length, lcs, TFI_HOST_TO_PN532]) + bytes(cmd) + bytes([dcs, 0x00])

    def command(self, cmd: bytes, timeout: float = 2.0) -> Optional[bytes]:
        """Sends a PN532 command and returns the response payload (TFI + data)."""
        with self._lock:
            assert self._port is not None
            frame = self.build_command(cmd)
            self._log_hex("TX", frame)
            self._port.write(frame)

            ack = self._read_frame(timeout)
            if ack is None:
                self.last_error = "The reader answered with a NACK."
                self.log("RX: NACK from reader")
                return None
            if ack[0] != 0x00:
                self.last_error = "Unexpected reply from the reader."
                self.log("RX: unexpected reply")
                return None
            self.log("RX: ACK")

            resp = self._read_frame(timeout)
            if resp is None:
                self.last_error = "The reader answered with a NACK."
                self.log("RX: NACK")
                return None
            self._log_hex("RX", resp)

            if resp[0] == TFI_ERROR_FRAME:
                # 00 00 FF 01 FF 7F <DCS> 00 - "this command is not supported"
                self.last_error = ("The reader firmware rejected the command "
                                   "(PN532 error frame 0x7F).")
                self.log("RX: " + self.last_error)
                return None
            if resp[0] != TFI_PN532_TO_HOST:
                self.last_error = "Unexpected reply from the reader."
                return None

            return resp[1:-2]        # drop TFI, DCS and postamble

    # ------------------------------------------------------------------ commands

    def wakeup(self) -> None:
        """HSU wake up - takes the PN532 out of Low Vbat mode."""
        with self._lock:
            assert self._port is not None
            self._port.write(WAKEUP)
            time.sleep(0.08)
            self.log("TX: wakeup 55 55 00 00 ...")
            try:
                self._port.reset_input_buffer()
            except Exception:
                pass
            time.sleep(0.25)
            try:
                self._port.reset_input_buffer()
            except Exception:
                pass

    def get_firmware_version(self) -> Optional[str]:
        for attempt in range(3):
            data = self.command(bytes([CMD_GET_FIRMWARE_VERSION]), 2.0)
            if data and len(data) >= 5 and data[0] == RSP_GET_FIRMWARE_VERSION:
                self.firmware = ("PN532 IC=0x%02X, firmware v%d.%d, rev %d, support 0x%02X"
                                 % (data[1], data[2] // 10, data[2] % 10, data[3], data[4]))
                return self.firmware
            if attempt < 2:
                self.log("no response to GetFirmwareVersion, retrying...")
                time.sleep(0.3)
        return None

    def configure_sam(self) -> bool:
        data = self.command(bytes([CMD_SAM_CONFIGURATION, 0x01]), 2.0)
        return bool(data and len(data) >= 1 and data[0] == RSP_SAM_CONFIGURATION)

    def exchange(self, target: int, payload: bytes) -> Optional[bytes]:
        """InDataExchange (0x40). Returns ``[0x41, status, card response...]``."""
        data = self.command(bytes([CMD_IN_DATA_EXCHANGE, target]) + bytes(payload), 2.0)
        if not data or len(data) < 2 or data[0] != RSP_IN_DATA_EXCHANGE:
            return None
        return data

    def authenticate(self, target: int, auth_command: int, block: int,
                     key: bytes, uid: bytes) -> Optional[str]:
        """MIFARE Classic key authentication. Returns None on success or an error text."""
        cmd = bytes([CMD_IN_AUTHENTICATE, auth_command, block]) + bytes(key) + bytes(uid)
        data = self.command(cmd, 2.0)
        if data is None:
            return "No response from the reader."
        if len(data) < 2 or data[0] != RSP_IN_AUTHENTICATE:
            return "Unexpected authentication response."
        if data[1] != 0x00:
            return "Authentication failed (status 0x%02X)." % data[1]
        return None
