"""Generates the Windows resources for the native build:

  * windows/version_info.bin   the raw VS_VERSION_INFO block (RT_VERSION)
  * windows/nfcreader.ico      the application icon (RT_ICON + RT_GROUP_ICON)

Nothing here needs a resource compiler (rc.exe) or an image library - the
files are written directly.

    python tools/make_resources.py
"""
import math
import os
import struct
import sys
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)

FILE_VERSION = (1, 0, 0, 0)
PRODUCT_VERSION = (1, 0, 0, 0)
TRANSLATION = (0x0409, 0x04B0)     # en-US, Unicode


# ---------------------------------------------------------------- version info

def align4(data: bytes) -> bytes:
    while len(data) % 4:
        data += b"\0"
    return data


def align_up(offset: int) -> int:
    """Rounds an offset up to the next DWORD boundary."""
    return (offset + 3) & ~3


def utf16(text: str) -> bytes:
    return text.encode("utf-16-le")


def vblock(key: str, value: bytes, value_type: int, children: bytes = b"") -> bytes:
    """Builds one version-information block.

    The layout is the one that Windows itself uses (see VS_VERSIONINFO in
    winver.h)::

        WORD  wLength        size of the whole block in bytes
        WORD  wValueLength   size of the value - in BYTES for binary values
                             and in WORDS (characters) for text values
        WORD  wType          0 = binary, 1 = text
        WCHAR szKey[]        null terminated, padded to a DWORD boundary
        BYTE  Value[]
        BYTE  Children[]    each child is DWORD aligned

    ``value`` must already contain the null terminator for text values.
    """
    key_raw = utf16(key) + b"\0\0"
    # the value starts on the next DWORD boundary after the key
    value_start = align_up(6 + len(key_raw))
    key_area = key_raw + b"\0" * (value_start - 6 - len(key_raw))

    stored = value
    value_length = len(value) // 2 if value_type == 1 else len(value)

    child_start = value_start + align_up(len(stored))
    total = child_start + len(children)

    return (struct.pack("<HHH", total, value_length, value_type)
            + key_area
            + stored
            + b"\0" * (child_start - value_start - len(stored))
            + children)


def build_version_info(original_filename: str = "NFCReader.exe") -> bytes:
    """Returns the VS_VERSION_INFO structure."""
    strings = {
        "CompanyName": "NFC Reader",
        "FileDescription": "NFC Reader - read and write NFC/RFID cards with a PN532 / PCR532",
        "FileVersion": "%d.%d.%d.%d" % FILE_VERSION,
        "InternalName": original_filename.replace(".exe", ""),
        "LegalCopyright": "MIT License",
        "OriginalFilename": original_filename,
        "ProductName": "NFC Reader",
        "ProductVersion": "%d.%d.%d.%d" % PRODUCT_VERSION,
        "Comments": "Reads and writes MIFARE Ultralight / NTAG and MIFARE Classic "
                    "cards over the PN532 HSU protocol.",
    }

    fixed = struct.pack(
        "<IIIIIIIIIIIII",
        0xFEEF04BD,          # dwSignature
        0x00010000,          # dwStrucVersion
        (FILE_VERSION[0] << 16) | FILE_VERSION[1],      # dwFileVersionMS
        (FILE_VERSION[2] << 16) | FILE_VERSION[3],      # dwFileVersionLS
        (PRODUCT_VERSION[0] << 16) | PRODUCT_VERSION[1],  # dwProductVersionMS
        (PRODUCT_VERSION[2] << 16) | PRODUCT_VERSION[3],  # dwProductVersionLS
        0x0000003F,          # dwFileFlagsMask
        0x00000000,          # dwFileFlags
        0x00040004,          # dwFileOS = VOS_NT_WINDOWS32
        0x00000001,          # dwFileType = VFT_APP
        0x00000000,          # dwFileSubtype
        0x00000000,          # dwFileDateMS
        0x00000000,          # dwFileDateLS
    )

    # --- StringFileInfo / StringTable / String
    text = b""
    for key, value in strings.items():
        text += vblock(key, utf16(value) + b"\0\0", 1)

    table = vblock("%04X%04X" % TRANSLATION, b"", 1, text)
    string_file_info = vblock("StringFileInfo", b"", 1, table)

    # --- VarFileInfo / Var
    # the Translation value holds the language id and the code page
    var = vblock("Translation", struct.pack("<HH", TRANSLATION[0], TRANSLATION[1]), 0)
    var_file_info = vblock("VarFileInfo", b"", 1, var)

    return vblock("VS_VERSION_INFO", fixed, 0, string_file_info + var_file_info)


def verify_version_info(blob: bytes) -> None:
    """Walks the structure exactly like Windows does and prints it.

    It is used to prove that the generated block is valid before it is
    written into the executable.
    """

    def walk(start, end, depth):
        pos = start
        while pos + 6 <= end:
            length, value_length, vtype = struct.unpack_from("<HHH", blob, pos)
            if length < 6 or pos + length > end:
                print("%sSTOP at 0x%X (wLength=%d)" % ("  " * depth, pos, length))
                return
            key = ""
            index = pos + 6
            while index + 1 < len(blob):
                if blob[index:index + 2] == b"\0\0":
                    break
                key += blob[index:index + 2].decode("utf-16-le")
                index += 2
            key_raw_len = (index - (pos + 6)) + 2
            value_start = align_up(pos + 6 + key_raw_len)
            stored_len = value_length * 2 if vtype == 1 else value_length
            stored = blob[value_start:value_start + stored_len]
            child_start = align_up(value_start + stored_len)
            text = ""
            if vtype == 1 and stored_len:
                text = repr(stored.decode("utf-16-le", "replace"))
            print("%s%-20s at 0x%04X wLength=%-6d wValueLength=%-4d wType=%d %s"
                  % ("  " * depth, key, pos, length, value_length, vtype, text))
            if child_start < pos + length:
                walk(child_start, pos + length, depth + 1)
            pos += length

    print("--- parsed VS_VERSION_INFO ---")
    walk(0, len(blob), 0)
    print("--- end ---")


# ----------------------------------------------------------------------- icon

def _blend(dst, src):
    """Simple source-over alpha blending on an RGBA tuple."""
    sa = src[3] / 255.0
    if sa <= 0:
        return dst
    return tuple(int(round(src[i] * sa + dst[i] * (1 - sa))) for i in range(3)) + (255,)


def draw_icon(size: int):
    """Draws the NFC reader icon and returns RGBA rows (top to bottom)."""
    ss = 4                                   # supersampling factor
    n = size * ss
    bg_top = (22, 58, 92)
    bg_bottom = (12, 32, 52)
    wave = (255, 255, 255)
    dot = (94, 200, 255)

    # geometry in supersampled coordinates
    radius = n * 0.22                       # corner radius of the tile
    cx, cy = n * 0.30, n * 0.68             # origin of the waves
    radii = [n * 0.26, n * 0.44, n * 0.62]
    thickness = max(2.0, n * 0.075)
    dot_r = n * 0.075

    pixels = []
    for y in range(n):
        row = []
        for x in range(n):
            # rounded rectangle mask
            dx = max(radius - x, 0, x - (n - radius))
            dy = max(radius - y, 0, y - (n - radius))
            inside = (dx * dx + dy * dy) <= radius * radius

            t = y / float(n - 1)
            base = tuple(int(round(bg_top[i] + (bg_bottom[i] - bg_top[i]) * t)) for i in range(3))
            colour = base + (255,) if inside else (0, 0, 0, 0)

            if inside:
                d = math.hypot(x - cx, y - cy)
                for r in radii:
                    if abs(d - r) <= thickness / 2:
                        colour = wave + (255,)
                        break
                if math.hypot(x - cx, y - cy) <= dot_r:
                    colour = dot + (255,)
            row.append(colour)
        pixels.append(row)

    # downsample (box filter) for anti aliasing
    out = []
    for y in range(size):
        row = []
        for x in range(size):
            r = g = b = a = 0
            for sy in range(ss):
                for sx in range(ss):
                    px = pixels[y * ss + sy][x * ss + sx]
                    r += px[0] * px[3]
                    g += px[1] * px[3]
                    b += px[2] * px[3]
                    a += px[3]
            if a:
                row.append((r // a, g // a, b // a, a // (ss * ss)))
            else:
                row.append((0, 0, 0, 0))
        out.append(row)
    return out


def png_bytes(pixels) -> bytes:
    """Encodes RGBA rows as a PNG."""
    height = len(pixels)
    width = len(pixels[0])
    raw = b"".join(b"\0" + b"".join(struct.pack("BBBB", *px) for px in row) for row in pixels)

    def chunk(tag, payload):
        return (struct.pack(">I", len(payload)) + tag + payload
                + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF))

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9))
            + chunk(b"IEND", b""))


def build_ico(sizes=(16, 24, 32, 48, 64, 128, 256)):
    """Returns (ico_bytes, [(icon_id, png_bytes), ...])."""
    images = []
    for size in sizes:
        images.append(png_bytes(draw_icon(size)))

    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = []
    for size, data in zip(sizes, images):
        dim = 0 if size >= 256 else size
        entries.append(struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    ico = header + b"".join(entries) + b"".join(images)

    # RT_GROUP_ICON - the same entries but with a resource id instead of an offset
    group = struct.pack("<HHH", 0, 1, len(images))
    for index, (size, data) in enumerate(zip(sizes, images)):
        dim = 0 if size >= 256 else size
        group += struct.pack("<BBBBHHIH", dim, dim, 0, 0, 1, 32, len(data), index + 1)
    return ico, group, images


# ------------------------------------------------------------------------ main

def main():
    version_bin = os.path.join(ROOT, "windows", "version_info.bin")
    ico_path = os.path.join(ROOT, "windows", "nfcreader.ico")

    blob = build_version_info("NFCReader.exe")
    verify_version_info(blob)
    with open(version_bin, "wb") as handle:
        handle.write(blob)
    print("wrote %s (%d bytes)" % (version_bin, len(blob)))

    ico, group, images = build_ico()
    with open(ico_path, "wb") as handle:
        handle.write(ico)
    print("wrote %s (%d bytes, %d images)" % (ico_path, len(ico), len(images)))


if __name__ == "__main__":
    main()
