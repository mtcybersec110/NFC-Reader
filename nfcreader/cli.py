"""Command line interface of the NFC Reader.

Examples::

    python main.py                                   # start the graphical app
    python main.py --list-ports
    python main.py --selftest COM4 115200
    python main.py --writetest COM4 115200 6 DEADBEEF
    python main.py --card COM4 115200 "Max" "+491701234567" "max@example.com" "https://example.com"
    python main.py --readcard COM4 115200
"""

from __future__ import annotations

import sys
import time
from typing import List, Optional

from .cards import BusinessCard, CardInfo, CardReader, to_hex
from .protocol import Pn532, list_serial_ports

DEFAULT_PORT = "COM4"
DEFAULT_BAUD = 115200


def _open(port: str, baud: int, verbose: bool = True) -> Optional[Pn532]:
    pn = Pn532(log=(lambda s: print("    " + s)) if verbose else None)
    try:
        pn.open(port, baud)
    except Exception as exc:
        print("OPEN FAILED: %s" % exc)
        return None
    return pn


def _connect(pn: Pn532) -> CardReader:
    print("\n-- wakeup --")
    pn.wakeup()
    print("\n-- GetFirmwareVersion --")
    firmware = pn.get_firmware_version()
    print("  firmware: %s" % (firmware or "NO RESPONSE"))
    print("\n-- SAMConfiguration --")
    print("  ok: %s" % pn.configure_sam())
    return CardReader(pn)


def _wait_for_card(reader: CardReader, seconds: float = 15.0) -> Optional[CardInfo]:
    print("\n-- polling for a card (up to %d s) --" % seconds)
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        card = reader.poll()
        if card is not None:
            return card
        time.sleep(0.3)
    return None


def cmd_list_ports() -> int:
    ports = list_serial_ports()
    if not ports:
        print("No serial ports found.")
        return 1
    print("Serial ports:")
    for port in ports:
        print("  " + port)
    return 0


def cmd_selftest(port: str, baud: int) -> int:
    print("=== NFC Reader self-test ===")
    print("port=%s baud=%d" % (port, baud))
    pn = _open(port, baud)
    if pn is None:
        return 1
    try:
        reader = _connect(pn)
        card = _wait_for_card(reader)
        if card is None:
            print("  no card detected")
            return 0

        print("\n-- card --")
        print("  Type     : %s" % card.type_name)
        print("  Protocol : %s" % card.protocol)
        print("  ATQA     : %s" % to_hex(card.atqa))
        print("  SAK      : 0x%02X" % card.sak)
        print("  UID      : %s" % to_hex(card.uid))
        print("  Pages    : %d x %d bytes" % (card.number_of_blocks, card.block_size))

        print("\n-- reading --")
        pages, error = reader.read_all(card)
        if error:
            print("  read error: %s" % error)
        for i in range(card.number_of_blocks):
            if i not in pages:
                break
            print("  %02d: %s" % (i, to_hex(pages[i])))
        print("\n  total pages read: %d" % len(pages))

        CardReader.apply_capability_container(card, pages)
        if card.capability_container is not None:
            print("  CC        : %s" % to_hex(card.capability_container))
        if not card.capability_container_valid:
            print("  WARNING   : the capability container is not a valid NTAG21x layout - "
                  "using the safe NTAG213 limits.")
        print("  Pages     : %d" % card.number_of_blocks)
        print("  Writable  : %s" % card.writable_range)
        if card.access_configuration is not None:
            print("  AC (p5)   : %s" % to_hex(card.access_configuration))
        print("  Password  : %s" % ("required (from page %d)" % card.password_required_from_page
                                   if card.password_protected else "not required"))
        return 0
    finally:
        pn.close()


def cmd_writetest(port: str, baud: int, page: int, hex_data: str,
                  password_hex: str = "") -> int:
    try:
        data = bytes.fromhex(hex_data.replace(" ", "").replace(":", ""))
    except ValueError:
        print("ERROR: the data argument is not valid hex.")
        return 1
    if len(data) != 4 and len(data) != 16:
        print("ERROR: the data must be 4 bytes (one page) or 16 bytes (four pages).")
        return 1

    password = None
    if password_hex:
        try:
            password = bytes.fromhex(password_hex.replace(" ", "").replace(":", ""))
        except ValueError:
            print("ERROR: the password is not valid hex.")
            return 1
        if len(password) != 4:
            print("ERROR: the password must be exactly 4 bytes (8 hex digits).")
            return 1

    print("=== NFC Reader write test ===")
    print("port=%s baud=%d page=%d data=%s" % (port, baud, page, to_hex(data)))
    pn = _open(port, baud)
    if pn is None:
        return 1
    try:
        reader = _connect(pn)
        card = _wait_for_card(reader)
        if card is None:
            print("ERROR: no card detected.")
            return 1

        print("  card      : %s  UID %s" % (card.type_name, to_hex(card.uid)))

        pages, _ = reader.read_all(card)
        CardReader.apply_capability_container(card, pages)
        capacity = (card.last_writable_page - card.first_writable_page + 1) * 4
        print("  writable  : %s (%d bytes)" % (card.writable_range, capacity))

        if not card.is_writable(page):
            print("  ERROR: page %d is outside the writable area (%s) - nothing was written."
                  % (page, card.writable_range))
            return 1

        before, error = reader.read_block(card, page)
        print("  before    : %s" % (to_hex(before) if before else "(unreadable: %s)" % error))

        # warn when the target page is inside an existing business card
        if card.has_business_card(pages) and page >= BusinessCard.START_PAGE:
            print("  WARNING: page %d is inside the business card data - this write destroys "
                  "the business card." % page)

        four_pages = len(data) == 16 and card.is_ultralight and page % 4 == 0
        if card.is_ultralight:
            if four_pages:
                ok, error = reader.write_pages(card, page, data, password)
            else:
                ok, error = reader.write_page(card, page, data, password)
        else:
            ok, error = reader.write_classic_block(card, page, data)

        if not ok:
            print("  WRITE FAILED: %s" % error)
            return 1
        print("  write     : OK (%s)" % to_hex(data))

        all_same = True
        for i in range(4 if four_pages else 1):
            after, error = reader.read_block(card, page + i)
            if after is None:
                print("  after     : page %d (unreadable: %s)" % (page + i, error))
                all_same = False
                continue
            print("  after     : page %d = %s" % (page + i, to_hex(after)))
            for k in range(min(4, len(after))):
                if after[k] != data[i * 4 + k]:
                    all_same = False
        print("  VERIFIED  : %s" % ("yes" if all_same else "NO (content differs)"))
        return 0 if all_same else 1
    finally:
        pn.close()


def cmd_card(port: str, baud: int, name: str, phone: str, email: str, link: str) -> int:
    card_data = BusinessCard(name, phone, email, link)
    print("=== NFC Reader business card test ===")
    print("port=%s baud=%d" % (port, baud))
    print("  name    : %s" % card_data.name)
    print("  phone   : %s" % card_data.phone)
    print("  email   : %s" % card_data.email)
    print("  link    : %s" % card_data.link)
    print("  message : %d bytes" % card_data.used_bytes)
    print("  NDEF    : %s" % to_hex(card_data.encode_message()))

    pn = _open(port, baud)
    if pn is None:
        return 1
    try:
        reader = _connect(pn)
        card = _wait_for_card(reader)
        if card is None:
            print("ERROR: no card detected.")
            return 1

        print("  card    : %s  UID %s" % (card.type_name, to_hex(card.uid)))
        pages, _ = reader.read_all(card)
        CardReader.apply_capability_container(card, pages)
        capacity = (card.last_writable_page - card.first_writable_page + 1) * 4
        print("  writable: %s (%d bytes)" % (card.writable_range, capacity))

        if card.has_business_card(pages):
            print("  note    : the card already holds a business card - it will be replaced.")

        data = card_data.encode_card_data()
        if data and len(data) > capacity:
            print("  ERROR: the message needs %d bytes, the card has %d." % (len(data), capacity))
            return 1

        write_data = data + b"\x00" * max(0, capacity - len(data))
        ok, error = reader.write_bytes(card, BusinessCard.START_PAGE, write_data)
        if not ok:
            print("  WRITE FAILED: %s" % error)
            return 1
        print("  write   : OK (%d bytes)" % len(write_data))

        check, error = reader.read_bytes(card, BusinessCard.START_PAGE, len(data))
        if check is None:
            print("  read back failed: %s" % error)
            return 1
        print("  after   : %s" % to_hex(check))
        print("  VERIFIED: %s" % ("yes" if check == data else "NO (content differs)"))

        decoded, error = BusinessCard.decode(check)
        if decoded is None:
            print("  DECODE FAILED: %s" % error)
            return 1
        print("  decoded : %s" % decoded.summary())
        same = (decoded.name == card_data.name and decoded.phone == card_data.phone
                and decoded.email == card_data.email and decoded.link == card_data.link)
        print("  ROUND TRIP: %s" % ("ok" if same else "FAILED"))
        return 0 if same else 1
    finally:
        pn.close()


def cmd_readcard(port: str, baud: int) -> int:
    print("=== NFC Reader business card read ===")
    print("port=%s baud=%d" % (port, baud))
    pn = _open(port, baud)
    if pn is None:
        return 1
    try:
        reader = _connect(pn)
        card = _wait_for_card(reader)
        if card is None:
            print("ERROR: no card detected.")
            return 1

        print("  card    : %s  UID %s" % (card.type_name, to_hex(card.uid)))
        capacity = (card.last_writable_page - card.first_writable_page + 1) * 4
        data, error = reader.read_bytes(card, BusinessCard.START_PAGE, capacity)
        if data is None:
            print("  read failed: %s" % error)
            return 1

        decoded, error = BusinessCard.decode(data)
        if decoded is None:
            print("  %s" % error)
            print("  raw     : %s" % to_hex(data))
            return 1

        print("  name    : %s" % decoded.name)
        print("  phone   : %s" % decoded.phone)
        print("  email   : %s" % decoded.email)
        print("  link    : %s" % decoded.link)
        return 0
    finally:
        pn.close()


def usage() -> None:
    print("""NFC Reader - PN532 / PCR532 NFC-RFID reader

Usage:
  python main.py                                  start the graphical app
  python main.py --list-ports                     show the serial ports
  python main.py --selftest [PORT] [BAUD]         console self-test
  python main.py --writetest PORT BAUD PAGE HEX [PASSWORD]
                                                   write one page (4 or 16 bytes hex)
  python main.py --card PORT BAUD NAME PHONE EMAIL LINK
                                                   write a business card to the tag
  python main.py --readcard PORT BAUD             read the business card back

Examples:
  python main.py --selftest COM4 115200
  python main.py --writetest COM4 115200 6 DEADBEEF
  python main.py --card COM4 115200 "Max Mustermann" "+491701234567" \\
      "max@example.com" "https://example.com/max\"""")


def main(argv: Optional[List[str]] = None) -> int:
    argv = list(sys.argv[1:] if argv is None else argv)

    if not argv:
        from .gui import run_gui

        return run_gui([])

    mode = argv[0].lower()

    if mode in ("--list-ports", "-l"):
        return cmd_list_ports()

    if mode in ("--help", "-h", "/?"):
        usage()
        return 0

    if mode in ("--selftest", "-t"):
        port = argv[1] if len(argv) > 1 else DEFAULT_PORT
        baud = int(argv[2]) if len(argv) > 2 else DEFAULT_BAUD
        return cmd_selftest(port, baud)

    if mode in ("--writetest", "-w"):
        port = argv[1] if len(argv) > 1 else DEFAULT_PORT
        baud = int(argv[2]) if len(argv) > 2 else DEFAULT_BAUD
        page = int(argv[3]) if len(argv) > 3 else 0
        hex_data = argv[4] if len(argv) > 4 else ""
        password = argv[5] if len(argv) > 5 else ""
        return cmd_writetest(port, baud, page, hex_data, password)

    if mode in ("--card", "-c"):
        port = argv[1] if len(argv) > 1 else DEFAULT_PORT
        baud = int(argv[2]) if len(argv) > 2 else DEFAULT_BAUD
        name = argv[3] if len(argv) > 3 else ""
        phone = argv[4] if len(argv) > 4 else ""
        email = argv[5] if len(argv) > 5 else ""
        link = argv[6] if len(argv) > 6 else ""
        return cmd_card(port, baud, name, phone, email, link)

    if mode in ("--readcard", "-r"):
        port = argv[1] if len(argv) > 1 else DEFAULT_PORT
        baud = int(argv[2]) if len(argv) > 2 else DEFAULT_BAUD
        return cmd_readcard(port, baud)

    if mode == "--gui":
        from .gui import run_gui

        return run_gui(argv[1:])

    usage()
    return 1
