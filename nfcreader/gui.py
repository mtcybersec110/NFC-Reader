"""Cross platform graphical user interface (Tkinter).

Works on Windows, Linux and macOS with the standard Tkinter that ships with
Python.  The interface has the same three tabs as the original Windows
application:

* **Read**      - shows the card and its memory map
* **Write**     - writes a page / block of your own data
* **Business card** - stores name, phone, e-mail and link as an NDEF message

All serial traffic happens in a background thread so the window never freezes.
"""

from __future__ import annotations

import os
import queue
import sys
import threading
import time
from typing import Dict, List, Optional

import tkinter as tk
from tkinter import filedialog, messagebox, ttk

from .cards import BusinessCard, CardInfo, CardReader, to_hex
from .protocol import Pn532, list_serial_ports

APP_NAME = "NFC Reader"
DEFAULT_BAUD = 115200

#: Colours of the memory map.
CLR_PAGE = "#FFFFFF"
CLR_SYS = "#DCE6F1"      # system pages (UID / CC / lock)
CLR_DATA = "#FFF3C4"    # user memory
CLR_ZERO = "#F4F4F4"    # empty user memory


def settings_path() -> str:
    """Where the settings are stored (per user, not per installation)."""
    if sys.platform.startswith("win"):
        base = os.environ.get("APPDATA") or os.path.expanduser("~")
        folder = os.path.join(base, "NFCReader")
    else:
        base = os.environ.get("XDG_CONFIG_HOME") or os.path.join(os.path.expanduser("~"), ".config")
        folder = os.path.join(base, "nfc-reader")
    return os.path.join(folder, "settings.json")


def load_settings() -> Dict[str, str]:
    try:
        import json

        with open(settings_path(), "r", encoding="utf-8") as handle:
            data = json.load(handle)
        return {str(k): str(v) for k, v in data.items()}
    except Exception:
        return {}


def save_settings(values: Dict[str, str]) -> None:
    try:
        import json

        path = settings_path()
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(values, handle, indent=2)
    except Exception:
        pass


class App(tk.Tk):
    """The main window."""

    def __init__(self, args: List[str]) -> None:
        super().__init__()

        self.title(APP_NAME)
        self.geometry("820x640")
        self.minsize(760, 560)

        settings = load_settings()
        self.log_file = None
        for i, arg in enumerate(args):
            if arg == "--log" and i + 1 < len(args):
                self.log_file = args[i + 1]

        # --- state ---------------------------------------------------------
        self.pn: Optional[Pn532] = None
        self.reader: Optional[CardReader] = None
        self.card: Optional[CardInfo] = None
        self.pages: Dict[int, bytes] = {}
        self.connected = False
        self._stop = threading.Event()
        self._queue: "queue.Queue" = queue.Queue()
        self._write_request: Optional[Dict[str, object]] = None
        self._read_request = False
        self._card_read_request = False
        self._card_write_request: Optional[BusinessCard] = None
        self._log_lines = 0

        # --- widgets -------------------------------------------------------
        self._build_top_bar()
        self._build_tabs()
        self._build_log()

        self.protocol("WM_DELETE_WINDOW", self.on_close)
        self.after(100, self._pump)

        port = settings.get("port", "")
        ports = list_serial_ports()
        if port and port not in ports:
            ports.insert(0, port)
        self.cmb_port["values"] = ports
        if ports:
            self.var_port.set(ports[0])
        self.var_baud.set(settings.get("baud", str(DEFAULT_BAUD)))

        self.after(300, self._auto_connect)

    # ------------------------------------------------------------------ layout

    def _build_top_bar(self) -> None:
        bar = ttk.Frame(self, padding=(8, 8, 8, 4))
        bar.pack(fill="x")

        ttk.Label(bar, text="Port:").pack(side="left")
        self.var_port = tk.StringVar()
        self.cmb_port = ttk.Combobox(bar, textvariable=self.var_port, width=18)
        self.cmb_port.pack(side="left", padx=(4, 2))
        ttk.Button(bar, text="Refresh", width=9,
                   command=self._refresh_ports).pack(side="left", padx=(0, 10))

        ttk.Label(bar, text="Baud:").pack(side="left")
        self.var_baud = tk.StringVar(value=str(DEFAULT_BAUD))
        self.cmb_baud = ttk.Combobox(bar, textvariable=self.var_baud, width=8,
                                    values=("9600", "19200", "38400", "57600", "115200"))
        self.cmb_baud.pack(side="left", padx=(4, 10))

        self.btn_connect = ttk.Button(bar, text="Connect", width=11, command=self.toggle_connect)
        self.btn_connect.pack(side="left")

        self.lbl_status = ttk.Label(bar, text="Not connected", anchor="w")
        self.lbl_status.pack(side="left", padx=(12, 0))

    def _build_tabs(self) -> None:
        self.nb = ttk.Notebook(self)
        self.nb.pack(fill="both", expand=True, padx=8, pady=(0, 6))

        self.tab_read = ttk.Frame(self.nb, padding=8)
        self.tab_write = ttk.Frame(self.nb, padding=8)
        self.tab_card = ttk.Frame(self.nb, padding=8)

        self.nb.add(self.tab_read, text="Read")
        self.nb.add(self.tab_write, text="Write")
        self.nb.add(self.tab_card, text="Business card")

        self._build_read_tab()
        self._build_write_tab()
        self._build_card_tab()

    def _build_read_tab(self) -> None:
        top = ttk.Frame(self.tab_read)
        top.pack(fill="x")

        self.lbl_card = ttk.Label(top, text="No card detected.", font=("TkDefaultFont", 10, "bold"))
        self.lbl_card.pack(side="left")

        ttk.Button(top, text="Read card", command=self.request_read).pack(side="right")

        self.lbl_cardinfo = ttk.Label(self.tab_read, text="", foreground="#444444")
        self.lbl_cardinfo.pack(fill="x", pady=(4, 8))

        frame = ttk.LabelFrame(self.tab_read, text="Memory map", padding=4)
        frame.pack(fill="both", expand=True)

        self.txt_map = tk.Text(frame, wrap="none", font=("Consolas", 9))
        scroll = ttk.Scrollbar(frame, orient="vertical", command=self.txt_map.yview)
        self.txt_map.configure(yscrollcommand=scroll.set)
        scroll.pack(side="right", fill="y")
        self.txt_map.pack(fill="both", expand=True)
        self.txt_map.tag_configure("sys", background=CLR_SYS)
        self.txt_map.tag_configure("data", background=CLR_DATA)
        self.txt_map.tag_configure("zero", background=CLR_ZERO)

    def _build_write_tab(self) -> None:
        top = ttk.Frame(self.tab_write)
        top.pack(fill="x")

        self.lbl_writeinfo = ttk.Label(top, text="No card detected.", font=("TkDefaultFont", 10, "bold"))
        self.lbl_writeinfo.pack(side="left")
        ttk.Button(top, text="Read card", command=self.request_read).pack(side="right")

        row = ttk.Frame(self.tab_write)
        row.pack(fill="x", pady=(10, 4))

        ttk.Label(row, text="Page / block:").pack(side="left")
        self.var_page = tk.StringVar(value="6")
        self.spin_page = ttk.Spinbox(row, from_=0, to=255, width=7, textvariable=self.var_page)
        self.spin_page.pack(side="left", padx=(4, 16))

        ttk.Label(row, text="Data (hex):").pack(side="left")
        self.var_data = tk.StringVar(value="")
        self.ent_data = ttk.Entry(row, textvariable=self.var_data, width=40)
        self.ent_data.pack(side="left", padx=(4, 16))

        ttk.Label(row, text="Password (hex):").pack(side="left")
        self.var_pwd = tk.StringVar(value="")
        self.ent_pwd = ttk.Entry(row, textvariable=self.var_pwd, width=14)
        self.ent_pwd.pack(side="left", padx=(4, 0))

        row2 = ttk.Frame(self.tab_write)
        row2.pack(fill="x", pady=(4, 0))

        self.btn_write = ttk.Button(row2, text="Write", command=self.request_write)
        self.btn_write.pack(side="left")
        ttk.Button(row2, text="Write 4 pages", command=lambda: self.request_write(four=True)).pack(
            side="left", padx=6)
        ttk.Button(row2, text="Clear page", command=self.request_clear).pack(side="left")

        self.lbl_write = ttk.Label(self.tab_write, text="", foreground="#444444", wraplength=760,
                                   justify="left")
        self.lbl_write.pack(fill="x", pady=(14, 0))

        warning = ttk.Label(
            self.tab_write,
            text="Writing is permanent. Pages 0-5 of an Ultralight / NTAG card "
                 "(UID, manufacturer, access configuration) and block 0 of a MIFARE "
                 "Classic card are never written by this application.",
            foreground="#8a6d3b", wraplength=760, justify="left")
        warning.pack(fill="x", pady=(18, 0))

    def _build_card_tab(self) -> None:
        ttk.Label(self.tab_card,
                  text="Store your contact details on the card as an NDEF message.",
                  foreground="#2f4f4f").pack(fill="x", pady=(0, 8))

        grid = ttk.Frame(self.tab_card)
        grid.pack(fill="x")

        self.var_name = tk.StringVar()
        self.var_phone = tk.StringVar()
        self.var_email = tk.StringVar()
        self.var_link = tk.StringVar()

        fields = (
            ("Name:", self.var_name, "shown as text when the card is tapped"),
            ("Phone:", self.var_phone, "international format, e.g. +491701234567"),
            ("E-mail:", self.var_email, "the card offers 'Send mail'"),
            ("Link:", self.var_link, "https://your-page.example  (the card offers 'Open')"),
        )
        for row, (caption, variable, hint) in enumerate(fields):
            ttk.Label(grid, text=caption, width=9).grid(row=row, column=0, sticky="w", pady=3)
            entry = ttk.Entry(grid, textvariable=variable, width=52)
            entry.grid(row=row, column=1, sticky="we", pady=3)
            entry.bind("<KeyRelease>", lambda _event: self.update_card_info())
            ttk.Label(grid, text=hint, foreground="#808080").grid(row=row, column=2, sticky="w", padx=8)

        grid.columnconfigure(1, weight=1)

        buttons = ttk.Frame(self.tab_card)
        buttons.pack(fill="x", pady=(14, 0))
        ttk.Button(buttons, text="Write business card", command=self.request_card_write).pack(side="left")
        ttk.Button(buttons, text="Read from card", command=self.request_card_read).pack(side="left", padx=6)
        ttk.Button(buttons, text="Clear form", command=self.clear_card_form).pack(side="left")

        self.lbl_cardinfo2 = ttk.Label(self.tab_card, text="", foreground="#444444")
        self.lbl_cardinfo2.pack(fill="x", pady=(12, 0))

        self.lbl_cardstatus = ttk.Label(self.tab_card, text="", foreground="#2f4f4f", wraplength=760,
                                        justify="left")
        self.lbl_cardstatus.pack(fill="x", pady=(4, 0))

        ttk.Label(
            self.tab_card,
            text="The card keeps the data as an NFC Forum NDEF message in page 6 and following.\n"
                 "A phone that taps the card shows the name and offers to call, to write a\n"
                 "mail and to open the link. Pages 0-5 (UID, manufacturer, access config)\n"
                 "are never touched.",
            foreground="#808080", justify="left").pack(fill="x", pady=(18, 0))

    def _build_log(self) -> None:
        frame = ttk.LabelFrame(self, text="Log", padding=4)
        frame.pack(fill="x", padx=8, pady=(0, 8))

        self.txt_log = tk.Text(frame, height=7, font=("Consolas", 8))
        scroll = ttk.Scrollbar(frame, orient="vertical", command=self.txt_log.yview)
        self.txt_log.configure(yscrollcommand=scroll.set)
        scroll.pack(side="right", fill="y")
        self.txt_log.pack(fill="both", expand=True)

    # ------------------------------------------------------------------ logging

    def log(self, text: str) -> None:
        self._queue.put(("log", text))

    def _write_log(self, text: str) -> None:
        self.txt_log.insert("end", text + "\n")
        self._log_lines += 1
        if self._log_lines > 2000:
            self.txt_log.delete("1.0", "200.0")
            self._log_lines -= 199
        self.txt_log.see("end")
        if self.log_file:
            try:
                with open(self.log_file, "a", encoding="utf-8") as handle:
                    handle.write(text + "\n")
            except Exception:
                pass

    # ------------------------------------------------------------------ serial

    def _refresh_ports(self) -> None:
        ports = list_serial_ports()
        current = self.var_port.get()
        self.cmb_port["values"] = ports
        if ports and current not in ports:
            self.var_port.set(ports[0])
        self.log("serial ports: %s" % (", ".join(ports) if ports else "(none)"))

    def toggle_connect(self) -> None:
        if self.connected:
            self.disconnect()
        else:
            self.connect()

    def connect(self, quiet: bool = False) -> None:
        port = self.var_port.get().strip()
        if not port:
            if not quiet:
                messagebox.showwarning(APP_NAME, "Please choose a serial port.")
            return
        try:
            baud = int(self.var_baud.get().strip() or DEFAULT_BAUD)
        except ValueError:
            baud = DEFAULT_BAUD

        self.log("connecting to %s @ %d baud ..." % (port, baud))
        try:
            pn = Pn532(log=lambda s: self._queue.put(("log", s)))
            pn.open(port, baud)
        except Exception as exc:
            self.log("OPEN FAILED: %s" % exc)
            if not quiet:
                messagebox.showerror(APP_NAME, "Could not open %s:\n%s" % (port, exc))
            return

        self.pn = pn
        self.reader = CardReader(pn)
        self.connected = True
        self.btn_connect.configure(text="Disconnect")
        self.lbl_status.configure(text="Connected to %s" % port)
        save_settings({"port": port, "baud": str(baud)})

        threading.Thread(target=self._worker, name="nfc-worker", daemon=True).start()

    def _auto_connect(self) -> None:
        """Connect automatically when the configured port exists."""
        if self.connected:
            return
        port = self.var_port.get().strip()
        if port and port in list_serial_ports():
            self.connect(quiet=True)

    def disconnect(self) -> None:
        self._stop.set()
        if self.pn:
            self.pn.close()
        self.pn = None
        self.reader = None
        self.connected = False
        self.btn_connect.configure(text="Connect")
        self.lbl_status.configure(text="Not connected")
        self.log("disconnected")

    def on_close(self) -> None:
        self.disconnect()
        self.destroy()

    # ------------------------------------------------------------------ worker

    def _worker(self) -> None:
        """Background thread: polls for cards and executes the pending requests."""
        pn = self.pn
        reader = self.reader
        if pn is None or reader is None:
            return

        try:
            self._queue.put(("log", "-- wakeup --"))
            pn.wakeup()
            firmware = pn.get_firmware_version()
            self._queue.put(("log", "  firmware: %s" % (firmware or "NO RESPONSE")))
            pn.configure_sam()
        except Exception as exc:
            self._queue.put(("log", "initialisation failed: %s" % exc))

        last_card: Optional[CardInfo] = None
        while not self._stop.is_set():
            card = None
            try:
                card = reader.poll()
            except Exception:
                card = None

            if card is not None:
                if last_card is None or bytes(card.uid) != bytes(last_card.uid):
                    self._queue.put(("card", card))
                    last_card = card
            else:
                last_card = None

            if self._read_request:
                self._read_request = False
                if card is not None:
                    self._do_read(card)

            if self._card_read_request:
                self._card_read_request = False
                if card is not None:
                    self._do_card_read(card)

            if self._card_write_request is not None:
                business_card = self._card_write_request
                self._card_write_request = None
                self._do_card_write(card, business_card)

            if self._write_request is not None:
                request = self._write_request
                self._write_request = None
                self._do_write(card, request)

            time.sleep(0.25)

    # ------------------------------------------------------------------ actions

    def request_read(self) -> None:
        self._read_request = True

    def request_write(self, four: bool = False) -> None:
        if self.card is None:
            messagebox.showwarning(APP_NAME, "No card detected.")
            return

        raw = self.var_data.get().strip().replace(" ", "").replace(":", "")
        try:
            data = bytes.fromhex(raw)
        except ValueError:
            messagebox.showerror(APP_NAME, "The data is not valid hex.")
            return

        expected = 16 if four else 4
        if len(data) != expected:
            messagebox.showerror(APP_NAME,
                                 "Please enter exactly %d bytes (%d hex digits)."
                                 % (expected, expected * 2))
            return

        password = None
        pwd_raw = self.var_pwd.get().strip().replace(" ", "").replace(":", "")
        if pwd_raw:
            try:
                password = bytes.fromhex(pwd_raw)
            except ValueError:
                messagebox.showerror(APP_NAME, "The password is not valid hex.")
                return
            if len(password) != 4:
                messagebox.showerror(APP_NAME, "The password must be exactly 4 bytes.")
                return

        try:
            page = int(self.var_page.get().strip())
        except ValueError:
            messagebox.showerror(APP_NAME, "The page number is not a number.")
            return

        if not self.card.is_writable(page):
            messagebox.showerror(
                APP_NAME,
                "Page %d is outside the writable area (%s).\nNothing was written."
                % (page, self.card.writable_range))
            return

        old = self.pages.get(page)
        warning = ""
        if self.card.has_business_card(self.pages) and page >= BusinessCard.START_PAGE:
            warning = ("\n\nWARNING: this page is inside the business card data - the write "
                       "will destroy the business card on the card.")

        answer = messagebox.askyesno(
            "Confirm write",
            "Write to %s %d of card %s?\n\n"
            "Current : %s\n"
            "New     : %s%s\n\n"
            "This modifies the card permanently."
            % (self.card.unit, page, to_hex(self.card.uid),
               to_hex(old) if old else "(not read)",
               to_hex(data), warning),
            icon="warning")
        if not answer:
            return

        self._write_request = {"page": page, "data": data, "password": password, "four": four}

    def request_clear(self) -> None:
        self.var_data.set("00000000")

    def request_card_write(self) -> None:
        if self.card is None:
            messagebox.showwarning(APP_NAME, "No card detected.")
            return
        if not self.card.is_ultralight:
            messagebox.showwarning(APP_NAME,
                                   "The business card needs a MIFARE Ultralight / NTAG card.")
            return

        business_card = self.current_business_card()
        if not (business_card.name or business_card.phone
                or business_card.email or business_card.link):
            messagebox.showwarning(APP_NAME, "Please fill in at least one field.")
            return

        data = business_card.encode_card_data()
        capacity = self.card.capacity_bytes()
        if capacity and len(data) > capacity:
            messagebox.showerror(
                APP_NAME,
                "The business card needs %d bytes but the card only has %d bytes of user "
                "memory.\n\nShorten one of the fields." % (len(data), capacity))
            return

        answer = messagebox.askyesno(
            "Confirm write",
            "Write the business card to %s?\n\n%s\n\n%d bytes are written to page %d and "
            "following." % (to_hex(self.card.uid), business_card.summary(), len(data),
                            BusinessCard.START_PAGE),
            icon="question")
        if not answer:
            return

        self._card_write_request = business_card

    def request_card_read(self) -> None:
        self._card_read_request = True

    def clear_card_form(self) -> None:
        self.var_name.set("")
        self.var_phone.set("")
        self.var_email.set("")
        self.var_link.set("")
        self.update_card_info()

    def current_business_card(self) -> BusinessCard:
        return BusinessCard(self.var_name.get().strip(), self.var_phone.get().strip(),
                            self.var_email.get().strip(), self.var_link.get().strip())

    def update_card_info(self) -> None:
        used = self.current_business_card().used_bytes
        capacity = self.card.capacity_bytes() if self.card else 0

        if self.card is None:
            self.lbl_cardinfo2.configure(text="No card detected - the values are only stored "
                                               "when a card is present.", foreground="#808080")
            return
        if not self.card.is_ultralight:
            self.lbl_cardinfo2.configure(text="The business card needs a MIFARE Ultralight / "
                                               "NTAG card.", foreground="#b22222")
            return

        text = "Message: %d bytes" % used
        if capacity:
            text += " of %d available  (%d bytes left)" % (capacity, capacity - used)
        if capacity and used > capacity:
            text += "\nTOO BIG - shorten the text."
            self.lbl_cardinfo2.configure(text=text, foreground="#b22222")
        else:
            self.lbl_cardinfo2.configure(text=text, foreground="#444444")

    # ------------------------------------------------------------------ worker results

    def _do_read(self, card: CardInfo) -> None:
        assert self.reader is not None
        pages, error = self.reader.read_all(card)
        if error:
            self._queue.put(("status", "Read error: %s" % error))
        CardReader.apply_capability_container(card, pages)
        self._queue.put(("read", (card, pages)))

    def _do_write(self, card: Optional[CardInfo], request: Dict[str, object]) -> None:
        assert self.reader is not None
        if card is None:
            self._queue.put(("writestatus", "Write failed: no card on the reader."))
            return

        page = int(request["page"])
        data = bytes(request["data"])          # type: ignore[arg-type]
        password = request["password"]
        four = bool(request["four"])

        if card.is_ultralight:
            if four:
                ok, error = self.reader.write_pages(card, page, data, password)
            else:
                ok, error = self.reader.write_page(card, page, data, password)
        else:
            ok, error = self.reader.write_classic_block(card, page, data)

        if not ok:
            self._queue.put(("writestatus", "Write failed: %s" % error))
            return

        after, read_error = self.reader.read_block(card, page)
        same = after is not None and bytes(after) == data[:len(after)]
        if same:
            self._queue.put(("writestatus", "Write to page %d OK and verified (%s)."
                             % (page, to_hex(data))))
        else:
            self._queue.put(("writestatus", "Written to page %d but verification failed (%s)."
                             % (page, read_error or "content differs")))

    def _do_card_read(self, card: CardInfo) -> None:
        assert self.reader is not None
        capacity = card.capacity_bytes()
        if capacity <= 0:
            self._queue.put(("cardstatus", "The business card needs a MIFARE Ultralight / NTAG card."))
            return

        data, error = self.reader.read_bytes(card, BusinessCard.START_PAGE, capacity)
        if data is None:
            self._queue.put(("cardstatus", "Read failed: %s" % error))
            return

        decoded, error = BusinessCard.decode(data)
        if decoded is None:
            self._queue.put(("cardstatus", error or "The card does not contain an NDEF message."))
            return

        self._queue.put(("carddata", decoded))

    def _do_card_write(self, card: Optional[CardInfo], business_card: BusinessCard) -> None:
        assert self.reader is not None
        if card is None:
            self._queue.put(("cardstatus", "Write failed: no card on the reader."))
            return
        if not card.is_ultralight:
            self._queue.put(("cardstatus", "The business card needs a MIFARE Ultralight / NTAG card."))
            return

        data = business_card.encode_card_data()
        capacity = card.capacity_bytes()
        write_data = data + b"\x00" * max(0, capacity - len(data))

        ok, error = self.reader.write_bytes(card, BusinessCard.START_PAGE, write_data)
        if not ok:
            self._queue.put(("cardstatus", "Write failed: %s" % error))
            return

        check, read_error = self.reader.read_bytes(card, BusinessCard.START_PAGE, len(data))
        if check is None:
            self._queue.put(("cardstatus", "Written, but the card could not be read back (%s)."
                             % read_error))
            return
        if check != data:
            self._queue.put(("cardstatus", "Write verification failed."))
            return

        decoded, _ = BusinessCard.decode(check)
        if decoded is None or (decoded.name != business_card.name
                               or decoded.phone != business_card.phone
                               or decoded.email != business_card.email
                               or decoded.link != business_card.link):
            self._queue.put(("cardstatus", "Written and verified, but the data could not be "
                                           "decoded again."))
            return

        self._queue.put(("cardstatus", "Business card written and verified (%d bytes)."
                         % len(data)))

    # ------------------------------------------------------------------ UI updates

    def _pump(self) -> None:
        """Moves the results of the worker thread into the widgets."""
        try:
            while True:
                kind, payload = self._queue.get_nowait()
                if kind == "log":
                    self._write_log(str(payload))
                elif kind == "card":
                    self._on_card(payload)
                elif kind == "read":
                    card, pages = payload
                    self._on_card(card)
                    self._show_map(pages)
                elif kind == "status":
                    self.lbl_status.configure(text=str(payload))
                elif kind == "writestatus":
                    self.lbl_write.configure(text=str(payload))
                elif kind == "cardstatus":
                    self.lbl_cardstatus.configure(text=str(payload))
                elif kind == "carddata":
                    decoded = payload
                    self.var_name.set(decoded.name)
                    self.var_phone.set(decoded.phone)
                    self.var_email.set(decoded.email)
                    self.var_link.set(decoded.link)
                    self.update_card_info()
                    self.lbl_cardstatus.configure(text="Business card read from the card.")
        except queue.Empty:
            pass
        self.after(100, self._pump)

    def _on_card(self, card: CardInfo) -> None:
        self.card = card
        self.lbl_card.configure(text="Card detected: %s" % to_hex(card.uid))
        info = "%s | %d bytes per %s" % (card.type_name, card.block_size, card.unit)
        if card.capability_container is not None:
            info += " | CC %s" % to_hex(card.capability_container)
            if not card.capability_container_valid:
                info += " (DAMAGED - using the safe NTAG213 limits)"
        info += " | writable %s" % card.writable_range
        if card.access_configuration is not None:
            info += " | password %s" % ("required" if card.password_protected else "not required")
        self.lbl_cardinfo.configure(text=info)
        self.lbl_writeinfo.configure(text="Card detected: %s (writable %s)"
                                     % (to_hex(card.uid), card.writable_range))
        self.update_card_info()

    def _show_map(self, pages: Dict[int, bytes]) -> None:
        self.pages = pages
        self.txt_map.delete("1.0", "end")

        first = 0
        last = max(pages) if pages else 0
        per_line = 8
        for start in range(first, last + 1, per_line):
            line = ""
            tags = []
            for index in range(start, min(start + per_line, last + 1)):
                data = pages.get(index)
                if data is None:
                    line += "%02d: -- -- -- --   " % index
                    continue
                if index <= 5 or index > 39:
                    tag = "sys"
                elif all(b == 0 for b in data):
                    tag = "zero"
                else:
                    tag = "data"
                line += "%02d: %s   " % (index, to_hex(data))
                tags.append(tag)
            self.txt_map.insert("end", line.rstrip() + "\n")

        self._queue.put(("status", "Card detected: %s" % to_hex(self.card.uid) if self.card else ""))


def run_gui(args: Optional[List[str]] = None) -> int:
    """Starts the graphical application."""
    app = App(list(args or []))
    app.mainloop()
    return 0
