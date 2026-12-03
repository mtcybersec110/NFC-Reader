"""Injects the Windows resources (version information, icon) into a compiled
executable using the Win32 resource API of Windows itself.

    python tools/inject_resources.py NFCReader.exe

The tool writes:
  RT_VERSION      the VS_VERSION_INFO block from windows/version_info.bin
  RT_ICON         one entry per icon size
  RT_GROUP_ICON   the icon directory

The C# compiler adds a version resource of its own, so every existing
RT_VERSION entry is replaced - otherwise Windows would keep showing the
(empty) one that came from the compiler.

No resource compiler is needed - Windows itself updates the PE file.
"""
import ctypes
import os
import struct
import sys
from ctypes import wintypes

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)

RT_ICON = 3
RT_GROUP_ICON = 14
RT_VERSION = 16

RESOURCE_ENUMERATE_ALL = 0xFFFF
LOAD_LIBRARY_AS_DATAFILE = 0x00000002

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
kernel32.BeginUpdateResourceW.argtypes = [wintypes.LPCWSTR, wintypes.BOOL]
kernel32.BeginUpdateResourceW.restype = wintypes.HANDLE
kernel32.UpdateResourceW.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                     wintypes.WORD, ctypes.c_void_p, wintypes.DWORD]
kernel32.UpdateResourceW.restype = wintypes.BOOL
kernel32.EndUpdateResourceW.argtypes = [wintypes.HANDLE, wintypes.BOOL]
kernel32.EndUpdateResourceW.restype = wintypes.BOOL
kernel32.LoadLibraryExW.argtypes = [wintypes.LPCWSTR, wintypes.HANDLE, wintypes.DWORD]
kernel32.LoadLibraryExW.restype = wintypes.HMODULE
kernel32.FreeLibrary.argtypes = [wintypes.HMODULE]
kernel32.FreeLibrary.restype = wintypes.BOOL
kernel32.EnumResourceNamesExW.argtypes = [wintypes.HMODULE, ctypes.c_void_p, ctypes.c_void_p,
                                           ctypes.c_void_p, wintypes.LPARAM, wintypes.DWORD]
kernel32.EnumResourceNamesExW.restype = wintypes.DWORD

ENUMRESNAMEEXPROC = ctypes.WINFUNCTYPE(
    wintypes.BOOL, wintypes.HMODULE, wintypes.LPCWSTR, wintypes.LPCWSTR,
    wintypes.WORD, wintypes.LPARAM)


def make_int_resource(value: int) -> ctypes.c_void_p:
    """MAKEINTRESOURCE(id)."""
    return ctypes.c_void_p(value & 0xFFFF)


def update(handle, type_id: int, name_id: int, language: int, data: bytes) -> None:
    buffer = ctypes.create_string_buffer(data, len(data))
    if not kernel32.UpdateResourceW(handle, make_int_resource(type_id),
                                    make_int_resource(name_id), language,
                                    ctypes.cast(buffer, ctypes.c_void_p), len(data)):
        raise ctypes.WinError(ctypes.get_last_error())


def version_languages(exe_path: str, name_id: int = 1):
    """Returns the languages of every RT_VERSION entry in the file."""
    languages = []

    module = kernel32.LoadLibraryExW(exe_path, None, LOAD_LIBRARY_AS_DATAFILE)
    if not module:
        return languages

    def callback(hmod, lptype, lpname, language, lparam):
        if language not in languages:
            languages.append(language)
        return True

    proc = ENUMRESNAMEEXPROC(callback)
    kernel32.EnumResourceNamesExW(module, make_int_resource(RT_VERSION),
                                   make_int_resource(name_id),
                                   ctypes.cast(proc, ctypes.c_void_p), 0,
                                   RESOURCE_ENUMERATE_ALL)
    kernel32.FreeLibrary(ctypes.c_void_p(module & 0xFFFFFFFFFFFFFFFF))

    # The C# compiler always adds a version resource with the neutral
    # language (0). It has to be overwritten as well, otherwise Windows
    # keeps showing the empty one that came from the compiler.
    for language in (0, 0x0409):
        if language not in languages:
            languages.append(language)
    return languages


def icon_entries(ico: bytes):
    """Splits an .ico file into (group_directory, [(id, png), ...])."""
    reserved, kind, count = struct.unpack_from("<HHH", ico, 0)
    if reserved != 0 or kind != 1:
        raise ValueError("not an icon file")
    entries = []
    for i in range(count):
        width, height, colors, reserved2, planes, bits, size, offset = \
            struct.unpack_from("<BBBBHHII", ico, 6 + i * 16)
        entries.append((width, height, colors, reserved2, planes, bits, size, offset))

    group = struct.pack("<HHH", 0, 1, count)
    images = []
    for index, (width, height, colors, reserved2, planes, bits, size, offset) in enumerate(entries):
        group += struct.pack("<BBBBHHIH", width, height, colors, reserved2,
                             planes, bits, size, index + 1)
        images.append((index + 1, ico[offset:offset + size]))
    return group, images


def inject(exe_path: str, version_path: str, ico_path: str) -> None:
    languages = version_languages(exe_path)
    print("existing RT_VERSION languages: %s"
          % (", ".join("0x%04X" % lang for lang in languages) or "none"))

    handle = kernel32.BeginUpdateResourceW(exe_path, False)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())

    try:
        with open(version_path, "rb") as handle_file:
            version = handle_file.read()

        # replace every existing entry and add an English (US) one
        for language in languages + [0x0409]:
            update(handle, RT_VERSION, 1, language, version)

        if ico_path and os.path.exists(ico_path):
            with open(ico_path, "rb") as handle_file:
                group, images = icon_entries(handle_file.read())
            for icon_id, data in images:
                update(handle, RT_ICON, icon_id, 0x0409, data)
            update(handle, RT_GROUP_ICON, 1, 0x0409, group)
    except Exception:
        kernel32.EndUpdateResourceW(handle, True)
        raise

    if not kernel32.EndUpdateResourceW(handle, False):
        raise ctypes.WinError(ctypes.get_last_error())


def main():
    args = sys.argv[1:]
    if not args:
        print("usage: inject_resources.py <exe> [version.bin] [icon.ico]")
        return 1
    exe = args[0]
    version = args[1] if len(args) > 1 else os.path.join(ROOT, "windows", "version_info.bin")
    ico = args[2] if len(args) > 2 else os.path.join(ROOT, "windows", "nfcreader.ico")
    inject(exe, version, ico)
    print("injected version info and icon into %s" % exe)
    return 0


if __name__ == "__main__":
    sys.exit(main())
