# NFC Reader

[![CI](https://github.com/mtcybersec110/NFC-Reader/actions/workflows/build.yml/badge.svg)](https://github.com/mtcybersec110/NFC-Reader/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Python](https://img.shields.io/badge/python-3.8%2B-blue.svg)](https://www.python.org/)
[![Windows](https://img.shields.io/badge/Windows-native%20build-0078D4.svg)](windows/)
[![Linux](https://img.shields.io/badge/Linux-cross--platform-0078D4.svg)](#cross-platform-build)
[![macOS](https://img.shields.io/badge/macOS-cross--platform-0078D4.svg)](#cross-platform-build)

A clean, **read and write** NFC / RFID app for the PN532 / PCR532 reader, plus a
**digital business card** writer.

The program talks to the reader over the USB CDC serial port using the PN532
**Host Serial Unit (HSU)** protocol, which was reverse engineered byte for byte
from the traffic of the legitimate `libnfc` driver and cross-checked against the
official wakdev "NFC Tools" application.

> **This is a replacement.** The original `NFC READER.exe` that came with the
> hardware is a **packed, encrypted loader** that is flagged by ~20 VirusTotal
> engines. It is analysed component by component in
> [`MALWARE_REPORT.md`](MALWARE_REPORT.md) — including the indicators of
> compromise and the removal of the flagged driver that shipped with it.
> **Do not run the original package.**

---

## Features

* **Read** the memory of MIFARE Ultralight / NTAG and MIFARE Classic cards.
* **Write** the user memory of those cards, with a write-back verification.
* **Digital business card** — write name, phone, e-mail and a link as a
  standard NDEF message that any phone understands.
* **Multi-platform** — one Python/Tkinter app for Windows, Linux and macOS,
  plus a native Windows build that needs no runtime at all.
* **No network access** — the program talks to a serial port and does nothing
  else. No telemetry, no update check, no downloads.
* **No installer, no service, no admin rights** — it is a single executable
  (or a single Python package).
* **Safety rails** — the UID, manufacturer and capability container pages are
  never writable, and every write must be confirmed explicitly.

---

## Contents

| Section | |
|---|---|
| [Quick start](#quick-start) | get it running in a minute |
| [Downloads](#downloads) | prebuilt executables |
| [Using the app](#using-the-app) | read, write, business card |
| [Command line](#command-line) | scripting and self-test |
| [Building from source](#building-from-source) | Windows, Linux, macOS |
| [The driver](#the-driver) | CH340 / CH341 clones |
| [Protocol](#the-protocol-reverse-engineered) | the complete PN532 HSU reference |
| [Safety](#safety) | what this app will never do |
| [Project layout](#project-layout) | every file and what it does |
| [Original package](#the-original-package) | malware analysis |

---

## Quick start

### Cross-platform build (Windows, Linux, macOS)

```bash
git clone https://github.com/mtcybersec110/NFCReader.git
cd NFCReader

# Windows
run.bat

# Linux / macOS
chmod +x run.sh run.command
./run.sh
```

The launcher installs the single dependency (`pyserial`) automatically if it is
missing. To do it by hand:

```bash
python3 -m pip install -r requirements.txt
python3 main.py
```

> **Tkinter** ships with the standard Python distribution on Windows and macOS.
> On Linux it may be a separate package:
> `sudo apt install python3-tk` (Debian/Ubuntu) or
> `sudo dnf install python3-tkinter` (Fedora).

Optionally install it as a proper package — this also creates an `nfc-reader`
command:

```bash
python3 -m pip install .
nfc-reader
```

### Native Windows build

No Visual Studio, MSBuild or .NET SDK is needed — only the `csc.exe` that
ships with Windows:

```cmd
cd NFCReader
build.cmd
```

This produces `NFCReader.exe` (graphical) and `SelfTest.exe` (console).

---

## Downloads

Prebuilt executables are attached to the
[GitHub releases](https://github.com/mtcybersec110/NFCReader/releases) of this
repository:

| File | Platform | Notes |
|---|---|---|
| `NFCReader.exe` | Windows 7/8/10/11 | graphical app, no runtime needed |
| `SelfTest.exe` | Windows 7/8/10/11 | console self-test and write harness |

Both are built from the sources in this repository with `build.cmd`. The
Windows build carries a proper version resource, an application manifest and an
application icon.

> The cross-platform build needs nothing but Python 3.8 or newer — it runs
> identically on Windows, Linux and macOS.

---

## Using the app

1. Pick the **Port** (`COM4` on Windows, `/dev/ttyUSB0` on Linux,
   `/dev/tty.usbmodem…` on macOS) and the **Baud** rate (`115200`).
2. Press **Connect**. The app wakes the PN532, reads its firmware version and
   configures the SAM.
3. Hold a card on the reader — the UID, the card type, the ATQA and the SAK
   appear.
4. Press **Read card** to dump the memory of the card.

The window has three tabs: **Read**, **Write** and **Business card**.

### The Write tab

To write a page:

1. Open the **Write** tab.
2. Enter the **page / block** number and the new **data** as hex
   (`00 00 00 00` = 4 bytes for an NTAG, 16 bytes for MIFARE Classic).
3. Press **Write** — or **Write 4 pages** for an NTAG, which needs 16 bytes
   and a page number that is a multiple of 4.
4. A confirmation box shows the *old* and the *new* content of the target; the
   write only happens after you confirm.

Every write is verified by reading the page back; the status line then shows
`Write to page 39 OK and verified (AA BB CC DD)`.

For NTAG cards whose memory is password protected, enter the 4-byte password
in the **Password** field. The app then performs the NTAG21x `PWD_AUTH` +
`AUTH` sequence before writing.

The app reads the **access configuration (page 5)** of the card and only runs
that sequence when the card actually requires a password — on a card without a
password the field is ignored (the reader below does not implement `PWD_AUTH`
at all, so asking for it would only produce an error).

The writable area shown in the tab is derived from the capability container
(CC) of the card. Pages outside that area are refused with a message — the app
never writes outside the user memory.

> **Note on the 4-page write:** this reader's PN532 firmware rejects the NTAG
> `MULTI WRITE` command with a PN532 error frame (`0x7F`). The app detects
> that automatically and falls back to four single-page writes, which every
> NTAG supports.
>
> **Note on password protected cards:** the same firmware also rejects the
> NTAG `PWD_AUTH` command (`0x24`) with the `0x7F` error frame. A card that
> requires a password therefore **cannot be written with this reader** — the
> app reports that clearly instead of failing silently.

### The Business card tab

The third tab turns the tag into a **digital business card**.

| Field | Notes |
|---|---|
| **Name** | shown as a text record when the card is tapped |
| **Phone** | international format (`+491701234567`) — the card offers *Call* |
| **E-mail** | the card offers *Send mail* |
| **Link** | your business page, profile or vCard link — the card offers *Open* |

Press **Write business card**, confirm, and the app writes the data as an NFC
Forum **NDEF message** into the user memory (page 6 and following), verifies it
by reading it back and clears the rest of the user memory so no old data is
left behind. **Read from card** fills the form with the data that is currently
on the card.

The message is written in the layout the NFC Forum and the official wakdev
"NFC Tools" application use for NTAG21x cards:

```
page 6:  03 | length | <NDEF message> | FE      (Type 2 TLV block)
```

The NDEF message itself holds up to four self-describing records:

```
91 01 10 00 55 04 "example.com/max"          URI record, prefix 04 = "https://"
11 01 11 00 54 02 65 6E "Max Mustermann"      text record, UTF-8, language "en"
11 01 0E 00 55 05 "+491701234567"             URI record, prefix 05 = "tel:"
51 01 10 00 55 06 "max@example.com"           URI record, prefix 06 = "mailto:"
```

Because the phone records are `tel:` and `mailto:` URIs, tapping the card
offers the three actions *Open link*, *Call* and *Send mail* directly — and
the name is shown as text.

**How much fits?** An NTAG213 has 136 bytes of writable user memory
(pages 6–39), so a typical card needs about 80–90 bytes:

```
Message: 86 bytes of 136 available  (50 bytes left)
```

The label under the buttons shows the exact size while you type and turns red
when the data no longer fits. With an **NTAG215** (312 bytes) or **NTAG216**
(504 bytes) there is much more room. The name alone cannot be 255 characters
on an NTAG213 — the whole message has to fit into 133 bytes.

> **Careful:** the business card lives in the same pages as the normal write
> function. A raw page write inside the business card area destroys the business
> card — the app warns you before such a write.

---

## Command line

Both builds share the same options:

| Command | Purpose |
|---|---|
| `python main.py --list-ports` | show the serial ports of this machine |
| `python main.py --selftest COM4 115200` | console self-test with a full memory dump |
| `python main.py --writetest COM4 115200 6 DEADBEEF` | write one page and verify it |
| `python main.py --card COM4 115200 "Max" "+491701234567" "max@example.com" "https://example.com/max"` | write a business card |
| `python main.py --readcard COM4 115200` | read the business card back |
| `python main.py --gui --log nfc.log` | start the GUI with a protocol log file |

The Windows console build uses the same verbs without the `--` prefix:

```
SelfTest.exe COM4 115200
SelfTest.exe write COM4 115200 8 11223344112233441122334411223344
SelfTest.exe card COM4 115200 "Max Mustermann" "+491701234567" "max@example.com" "https://example.com/max"
SelfTest.exe readcard COM4 115200
```

### Tests

```bash
python -m unittest discover -s tests -v
```

The tests cover the NDEF encoder / decoder (including a byte-for-byte
comparison with the verified C# output), the URI prefix table, UTF-8 handling
and the PN532 frame checksums. They do not need the hardware, and they run on
Windows, Linux and macOS.

---

## Building from source

### Cross-platform (Windows, Linux, macOS)

```bash
python3 -m pip install -r requirements.txt
python3 main.py
```

There is nothing to compile — the app is pure Python plus `pyserial`.

### Native Windows

```cmd
build.cmd
```

`build.cmd` uses the `csc.exe` that ships with Windows, so no Visual Studio,
no MSBuild and no .NET SDK are needed. It also adds the product metadata that
Windows expects:

| Part | Where it comes from |
|---|---|
| Application manifest (`asInvoker`, DPI aware, supported OS list) | `windows/app.manifest` |
| Version resource (product name, company, file version, copyright) | `tools/make_resources.py` |
| Application icon (7 sizes, 16 → 256 px) | `tools/make_resources.py` |

Both resource files are generated without a resource compiler (`rc.exe`) and
are written into the executable with the Windows resource API
(`tools/inject_resources.py`).

The build compiles into a temporary folder and copies the finished file into
place, because Windows refuses to rewrite the resources of a file that the
compiler has just written.

#### Code signing (optional)

`NFCReader.exe` and `SelfTest.exe` are **not** signed. A missing signature is
the single biggest reason why heuristic engines flag a freshly compiled
program. `tools/sign.ps1` signs both files with a certificate from the current
user's store:

```powershell
# free, self signed - VirusTotal will show "untrusted certificate"
New-SelfSignedCodeSigningCert -Subject "NFC Reader" `
    -CertStoreLocation Cert:\CurrentUser\My -Type CodeSigningCert

powershell -ExecutionPolicy Bypass -File .\tools\sign.ps1

# or with a real certificate from a public CA (that is what removes the
# "unsigned / untrusted" warning on VirusTotal)
certutil -user -importpfx MyCompany.pfx
powershell -ExecutionPolicy Bypass -File .\tools\sign.ps1 -Subject "My Company"
```

`build.cmd` signs the executables automatically when `NFCReader.pfx` is in the
project folder.

---

## The driver

Most PCR532 / PN532 clones are CDC ACM devices and need **no** driver at all —
the driver is part of Windows, Linux and macOS, and the reader simply appears
as `USB Serial Device (COM4)`.

If a CH340 / CH341 based clone shows up without a working driver, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install_drivers.ps1
```

The script detects the hardware and only offers the installer that actually
matches it (`drivers/CH341SER.EXE` for CH340/CH341 clones — the official WCH
driver, signed by the manufacturer).

> The libusb-win32 CDC installer (`Cdc_com.exe`) that came with the original
> package has been **removed** from this project. It is not needed (the reader
> uses the CDC ACM driver built into Windows), it would replace the working
> `usbser` driver and break the COM port, and it is flagged by 6/70 VirusTotal
> engines — all of them generic heuristics such as `Riskware/DrvSky` and
> `Artemis!<md5>`. The full analysis is in [`MALWARE_REPORT.md`](MALWARE_REPORT.md),
> section 5.

---

## The protocol (reverse engineered)

PN532 in Host Serial Unit mode, 8N1, no flow control, 115200 baud.

### Frame format

```
Host  -> PN532 : 00 00 FF | LEN | LCS | D4 | CMD... | DCS | 00
PN532 -> Host  : 00 00 FF | LEN | LCS | D5 | RSP... | DCS | 00
ACK              : 00 00 FF 00 FF 00
NACK             : 00 00 FF FF FF 00 00
```

* `LEN` counts the TFI **plus** the payload, i.e. `LEN = payload length + 1`.
* `LCS = 0x100 - LEN`.
* `DCS = 0x100 - (TFI + sum of payload bytes)` — the TFI **is** included in the sum.
* The trailing `0x00` is the postamble.
* The response code is always **command code + 1**.

### Commands used

| Code | Command | Response code |
|---|---|---|
| `0x02` | GetFirmwareVersion | `0x03` |
| `0x14` | SAMConfiguration (normal mode) | `0x15` |
| `0x22` | InAuthenticate (MIFARE Classic) | `0x23` |
| `0x40` | InDataExchange (read a block) | `0x41` |
| `0x4A` | InListPassiveTarget | `0x4B` |

### Card commands (inside InDataExchange)

| Code | Command | Used for |
|---|---|---|
| `0x30` | READ / FastRead | MIFARE Classic READ, Ultralight FastRead (4 pages) |
| `0xA0` | WRITE | MIFARE Classic (16 byte block) |
| `0xA2` | WRITE | Ultralight / NTAG (1 page, 4 bytes) |
| `0xA3` | MULTI WRITE | Ultralight / NTAG (4 pages, 16 bytes) — rejected by this reader |
| `0x60` / `0x61` | AUTH Key A / Key B | MIFARE Classic |
| `0x24` | PWD_AUTH | NTAG21x password authentication |
| `0x22` | AUTH | NTAG21x password authentication |
| `0x28` | PROTOCOL_SELECT | NTAG21x |

### Wake-up

The PN532 comes up in Low Vbat mode and ignores everything until the HSU
wake-up sequence is sent:

```
55 55 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

This was the single reason earlier probes saw no reply at all — without it the
reader answers **nothing** (not even a NACK).

### Response layouts

`InListPassiveTarget` (0x4B):

```
4B | NbTargets | Tg | ATQA(2) | SAK | UIDlen | UID(n) | ...
```

`InDataExchange` (0x41):

```
41 | status | card response ...
```

* MIFARE Classic READ returns `ACK(0x0A) + 16 data bytes + 2 CRC bytes`.
* MIFARE Ultralight / NTAG READ (`0x30`, FastRead) returns 16 raw bytes
  (4 pages) with no ACK and no CRC.

### Write transactions

Ultralight / NTAG single page write:

```
host  -> card : A2 | page | d0 d1 d2 d3
card -> host  : ACK (4 bit, consumed by the PN532)
```

The PN532's ISO14443-3 layer swallows the 4 bit ACK, so a **successful** write
is reported as an **empty** card response (`41 00`) — there is no `0x0A` byte
in the answer. A `0x0B` (NAK) means the card refused the write, e.g. because
the page is locked or a password is required.

MIFARE Classic block write (two exchanges, the PN532 keeps the card state
between them):

```
host  -> card : A0 | block          -> card : ACK (0x0A)
host  -> card : 16 data bytes       -> card : ACK (0x0A) + 0x90
```

NTAG21x password authentication before a write:

```
host  -> card : 24 | 01 | pwd(4)    -> card : ACK | pwd echo | 0x90
host  -> card : 22 | 00 | pwd(4)    -> card : ACK | 0x90
```

### PN532 error frame

```
00 00 FF 01 FF 7F 81 00
```

The reader answers with the error frame `0x7F` when it does not support the
requested command. This reader returns it for the NTAG `MULTI WRITE` (`0xA3`)
and for the NTAG `PWD_AUTH` (`0x24`) — which is why the app falls back to
four single page writes and why password protected cards cannot be written
with this reader.

### NTAG21x access configuration (page 5)

Byte 3 of page 5 tells the app whether a password is needed:

| Bits 2-1 | Meaning |
|---|---|
| `0b11` | no password required |
| `0b10` | password required from page `0x08` |
| `0b01` | password required from page `0x10` |
| `0b00` | password required for every memory page |

The app evaluates this automatically and only runs the authentication sequence
when the card really needs it.

### Reference captures

Two raw wire traces of this reader are included as protocol ground truth:

| File | Source |
|---|---|
| `reference/libnfc_pn532_trace.txt` | debug log of the legitimate `libnfc` driver |
| `reference/card_trace_example.txt` | trace of this app talking to an NTAG213 |
| `reference/decode_trace.py` | turns a trace into a memory map |

> The card UID in the captures was redacted (the random serial number of the
> card is replaced by zeroes) so that no hardware identifier of the original
> test card is published.

---

## Safety

Do **not** run `NFC READER.exe` from the original package. It is a packed,
encrypted native loader that is flagged by ~20 VirusTotal engines and whose
payload cannot be statically unpacked. See [`MALWARE_REPORT.md`](MALWARE_REPORT.md)
for the full component-by-component breakdown, the indicators of compromise and
the remediation steps.

### Write safety in this app

* The write must be **confirmed** in a dialog that shows the old and the new
  content of the target page.
* The target page is checked against the writable area that is derived from the
  card's capability container. Pages outside it are refused **before any write
  command is sent**.
* Ultralight pages 0-5 (UID, BCC, CC, manufacturer, access configuration) and
  MIFARE Classic block 0 (manufacturer / UID) are **never** writable.
* Every write is read back and compared, and the result is shown in the status
  line and in the protocol log.
* Writing to a card is **permanent**. There is no undo. Read the card first if
  you want to know what is on it.

### No network access

The program contains no networking code at all — no sockets, no HTTP client,
no update check. It talks to the reader over a serial port. A `netstat` while
the app is running shows no connection owned by it.

---

## Project layout

```
NFCReader/
├── main.py                     Entry point of the cross-platform build
├── nfcreader/
│   ├── __init__.py
│   ├── protocol.py             PN532 HSU driver (pyserial only)
│   ├── cards.py                Card model, read/write logic, NDEF business card
│   ├── cli.py                  Command line interface
│   └── gui.py                  Tkinter user interface (Read / Write / Business card)
├── tests/
│   └── test_business_card.py   Encoder / decoder / protocol tests
├── windows/                    Native Windows build (C#)
│   ├── Pn532.cs                PN532 HSU driver + card model
│   ├── MainForm.cs             WinForms user interface
│   ├── BusinessCard.cs         NDEF encoder + decoder
│   ├── Program.cs              Entry point / command line handling
│   ├── SelfTest.cs             Console self-test + write-test + business-card harness
│   ├── SelfTestEntry.cs        Entry point for SelfTest.exe
│   ├── app.manifest            Application manifest (asInvoker, DPI, OS list)
│   └── nfcreader.ico           Application icon (generated)
├── tools/
│   ├── make_resources.py       Generates version_info.bin + nfcreader.ico
│   ├── inject_resources.py     Writes them into the compiled exe
│   └── sign.ps1                Optional code signing
├── build.cmd                   One-click build of the native Windows version
├── run.bat / run.sh / run.command   Launcher for the cross-platform version
├── requirements.txt            pyserial
├── pyproject.toml              Optional pip package
├── install_drivers.ps1         USB driver helper (Windows)
├── drivers/
│   └── CH341SER.EXE            official WCH CH340/CH341 driver (DigiCert signed,
│                               only needed for CH340/CH341 clones)
├── reference/
│   ├── libnfc_pn532_trace.txt   captured libnfc wire trace (protocol ground truth)
│   ├── card_trace_example.txt   captured trace of this reader + card
│   └── decode_trace.py          trace -> memory map decoder
└── MALWARE_REPORT.md           Analysis of the original trojanized package
```

Settings are stored in `%APPDATA%\NFCReader\settings.ini` (Windows) or
`~/.config/nfc-reader/settings.json` (Linux / macOS).

---

## The original package

The hardware came with a Windows archive (`NFCREADER.rar`) containing an MSI,
a packed loader called `NFC READER.exe`, a libusb CDC driver installer and a
number of shortcuts that point at a raw IP address in the Alibaba Cloud.

[`MALWARE_REPORT.md`](MALWARE_REPORT.md) contains the complete analysis:

* what each component does and which parts are malicious,
* the indicators of compromise (network, host artefacts),
* why the bundled `Cdc_com.exe` driver installer was removed,
* and what was done to clean the machine.

**Do not run the original package.**

---

## License

MIT — see [LICENSE](LICENSE).

The `drivers/CH341SER.EXE` file is **not** covered by this license. It is the
official driver from WCH (QinHeng Electronics) and is redistributed unmodified;
see its own license terms.
