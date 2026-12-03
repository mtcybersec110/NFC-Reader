"""Decode a PN532 HSU trace (as printed by NFC Reader) into a card memory map.

Usage:  python decode_trace.py <trace-file>
"""
import re
import sys

HEXTOK = re.compile(r"\b(?:TX|RX):\s+((?:[0-9A-Fa-f]{2}\s*)+)$")


def hexbytes(text):
    """Extract 2-hex-digit tokens - byte counts may legitimately be odd."""
    toks = re.findall(r"[0-9A-Fa-f]{2}", text)
    return bytes(int(t, 16) for t in toks)


def parse(path):
    frames = []
    pending_tx = None
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            line = line.strip()
            m = HEXTOK.search(line)
            if not m:
                continue
            raw = hexbytes(m.group(1))
            if "TX:" in line:
                pending_tx = raw
            else:
                frames.append((pending_tx, raw))
                pending_tx = None
    return frames


def unframe(raw):
    """Return (tfi, payload) for a complete frame or a logged 'body'."""
    # Only a frame that really *starts* with the preamble is a frame. Searching
    # for the preamble anywhere in the buffer would misinterpret card data that
    # happens to contain the bytes 00 00 FF (e.g. the NTAG lock bytes).
    if raw[:3] == b"\x00\x00\xff":
        body = raw[3:]
        if len(body) < 2:
            return None, None
        length = body[0]
        payload = body[2:length + 1]        # TFI + payload(LEN-1)
        return (payload[0] if payload else None), payload[1:]

    # body form: TFI + payload + DCS + postamble
    if len(raw) < 3:
        return None, None
    tfi = raw[0]
    payload = raw[1:-2]
    dcs = raw[-2]
    calc = (0x100 - ((tfi + sum(payload)) & 0xFF)) & 0xFF
    if calc != dcs:
        for delta in (1, -1):
            end = len(raw) - 2 + delta
            if end <= 1 or end > len(raw):
                continue
            cand = raw[1:end]
            if (0x100 - ((tfi + sum(cand)) & 0xFF)) & 0xFF == dcs:
                payload = cand
                break
    return tfi, payload


def cmd_of(tx):
    """Extract the PN532 command bytes from a complete host frame."""
    if tx is None or len(tx) < 6 or tx[5] != 0xD4:
        return None
    length = tx[3]
    cmd = tx[6:6 + length - 1]
    return cmd if cmd else None


def main():
    path = sys.argv[1]
    frames = parse(path)

    pages = {}
    exchanges = []

    for tx, rx in frames:
        cmd = cmd_of(tx)
        if cmd is None:
            continue
        tfi, payload = unframe(rx)
        if tfi != 0xD5 or payload is None:
            continue

        rsp = payload[0] if payload else None
        if cmd[0] == 0x40 and rsp == 0x41:          # InDataExchange
            status = payload[1] if len(payload) > 1 else None
            data = payload[2:]
            exchanges.append((cmd, status, data))
            if len(cmd) >= 4 and cmd[2] == 0x30:    # READ / FastRead
                page = cmd[3]
                for k in range(0, len(data) - 3, 4):
                    pages.setdefault(page + k // 4, data[k:k + 4])

    print("=" * 70)
    print("IN-DATA-EXCHANGE SUMMARY  (%d exchanges)" % len(exchanges))
    print("=" * 70)
    for cmd, status, data in exchanges:
        print("  cmd %-16s status=%s  data=%s" % (
            " ".join("%02X" % b for b in cmd),
            "None" if status is None else "%02X" % status,
            " ".join("%02X" % b for b in data)))

    print()
    print("=" * 70)
    print("CARD MEMORY MAP (4 bytes per page)")
    print("=" * 70)
    if not pages:
        print("  (no pages decoded)")
        return

    # NTAG / Ultralight cards wrap around to page 0 after the last page, so a
    # FastRead near the end of the card returns the first pages again. Detect
    # that repetition and cut the trace back to the real page count.
    for cut in range(4, max(pages) + 1):
        if cut + 2 not in pages:
            continue
        if (pages.get(cut) == pages.get(0) and pages.get(cut + 1) == pages.get(1)
                and pages.get(cut + 2) == pages.get(2)):
            for p in [p for p in pages if p >= cut]:
                del pages[p]
            print("  (the card wraps around - the memory has %d pages)" % cut)
            break

    last = max(pages)
    for base in range(0, last + 1, 4):
        row = []
        for p in range(base, min(base + 4, last + 1)):
            row.append("%02d:%s" % (p, " ".join("%02X" % b for b in pages.get(p, b"????"))))
        print("  " + "  ".join(row))

    print()
    print("  total pages decoded : %d (0..%d)" % (len(pages), last))

    print()
    print("=" * 70)
    print("CARD IDENTIFICATION")
    print("=" * 70)
    cc = pages.get(3) or pages.get(4)
    if cc and (cc[0] & 0xF0) == 0xE0:
        size = cc[2]
        print("  CC (page 3)         : %s" % " ".join("%02X" % b for b in cc))
        print("  MLe / access size   : %d" % size)
        types = {
            0x10: "MIFARE Ultralight (32 pages)",
            0x12: "NTAG213 / MIFARE Ultralight (144 bytes user memory)",
            0x28: "NTAG215 (320 bytes user memory)",
            0x39: "NTAG216 (456 bytes user memory)",
        }
        if cc[0] == 0xE1 and size in types:
            print("  likely type         : %s" % types[size])
        else:
            print("  likely type         : UNKNOWN - the capability container is damaged")
            print("                        (magic 0x%02X instead of 0xE1, MLe 0x%02X)" % (cc[0], size))
    mf = pages.get(4)
    if mf:
        print("  manufacturer (p4)   : %s  (%s)" % (
            " ".join("%02X" % b for b in mf),
            "".join(chr(b) if 32 <= b < 127 else "." for b in mf)))

    print()
    print("  UID pages 0-2       : %s" % " ".join(
        "%02X" % b for p in (0, 1, 2) for b in pages.get(p, b"")))
    for p in range(max(0, last - 5), last + 1):
        if p in pages:
            print("  page %-2d              : %s" % (p, " ".join("%02X" % b for b in pages[p])))


if __name__ == "__main__":
    main()
