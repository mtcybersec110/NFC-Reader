"""Card model, read/write support and the digital business card.

Everything in here is platform independent - it only talks to :class:`Pn532`.
"""

from __future__ import annotations

from typing import Dict, List, Optional, Tuple

from .protocol import (
    CARD_MIFARE_AUTH_A,
    CARD_MIFARE_AUTH_B,
    CARD_MIFARE_READ,
    CARD_MIFARE_WRITE,
    CARD_ULTRALIGHT_AUTH,
    CARD_ULTRALIGHT_MULTI_WRITE,
    CARD_ULTRALIGHT_PWD_AUTH,
    CARD_ULTRALIGHT_WRITE,
    CMD_IN_LIST_PASSIVE_TARGET,
    RSP_IN_LIST_PASSIVE_TARGET,
    Pn532,
)

__all__ = ["CardInfo", "CardReader", "BusinessCard"]


def to_hex(data: bytes) -> str:
    """``b'\\x01\\x02'`` -> ``'01 02'``."""
    return " ".join("%02X" % b for b in data)


class CardInfo:
    """Everything the app knows about the card that is currently on the reader."""

    def __init__(self) -> None:
        self.uid: bytes = b""
        self.atqa: bytes = b""
        self.sak: int = 0
        self.target_number: int = 0
        self.type_name: str = "Unknown"
        self.protocol: str = "ISO14443A"
        self.number_of_blocks: int = 0
        self.block_size: int = 16
        self.needs_authentication: bool = False

        # --- write support
        self.is_ultralight: bool = False
        self.first_writable_page: int = 0
        self.last_writable_page: int = -1
        self.writable_range: str = ""
        self.capability_container: Optional[bytes] = None
        self.capability_container_valid: bool = True
        self.access_configuration: Optional[bytes] = None
        self.password_protected: bool = False
        self.password_required_from_page: int = 4

    def is_writable(self, page: int) -> bool:
        return self.first_writable_page <= page <= self.last_writable_page

    def capacity_bytes(self) -> int:
        """Number of writable bytes in the user memory."""
        if self.last_writable_page < self.first_writable_page:
            return 0
        return (self.last_writable_page - self.first_writable_page + 1) * 4

    def has_business_card(self, pages: Optional[Dict[int, bytes]] = None) -> bool:
        """True when the card holds a business card (an NDEF message).

        :param pages: the memory map that was read from the card
        """
        if not self.is_ultralight or not pages:
            return False
        first = pages.get(BusinessCard.START_PAGE)
        if not first or len(first) < 4:
            return False
        return first[0] == 0x03 and first[1] > 0

    @property
    def unit(self) -> str:
        """``'page'`` for Ultralight/NTAG, ``'block'`` for MIFARE Classic."""
        return "page" if self.block_size == 4 else "block"


class CardReader:
    """Reads and writes cards through a :class:`Pn532`."""

    def __init__(self, pn532: Pn532) -> None:
        self._pn = pn532

    # ------------------------------------------------------------------ polling

    def poll(self) -> Optional[CardInfo]:
        """Polls for a passive ISO14443A target.

        Returns ``None`` when no card is present - a timeout is *not* an error.
        """
        try:
            # 4 s: this reader needs roughly 0.8 s to answer when no card is present.
            data = self._pn.command(bytes([CMD_IN_LIST_PASSIVE_TARGET, 0x01, 0x00]), 4.0)
        except Exception:
            return None
        if not data or len(data) < 3 or data[0] != RSP_IN_LIST_PASSIVE_TARGET:
            return None

        p = 1
        number_of_targets = data[p]
        p += 1
        if number_of_targets < 1:
            return None

        card = CardInfo()
        if p >= len(data):
            return None
        card.target_number = data[p]
        p += 1
        if p + 2 > len(data):
            return None
        card.atqa = bytes(data[p:p + 2])
        p += 2
        if p >= len(data):
            return None
        card.sak = data[p]
        p += 1
        if p >= len(data):
            return None
        uid_len = data[p]
        p += 1
        if uid_len < 0 or uid_len > 10 or p + uid_len > len(data):
            return None
        card.uid = bytes(data[p:p + uid_len])

        self._describe(card)
        return card

    @staticmethod
    def _describe(card: CardInfo) -> None:
        atqa = (card.atqa[0] << 8) | card.atqa[1] if len(card.atqa) >= 2 else 0

        if len(card.uid) == 7 or atqa == 0x00DF:
            card.type_name = "MIFARE Ultralight / NTAG"
            card.protocol = "ISO14443A"
            card.number_of_blocks = 45           # NTAG213, the read stops on error
            card.block_size = 4
            card.needs_authentication = False
            card.is_ultralight = True
            # Pages 0-2 = UID/BCC, 3 = internal, 4 = CC, 5 = access config.
            # None of them are ever written by this application.
            # Until the CC has been read the safe NTAG213 limits are assumed:
            # user data pages 6-39, pages 40+ are lock / configuration pages.
            card.first_writable_page = 6
            card.last_writable_page = 39
            card.writable_range = "pages 6-39"
        elif card.sak == 0x08:
            card.type_name = "MIFARE Classic 1K"
            card.number_of_blocks = 64
            card.block_size = 16
            card.needs_authentication = True
            card.is_ultralight = False
            card.first_writable_page = 1         # block 0 = manufacturer, never written
            card.last_writable_page = 63
            card.writable_range = "blocks 1-63"
        elif card.sak == 0x18:
            card.type_name = "MIFARE Classic 4K"
            card.number_of_blocks = 256
            card.block_size = 16
            card.needs_authentication = True
            card.is_ultralight = False
            card.first_writable_page = 1
            card.last_writable_page = 255
            card.writable_range = "blocks 1-255"
        elif atqa == 0x0044:
            card.type_name = "MIFARE Classic 1K / Ultralight"
            card.number_of_blocks = 64
            card.block_size = 16
            card.needs_authentication = True
            card.is_ultralight = False
            card.first_writable_page = 1
            card.last_writable_page = 63
            card.writable_range = "blocks 1-63"
        else:
            card.type_name = "ISO14443A target"
            card.number_of_blocks = 64
            card.block_size = 16
            card.needs_authentication = True
            card.is_ultralight = False
            card.first_writable_page = 1
            card.last_writable_page = 63
            card.writable_range = "blocks 1-63"

    # ------------------------------------------------------------------ reading

    def read_block(self, card: CardInfo, block: int,
                   key_a: Optional[bytes] = None,
                   key_b: Optional[bytes] = None) -> Tuple[Optional[bytes], Optional[str]]:
        """Reads a single page / block."""
        if card.needs_authentication:
            error = self.authenticate(card, block, key_a, key_b)
            if error:
                return None, error

        resp = self._pn.exchange(card.target_number, bytes([CARD_MIFARE_READ, block]))
        if resp is None:
            return None, "No response from the reader."
        if len(resp) < 2:
            return None, "Empty response."
        if resp[1] != 0x00:
            return None, "Card returned error status 0x%02X" % resp[1]

        offset = 2
        length = len(resp) - offset

        if card.block_size == 16:
            # MIFARE Classic: ACK (0x0A) + 16 data bytes + 2 CRC bytes
            if length > 0 and resp[offset] == 0x0A:
                offset += 1
                length -= 1
            if length >= 18:
                length -= 2
        else:
            # Ultralight FastRead returns exactly 16 bytes (4 pages). Be tolerant
            # about a leading 4 bit ACK by anchoring on the last 16 bytes.
            if length > 16:
                offset = len(resp) - 16
            length = 16

        if length <= 0:
            return None, "No data returned."

        take = min(card.block_size, length)
        return bytes(resp[offset:offset + take]), None

    def read_all(self, card: CardInfo) -> Tuple[Dict[int, bytes], Optional[str]]:
        """Reads the whole card into a ``{page: data}`` map.

        For Ultralight / NTAG the READ (FastRead) command returns four pages at
        once, so an NTAG213 needs 12 commands instead of 45 single page reads.
        """
        pages: Dict[int, bytes] = {}

        if card.is_ultralight:
            for start in range(0, card.number_of_blocks, 4):
                resp = self._pn.exchange(card.target_number, bytes([CARD_MIFARE_READ, start]))
                if resp is None:
                    return pages, "No response from the reader."
                if len(resp) < 2:
                    return pages, "Empty response."
                if resp[1] != 0x00:
                    return pages, "Card returned error status 0x%02X" % resp[1]

                offset = 2
                length = len(resp) - offset
                if length > 16:
                    offset = len(resp) - 16      # tolerate a leading ACK
                length = len(resp) - offset

                for i in range(0, length - 3, 4):
                    page = start + i // 4
                    if page >= card.number_of_blocks:
                        break                   # the card wraps around to page 0
                    pages[page] = bytes(resp[offset + i:offset + i + 4])
            if not pages:
                return pages, "No data returned."
            return pages, None

        for i in range(card.number_of_blocks):
            data, error = self.read_block(card, i, None, None)
            if error:
                return pages, error
            pages[i] = data or b""
        return pages, None

    def read_bytes(self, card: CardInfo, start_page: int,
                   count: int) -> Tuple[Optional[bytes], Optional[str]]:
        """Reads ``count`` bytes starting at ``start_page``."""
        if not card.is_ultralight:
            return None, "Card is not a MIFARE Ultralight / NTAG."
        if count < 0 or count > 4096:
            return None, "Invalid byte count."

        pages = (count + 3) // 4
        result = bytearray(pages * 4)
        for i in range(pages):
            data, error = self.read_block(card, start_page + i, None, None)
            if error:
                return None, "Reading page %d failed: %s" % (start_page + i, error)
            result[i * 4:i * 4 + min(4, len(data or b""))] = data or b""
        return bytes(result[:count]), None

    # ------------------------------------------------------------------ authentication

    def authenticate(self, card: CardInfo, block: int,
                     key_a: Optional[bytes] = None,
                     key_b: Optional[bytes] = None) -> Optional[str]:
        """MIFARE Classic authentication (Key A first, then Key B)."""
        key = key_a if key_a and len(key_a) == 6 else b"\xff" * 6
        key_b = key_b if key_b and len(key_b) == 6 else key

        error = self._pn.authenticate(card.target_number, CARD_MIFARE_AUTH_A, block, key, card.uid)
        if error is None:
            return None
        error = self._pn.authenticate(card.target_number, CARD_MIFARE_AUTH_B, block, key_b, card.uid)
        if error is None:
            return None
        return "Authentication failed (wrong key or card locked)."

    # ------------------------------------------------------------------ writing

    def write_page(self, card: CardInfo, page: int, data: bytes,
                   password: Optional[bytes] = None) -> Tuple[bool, Optional[str]]:
        """Writes one 4 byte page of a MIFARE Ultralight / NTAG card.

        Protocol (single WRITE, command 0xA2)::

            host  -> card : A2 | page | d0 d1 d2 d3
            card -> host  : ACK (0x0A)
        """
        if not card.is_ultralight:
            return False, "Card is not a MIFARE Ultralight / NTAG."
        if data is None or len(data) != 4:
            return False, "Exactly 4 bytes of data are required."
        if page < 0 or page > 255:
            return False, "Page number out of range."
        if not card.is_writable(page):
            return False, ("Page %d is outside the writable area (%s)."
                           % (page, card.writable_range))

        # The card only needs the password when its access configuration says so.
        if card.password_protected:
            if password is None or len(password) != 4:
                return False, "This card is password protected - a 4 byte NTAG password is required."
            ok, error = self.authenticate_ultralight(card, password)
            if not ok:
                return False, error

        cmd = bytes([CARD_ULTRALIGHT_WRITE, page]) + bytes(data)
        resp = self._pn.exchange(card.target_number, cmd)
        if resp is None:
            return False, self._pn.last_error or "No response from the reader."
        if len(resp) < 2:
            return False, "Empty response."
        if resp[1] != 0x00:
            return False, "Reader reported error 0x%02X" % resp[1]

        # The PN532's ISO14443-3 layer consumes the 4 bit ACK/NAK of a WRITE,
        # so a successful write produces an EMPTY card response (body = 41 00).
        if len(resp) > 2:
            ack = resp[2]
            if ack == 0x0B:
                return False, ("Card refused the write (NAK). The page may be read-only "
                               "or password protected.")
            if ack != 0x0A:
                return False, "Unexpected card answer 0x%02X" % ack
        return True, None

    def write_pages(self, card: CardInfo, start_page: int, data: bytes,
                    password: Optional[bytes] = None) -> Tuple[bool, Optional[str]]:
        """Writes four consecutive pages (NTAG MULTI WRITE, command 0xA3).

        The firmware of this PCR532 rejects the MULTI WRITE command with a PN532
        error frame (0x7F). In that case the four pages are written one by one
        with the single page WRITE command, which every NTAG supports.
        """
        if data is None or len(data) != 16:
            return False, "Exactly 16 bytes of data are required."
        if start_page % 4 != 0:
            return False, "MULTI WRITE must start on a page that is a multiple of 4."
        if not card.is_writable(start_page) or not card.is_writable(start_page + 3):
            return False, ("Pages %d-%d are outside the writable area (%s)."
                           % (start_page, start_page + 3, card.writable_range))

        if card.password_protected:
            if password is None or len(password) != 4:
                return False, "This card is password protected - a 4 byte NTAG password is required."
            ok, error = self.authenticate_ultralight(card, password)
            if not ok:
                return False, error

        cmd = bytes([CARD_ULTRALIGHT_MULTI_WRITE, start_page]) + bytes(data)
        resp = self._pn.exchange(card.target_number, cmd)
        if resp is not None and len(resp) >= 2 and resp[1] == 0x00 and \
                (len(resp) <= 2 or resp[2] != 0x0B):
            return True, None

        if resp is None and self._pn.last_error and "0x7F" in self._pn.last_error:
            for i in range(4):
                ok, error = self.write_page(card, start_page + i, data[i * 4:i * 4 + 4], None)
                if not ok:
                    return False, ("MULTI WRITE is not supported by this reader (%s) and the "
                                   "fallback write of page %d failed: %s"
                                   % (self._pn.last_error, start_page + i, error))
            return True, None

        if resp is None:
            return False, self._pn.last_error or "No response from the reader."
        if len(resp) < 2:
            return False, "Empty response."
        if resp[1] != 0x00:
            return False, "Reader reported error 0x%02X" % resp[1]
        if len(resp) > 2 and resp[2] == 0x0B:
            return False, "Card refused the write (NAK)."
        return False, "The reader did not accept the MULTI WRITE command."

    def write_bytes(self, card: CardInfo, start_page: int, data: bytes,
                    password: Optional[bytes] = None) -> Tuple[bool, Optional[str]]:
        """Writes a block of bytes to consecutive pages (4 bytes each)."""
        if not card.is_ultralight:
            return False, "Card is not a MIFARE Ultralight / NTAG."
        if data is None:
            return False, "No data."
        if start_page < 0 or start_page > 255:
            return False, "Page number out of range."

        pages = (len(data) + 3) // 4
        for i in range(pages):
            page = start_page + i
            if not card.is_writable(page):
                return False, ("Page %d is outside the writable area (%s)."
                               % (page, card.writable_range))
            chunk = data[i * 4:i * 4 + 4]
            chunk = chunk + b"\x00" * (4 - len(chunk))
            ok, error = self.write_page(card, page, chunk, password if i == 0 else None)
            if not ok:
                return False, "Writing page %d failed: %s" % (page, error)
        return True, None

    def write_classic_block(self, card: CardInfo, block: int, data: bytes,
                            key_a: Optional[bytes] = None,
                            key_b: Optional[bytes] = None) -> Tuple[bool, Optional[str]]:
        """Writes one 16 byte block of a MIFARE Classic card.

        Protocol::

            host  -> card : A0 | block          -> card : ACK (0x0A)
            host  -> card : 16 data bytes       -> card : ACK (0x0A) + 0x90
        """
        if data is None or len(data) != 16:
            return False, "Exactly 16 bytes of data are required."
        if block < 0 or block > 255:
            return False, "Block number out of range."
        if not card.is_writable(block):
            return False, ("Block %d is outside the writable area (%s)."
                           % (block, card.writable_range))
        if card.needs_authentication:
            error = self.authenticate(card, block, key_a, key_b)
            if error:
                return False, error

        resp = self._pn.exchange(card.target_number, bytes([CARD_MIFARE_WRITE, block]))
        if resp is None:
            return False, self._pn.last_error or "No response from the reader."
        if len(resp) < 3:
            return False, "Empty response to WRITE request."
        if resp[1] != 0x00:
            return False, "Reader reported error 0x%02X" % resp[1]
        if resp[2] != 0x0A:
            return False, ("Card refused the WRITE request (answer 0x%02X)." % resp[2])

        resp2 = self._pn.exchange(card.target_number, bytes(data))
        if resp2 is not None and len(resp2) >= 4 and resp2[1] == 0x00 and resp2[2] == 0x0A \
                and resp2[3] == 0x90:
            return True, None

        combined = bytes([CARD_MIFARE_WRITE, block]) + bytes(data)
        resp3 = self._pn.exchange(card.target_number, combined)
        if resp3 is not None and len(resp3) >= 3 and resp3[1] == 0x00:
            if resp3[2] == 0x0A:
                return True, None
            if resp3[2] == 0x0B:
                return False, "Card refused the write (NAK)."

        return False, "Write was not acknowledged by the card."

    def authenticate_ultralight(self, card: CardInfo,
                                password: bytes) -> Tuple[bool, Optional[str]]:
        """NTAG21x password authentication.

        ``PWD_AUTH`` (0x24): 24 | version(0x01) | pwd(4)  -> ACK | pwd echo | 0x90
        ``AUTH``     (0x22): 22 | 00 | pwd(4)              -> ACK | 0x90
        """
        if password is None or len(password) != 4:
            return False, "NTAG password must be 4 bytes."

        resp = self._pn.exchange(card.target_number, bytes([CARD_ULTRALIGHT_PWD_AUTH, 0x01]) + bytes(password))
        if resp is None:
            if self._pn.last_error and "0x7F" in self._pn.last_error:
                return False, ("This reader's firmware does not support the NTAG PWD_AUTH command "
                               "(PN532 error frame 0x7F) - a password protected card cannot be "
                               "written with it.")
            return False, self._pn.last_error or "No response from the reader."
        if len(resp) < 3:
            return False, "Empty PWD_AUTH response."
        if resp[1] != 0x00:
            return False, "Reader reported error 0x%02X" % resp[1]
        if resp[2] != 0x0A:
            return False, "Card refused PWD_AUTH (wrong password or unsupported)."

        resp2 = self._pn.exchange(card.target_number, bytes([CARD_ULTRALIGHT_AUTH, 0x00]) + bytes(password))
        if resp2 is None:
            return False, self._pn.last_error or "No response from the reader."
        if len(resp2) < 3:
            return False, "Empty AUTH response."
        if resp2[1] != 0x00:
            return False, "Reader reported error 0x%02X" % resp2[1]
        if resp2[2] != 0x0A:
            return False, "Card refused AUTH (wrong password)."

        card.password_protected = True
        return True, None

    # ------------------------------------------------------------------ card layout

    @staticmethod
    def apply_capability_container(card: CardInfo, pages: Dict[int, bytes]) -> None:
        """Refines the writable range once the capability container has been read.

        The CC (page 3 for NTAG21x, page 4 for plain Ultralight) tells us where
        the user memory starts and how big it is.
        """
        if not card.is_ultralight:
            return

        # The access configuration can be evaluated even when the CC is broken.
        CardReader.apply_access_configuration(card, pages)

        cc = None
        cc_page = -1
        magic_ok = False

        # A valid CC starts with 0xE1. The high nibble is checked as well because
        # some tags have a damaged / one-time-programmable CC whose magic byte
        # can only ever gain bits (0xE1 -> 0xE5 etc.).
        if 3 in pages and len(pages[3]) == 4 and (pages[3][0] & 0xF0) == 0xE0:
            cc, cc_page, magic_ok = pages[3], 3, pages[3][0] == 0xE1
        elif 4 in pages and len(pages[4]) == 4 and (pages[4][0] & 0xF0) == 0xE0:
            cc, cc_page, magic_ok = pages[4], 4, pages[4][0] == 0xE1
        if cc is None:
            return

        card.capability_container = cc

        # byte 0 = 0xE1 (magic), byte 1 = version,
        # byte 2 = MLe (user memory size in 8 byte units),
        # byte 3 = MLc (access control size in 8 byte units)
        mle = cc[2]
        total_pages = (mle * 8) // 4

        if cc_page == 3:
            # NTAG21x: the CC sits on page 3, the user memory spans pages
            # 4..(3 + MLe*2), the lock/config pages follow after that. Pages 4
            # and 5 hold the manufacturer id and the access configuration, so
            # the writable data area starts at page 6.
            card.first_writable_page = 6
            card.last_writable_page = 3 + total_pages

            if mle == 0x12:
                card.number_of_blocks = 45        # NTAG213
            elif mle == 0x28:
                card.number_of_blocks = 90        # NTAG215
            elif mle == 0x39:
                card.number_of_blocks = 130       # NTAG216
            else:
                # Unknown MLe: the CC is damaged or the card is not an NTAG21x.
                card.capability_container_valid = False
                card.number_of_blocks = 45
                card.first_writable_page = 6
                card.last_writable_page = 39
        else:
            # plain MIFARE Ultralight: the CC sits on page 4, pages 0-4 are static.
            card.first_writable_page = 5
            card.last_writable_page = 3 + total_pages
            card.number_of_blocks = 4 + total_pages + 8     # + lock / OTP / reserved
            if mle == 0 or mle > 0x3F:
                card.capability_container_valid = False
                card.number_of_blocks = 48
                card.first_writable_page = 5
                card.last_writable_page = 39

        if not magic_ok:
            card.capability_container_valid = False
        card.writable_range = "pages %d-%d" % (card.first_writable_page, card.last_writable_page)

    @staticmethod
    def apply_access_configuration(card: CardInfo, pages: Dict[int, bytes]) -> None:
        """Reads the NTAG21x access configuration (page 5).

        Byte 3 of the access configuration::

            bit 7-6 CM   (modulation)      bit 2-1 PWD_AUTH
            bit 5   RFU                     bit 0   RFU

        PWD_AUTH: ``0b11`` = no password needed, ``0b10`` = from page 0x08,
        ``0b01`` = from page 0x10, ``0b00`` = for every memory page.
        """
        if not card.is_ultralight:
            return
        if 5 not in pages or len(pages[5]) != 4:
            return

        card.access_configuration = pages[5]
        pwd_auth = (pages[5][3] >> 1) & 0x03
        if pwd_auth == 0x03:
            card.password_protected = False
            card.password_required_from_page = 4
        elif pwd_auth == 0x02:
            card.password_protected = True
            card.password_required_from_page = 8
        elif pwd_auth == 0x01:
            card.password_protected = True
            card.password_required_from_page = 16
        else:
            card.password_protected = True
            card.password_required_from_page = 4


class BusinessCard:
    """A digital business card stored as an NDEF message on an Ultralight / NTAG card.

    The message contains up to four self describing records:

    * a URI record with the business / social link (the primary action)
    * a text record with the name
    * a URI record ``tel:`` with the phone number
    * a URI record ``mailto:`` with the e-mail address

    A phone therefore offers "Open link", "Call" and "Send mail" directly after
    the card is tapped, and shows the name as text.

    On the card the message is wrapped in the NFC Forum Type 2 TLV block::

        03 | length | <NDEF message> | FE

    and stored in the user memory starting at page 6 - the same place the
    official wakdev "NFC Tools" application and the NFC Forum specification use
    for NTAG21x cards.
    """

    #: Bytes used by the TLV block around the NDEF message.
    CONTAINER_OVERHEAD = 3

    #: Page on which the NDEF data starts on NTAG21x / Ultralight cards.
    START_PAGE = 6

    # NFC Forum URI prefix table (record type "U").
    URI_PREFIXES = [
        "", "http://www.", "https://www.", "http://", "https://",
        "tel:", "mailto:", "ftp://anonymous:anonymous@", "ftp://ftp.",
        "ftps://", "sftp://", "smb://", "nfs://", "ftp://", "dav://",
        "news:", "telnet://", "im:", "rtsp://", "urn:", "pop:", "sip:",
        "sips:", "tftp:", "btspp://", "btl2cap://", "btgoep://",
        "tcpobex://", "irdaobex://", "file://", "urn:epc:id:", "urn:epc:tag:",
        "urn:epc:pat:", "urn:epc:raw:", "urn:epc:", "urn:nfc:",
    ]

    TLV_NDEF_MESSAGE = 0x03
    TLV_TERMINATOR = 0xFE
    TLV_LOCK_CONTROL = 0x01

    def __init__(self, name: str = "", phone: str = "", email: str = "", link: str = "") -> None:
        self.name = name or ""
        self.phone = phone or ""
        self.email = email or ""
        self.link = link or ""

    # ------------------------------------------------------------------ encoding

    def encode_message(self) -> bytes:
        """The raw NDEF message (without the TLV wrapper)."""
        records: List[bytes] = []
        if self.link:
            records.append(self._uri_record(self.link))
        if self.name:
            records.append(self._text_record(self.name))
        if self.phone:
            records.append(self._uri_record("tel:" + self.phone))
        if self.email:
            records.append(self._uri_record("mailto:" + self.email))

        out = bytearray()
        for i, record in enumerate(records):
            flags = record[0]
            if i == 0:
                flags |= 0x80                          # MB - message begin
            if i == len(records) - 1:
                flags |= 0x40                          # ME - message end
            out.append(flags)
            out += record[1:]
        return bytes(out)

    def encode_card_data(self) -> bytes:
        """The bytes that are written to the card (TLV block)."""
        message = self.encode_message()
        out = bytearray()
        out.append(self.TLV_NDEF_MESSAGE)
        if len(message) <= 255:
            out.append(len(message))
        else:
            out.append(0xFF)
            out.append((len(message) >> 16) & 0xFF)
            out.append((len(message) >> 8) & 0xFF)
            out.append(len(message) & 0xFF)
        out += message
        out.append(self.TLV_TERMINATOR)
        return bytes(out)

    @property
    def used_bytes(self) -> int:
        return len(self.encode_card_data())

    def summary(self) -> str:
        parts = [p for p in (self.name, self.phone, self.email, self.link) if p]
        return "  |  ".join(parts)

    @staticmethod
    def _text_record(text: str) -> bytes:
        payload = bytearray()
        payload.append(0x02)                       # status: UTF-8, language code length 2
        payload += b"en"
        payload += text.encode("utf-8")
        return BusinessCard._build_record(0x01, "T", bytes(payload))

    @staticmethod
    def _uri_record(uri: str) -> bytes:
        prefix = 0
        rest = uri
        for i, candidate in enumerate(BusinessCard.URI_PREFIXES):
            if candidate and uri.lower().startswith(candidate.lower()):
                prefix = i
                rest = uri[len(candidate):]
                break
        payload = bytearray([prefix])
        payload += rest.encode("utf-8")
        return BusinessCard._build_record(0x01, "U", bytes(payload))

    @staticmethod
    def _build_record(tnf: int, record_type: str, payload: bytes) -> bytes:
        type_bytes = record_type.encode("utf-8")
        flags = tnf & 0x0F
        if len(payload) <= 255:
            flags |= 0x10                            # SR - short record
        out = bytearray([flags, len(type_bytes)])
        if len(payload) <= 255:
            out.append(len(payload))
        else:
            out += bytes([0, (len(payload) >> 8) & 0xFF, len(payload) & 0xFF])
        out.append(0)                                # ID length
        out += type_bytes
        out += payload
        return bytes(out)

    # ------------------------------------------------------------------ decoding

    @classmethod
    def decode(cls, card_data: bytes) -> Tuple[Optional["BusinessCard"], Optional[str]]:
        """Reads a business card back from the raw card data (page 6 onwards)."""
        if not card_data or len(card_data) < 4:
            return None, "The card does not contain any business card data."

        p = 0
        # skip an optional Lock Control TLV
        while p + 1 < len(card_data) and card_data[p] == cls.TLV_LOCK_CONTROL:
            p += 2 + card_data[p + 1]
            if p >= len(card_data):
                break

        if p >= len(card_data) or card_data[p] != cls.TLV_NDEF_MESSAGE:
            return None, "The card does not contain an NDEF message."
        p += 1

        if p >= len(card_data):
            return None, "Truncated NDEF length."
        if card_data[p] == 0xFF:
            if p + 3 > len(card_data):
                return None, "Truncated NDEF length."
            message_length = (card_data[p + 1] << 16) | (card_data[p + 2] << 8) | card_data[p + 3]
            p += 4
        else:
            message_length = card_data[p]
            p += 1

        if message_length <= 0 or p + message_length > len(card_data):
            return None, "The NDEF message on the card is truncated."

        message = card_data[p:p + message_length]
        card = cls()
        texts: List[str] = []

        r = 0
        while r + 3 <= len(message):
            flags = message[r]
            r += 1
            type_length = message[r]
            r += 1
            if flags & 0x10:
                if r >= len(message):
                    break
                payload_length = message[r]
                r += 1
            else:
                if r + 3 > len(message):
                    break
                payload_length = (message[r] << 16) | (message[r + 1] << 8) | message[r + 2]
                r += 3
            if r >= len(message):
                break
            id_length = message[r]
            r += 1
            if r + type_length + id_length + payload_length > len(message):
                break

            record_type = message[r:r + type_length].decode("utf-8", "replace")
            r += type_length
            r += id_length
            payload = message[r:r + payload_length]
            r += payload_length

            if record_type == "T" and payload:
                language_length = payload[0] & 0x3F
                start = 1 + language_length
                if start <= len(payload):
                    texts.append(payload[start:].decode("utf-8", "replace"))
            elif record_type == "U" and payload:
                prefix = payload[0]
                rest = payload[1:].decode("utf-8", "replace") if len(payload) > 1 else ""
                full = (cls.URI_PREFIXES[prefix] if prefix < len(cls.URI_PREFIXES) else "") + rest
                if full.lower().startswith("tel:"):
                    card.phone = full[4:]
                elif full.lower().startswith("mailto:"):
                    card.email = full[7:]
                else:
                    card.link = full

        if texts:
            card.name = texts[0]
        if len(texts) > 1 and not card.phone:
            card.phone = texts[1]
        return card, None
