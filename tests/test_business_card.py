"""Self contained tests for the NFC Reader.

Run them with::

    python -m unittest discover -s tests -v

They do not need the reader - only the encoder / decoder is tested.
"""

from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from nfcreader.cards import BusinessCard, to_hex  # noqa: E402
from nfcreader.protocol import Pn532  # noqa: E402


class TestBusinessCard(unittest.TestCase):
    def test_full_card_matches_the_reference_bytes(self):
        """The bytes must be identical to the verified C# implementation."""
        card = BusinessCard("Max Mustermann", "+491701234567",
                            "max@example.com", "https://example.com/max")
        self.assertEqual(card.used_bytes, 86)
        self.assertEqual(
            to_hex(card.encode_card_data()),
            "03 53 "
            "91 01 10 00 55 04 65 78 61 6D 70 6C 65 2E 63 6F 6D 2F 6D 61 78 "
            "11 01 11 00 54 02 65 6E 4D 61 78 20 4D 75 73 74 65 72 6D 61 6E 6E "
            "11 01 0E 00 55 05 2B 34 39 31 37 30 31 32 33 34 35 36 37 "
            "51 01 10 00 55 06 6D 61 78 40 65 78 61 6D 70 6C 65 2E 63 6F 6D "
            "FE")

    def test_round_trip(self):
        card = BusinessCard("Max Mustermann", "+491701234567",
                            "max@example.com", "https://example.com/max")
        decoded, error = BusinessCard.decode(card.encode_card_data())
        self.assertIsNone(error)
        self.assertEqual(decoded.name, card.name)
        self.assertEqual(decoded.phone, card.phone)
        self.assertEqual(decoded.email, card.email)
        self.assertEqual(decoded.link, card.link)

    def test_empty_fields_are_skipped(self):
        card = BusinessCard("", "+491701234567", "", "")
        decoded, error = BusinessCard.decode(card.encode_card_data())
        self.assertIsNone(error)
        self.assertEqual(decoded.name, "")
        self.assertEqual(decoded.phone, "+491701234567")
        self.assertEqual(decoded.email, "")
        self.assertEqual(decoded.link, "")

    def test_utf8_is_used_for_the_text_record(self):
        card = BusinessCard("Müller & Söhne", "", "", "")
        decoded, error = BusinessCard.decode(card.encode_card_data())
        self.assertIsNone(error)
        self.assertEqual(decoded.name, "Müller & Söhne")

    def test_uri_prefix_table(self):
        # record layout: flags | type length | payload length | id length | type | payload
        for uri, prefix in (("http://www.example.com", 1),
                            ("https://www.example.com", 2),
                            ("http://example.com", 3),
                            ("https://example.com", 4),
                            ("tel:+491701234567", 5),
                            ("mailto:a@b.com", 6)):
            record = BusinessCard._uri_record(uri)
            self.assertEqual(record[4], ord("U"))
            self.assertEqual(record[5], prefix, uri)

    def test_only_the_first_and_last_record_carry_the_flags(self):
        card = BusinessCard("Name", "+491701234567", "a@b.com", "https://x.example")
        message = card.encode_message()
        # MB on the first record, ME on the last, nothing in between
        self.assertTrue(message[0] & 0x80)
        self.assertFalse(message[0] & 0x40)
        self.assertFalse(message[-1] & 0x80)
        self.assertTrue(message[-1] & 0x40)

    def test_decode_of_an_empty_card(self):
        decoded, error = BusinessCard.decode(b"\x00" * 136)
        self.assertIsNone(decoded)
        self.assertIn("NDEF", error)

    def test_decode_of_a_truncated_message(self):
        decoded, error = BusinessCard.decode(b"\x03\x40\x91\x01")
        self.assertIsNone(decoded)
        self.assertIn("truncated", error.lower())


class TestProtocol(unittest.TestCase):
    def test_command_framing(self):
        # GetFirmwareVersion: 00 00 FF 02 FE D4 02 2A 00
        frame = Pn532.build_command(bytes([0x02]))
        self.assertEqual(to_hex(frame), "00 00 FF 02 FE D4 02 2A 00")

    def test_command_checksums(self):
        # length + length checksum must be 0, data checksum must cover the TFI
        frame = Pn532.build_command(bytes([0x4A, 0x01, 0x00]))
        length = frame[3]
        lcs = frame[4]
        self.assertEqual((length + lcs) & 0xFF, 0)
        payload = frame[5:-2]
        self.assertEqual((sum(payload) + frame[-2]) & 0xFF, 0)
        self.assertEqual(frame[-1], 0x00)


if __name__ == "__main__":
    unittest.main(verbosity=2)
