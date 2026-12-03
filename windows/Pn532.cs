using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace NfcReader
{
    public class Pn532Exception : Exception
    {
        public Pn532Exception(string message) : base(message) { }
    }

    /// <summary>
    /// Minimal, dependency-free driver for NXP PN532 chips in Host Serial Unit (HSU) mode.
    ///
    /// Wire format (verified byte-for-byte against a real PN532 behind a USB CDC bridge):
    ///
    ///   Host  -> PN532 : 00 00 FF | LEN | LCS | D4 | CMD... | DCS | 00
    ///   PN532 -> Host  : 00 00 FF | LEN | LCS | D5 | RSP... | DCS | 00
    ///   ACK              : 00 00 FF 00 FF 00
    ///   NACK             : 00 00 FF FF FF 00 00
    ///
    /// LEN counts the TFI plus the payload (i.e. LEN = payload length + 1).
    /// LCS = 0x100 - LEN.
    /// DCS = 0x100 - (TFI + sum of payload bytes), computed over TFI *and* payload.
    /// The trailing 0x00 is the postamble.
    ///
    /// The PN532 response code is always (command code + 1):
    ///   0x02 GetFirmwareVersion -> 0x03
    ///   0x14 SAMConfiguration   -> 0x15
    ///   0x22 InAuthenticate     -> 0x23
    ///   0x40 InDataExchange     -> 0x41
    ///   0x4A InListPassiveTarget-> 0x4B
    /// </summary>
    public class Pn532
    {
        public const byte TfiHostToPn532 = 0xD4;
        public const byte TfiPn532ToHost = 0xD5;

        // PN532 command codes
        public const byte CmdGetFirmwareVersion = 0x02;
        public const byte CmdSamConfiguration = 0x14;
        public const byte CmdInAuthenticate = 0x22;
        public const byte CmdInDataExchange = 0x40;
        public const byte CmdInListPassiveTarget = 0x4A;

        // Card (ISO14443A) command bytes
        public const byte CmdMifareRead = 0x30;
        public const byte CmdMifareWrite = 0xA0;         // MIFARE Classic WRITE
        public const byte CmdUltralightWrite = 0xA2;    // Ultralight / NTAG WRITE (1 page)
        public const byte CmdUltralightMultiWrite = 0xA3; // Ultralight / NTAG MULTI WRITE (4 pages)
        public const byte CmdUltralightPwdAuth = 0x24;  // NTAG PWD_AUTH
        public const byte CmdUltralightAuth = 0x22;     // NTAG AUTH
        public const byte CmdUltralightProtSel = 0x28;  // NTAG PROTOCOL_SELECT

        // MIFARE authentication command bytes
        public const byte CmdMifareAuthA = 0x60;
        public const byte CmdMifareAuthB = 0x61;

        // PN532 response codes (command + 1)
        public const byte RspGetFirmwareVersion = 0x03;
        public const byte RspSamConfiguration = 0x15;
        public const byte RspInAuthenticate = 0x23;
        public const byte RspInDataExchange = 0x41;
        public const byte RspInListPassiveTarget = 0x4B;

        private SerialPort _port;
        private readonly object _sync = new object();

        public event Action<string> LogLine;

        public bool IsOpen { get { return _port != null && _port.IsOpen; } }
        public string PortName { get { return _port == null ? null : _port.PortName; } }
        public string Firmware { get; private set; }

        /// <summary>Description of the last protocol level error (error frame / timeout).</summary>
        public string LastError { get; private set; }

        public void Open(string portName, int baudRate)
        {
            Close();
            _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One);
            _port.ReadTimeout = 100;
            _port.WriteTimeout = 1000;
            _port.Handshake = Handshake.None;
            _port.DtrEnable = true;
            _port.RtsEnable = true;
            _port.Open();
            Write("opened " + portName + " @ " + baudRate + " baud, 8N1");
        }

        public void Close()
        {
            if (_port != null)
            {
                try { if (_port.IsOpen) _port.Close(); } catch { }
                try { _port.Dispose(); } catch { }
                _port = null;
            }
        }

        public void Dispose() { Close(); }

        // ------------------------------------------------------------------ low level

        private void Write(string text)
        {
            if (LogLine != null) LogLine(text);
        }

        private void WriteHex(string label, byte[] data)
        {
            if (LogLine == null) return;
            StringBuilder sb = new StringBuilder();
            sb.Append(label).Append(": ");
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
            LogLine(sb.ToString());
        }

        private int ReadByte(int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                try
                {
                    int b = _port.ReadByte();
                    if (b >= 0) return b;
                }
                catch (TimeoutException)
                {
                    waited += 50;
                }
            }
            throw new Pn532Exception("Timeout waiting for data from the reader.");
        }

        /// <summary>Reads one complete PN532 frame.</summary>
        /// <returns>body = [TFI, PAYLOAD(LEN-1), DCS, postamble], or null for a NACK.</returns>
        private byte[] ReadFrame(int timeoutMs)
        {
            while (true)
            {
                // hunt for the 00 00 FF preamble
                int b1 = -1, b2 = -1;
                bool found = false;
                while (!found)
                {
                    int b = ReadByte(timeoutMs);
                    if (b2 == 0x00 && b1 == 0x00 && b == 0xFF) found = true;
                    else { b2 = b1; b1 = b; }
                }

                int len = ReadByte(timeoutMs);
                int lcs = ReadByte(timeoutMs);

                // ACK frame is the fixed sequence 00 00 FF 00 FF 00
                if (len == 0x00 && lcs == 0xFF)
                {
                    ReadByte(timeoutMs);
                    return new byte[] { 0x00, 0x00 };
                }

                // NACK frame is 00 00 FF FF FF 00 00
                if (len == 0xFF && lcs == 0xFF)
                {
                    ReadByte(timeoutMs);
                    ReadByte(timeoutMs);
                    return null;
                }

                if (((len + lcs) & 0xFF) != 0)
                {
                    Write("resync (bad length checksum LEN=0x" + len.ToString("X2") + ")");
                    continue;
                }

                // after the preamble: TFI(1) + PAYLOAD(LEN-1) + DCS(1) + postamble(1)
                int total = len + 2;
                byte[] body = new byte[total];
                for (int i = 0; i < total; i++) body[i] = (byte)ReadByte(timeoutMs);
                return body;
            }
        }

        public static byte[] BuildCommand(byte[] cmd)
        {
            int len = (cmd.Length + 1) & 0xFF;          // +1 for the TFI
            int lcs = (~len + 1) & 0xFF;
            int sum = TfiHostToPn532;
            foreach (byte b in cmd) sum += b;
            int dcs = (~sum + 1) & 0xFF;

            byte[] frame = new byte[6 + cmd.Length + 2];
            frame[0] = 0x00; frame[1] = 0x00; frame[2] = 0xFF;
            frame[3] = (byte)len; frame[4] = (byte)lcs; frame[5] = TfiHostToPn532;
            Array.Copy(cmd, 0, frame, 6, cmd.Length);
            frame[6 + cmd.Length] = (byte)dcs;
            frame[7 + cmd.Length] = 0x00;              // postamble
            return frame;
        }

        // ------------------------------------------------------------------ commands

        /// <summary>Sends a PN532 command and returns the response payload (TFI and DCS removed).</summary>
        public byte[] Command(byte[] cmd, int timeoutMs)
        {
            lock (_sync)
            {
                byte[] frame = BuildCommand(cmd);
                WriteHex("TX", frame);
                _port.Write(frame, 0, frame.Length);

                byte[] ack = ReadFrame(timeoutMs);
                if (ack == null) { Write("RX: NACK from reader"); return null; }
                if (ack[0] != 0x00) { Write("RX: unexpected reply"); return null; }
                Write("RX: ACK");

                byte[] resp = ReadFrame(timeoutMs);
                if (resp == null) { Write("RX: NACK"); LastError = "The reader answered with a NACK."; return null; }
                WriteHex("RX", resp);
                if (resp[0] == 0x7F)
                {
                    // The PN532 error frame: 00 00 FF 01 FF 7F <DCS> 00
                    // It means "this command / this card command is not supported".
                    LastError = "The reader firmware rejected the command (PN532 error frame 0x7F).";
                    Write("RX: " + LastError);
                    return null;
                }
                if (resp[0] != TfiPn532ToHost) { LastError = "Unexpected reply from the reader."; return null; }

                // body = [TFI][PAYLOAD (LEN-1)][DCS][postamble]
                int payloadLen = resp.Length - 3;
                if (payloadLen < 0) payloadLen = 0;
                byte[] payload = new byte[payloadLen];
                Array.Copy(resp, 1, payload, 0, payloadLen);
                return payload;
            }
        }

        /// <summary>HSU wake-up sequence (takes the PN532 out of Low Vbat mode).</summary>
        public void WakeUp()
        {
            lock (_sync)
            {
                // exactly what libnfc sends for pn532_uart
                byte[] w = new byte[] {
                    0x55, 0x55, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
                _port.Write(w, 0, w.Length);
                Thread.Sleep(80);
                Write("TX: wakeup 55 55 00 00 ...");
                try { _port.DiscardInBuffer(); } catch { }
                Thread.Sleep(250);
                try { _port.DiscardInBuffer(); } catch { }
            }
        }

        public string GetFirmwareVersion()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                byte[] data = Command(new byte[] { CmdGetFirmwareVersion }, 2000);
                if (data != null && data.Length >= 5 && data[0] == RspGetFirmwareVersion)
                {
                    Firmware = string.Format("PN532 IC=0x{0:X2}, firmware v{1}.{2}, rev {3}, support 0x{4:X2}",
                        data[1], data[2] / 10, data[2] % 10, data[3], data[4]);
                    return Firmware;
                }
                if (attempt < 2)
                {
                    Write("no response to GetFirmwareVersion, retrying...");
                    Thread.Sleep(300);
                }
            }
            return null;
        }

        /// <summary>SAMConfiguration - normal mode (also powers the RF field).</summary>
        public bool ConfigureSam()
        {
            byte[] data = Command(new byte[] { CmdSamConfiguration, 0x01 }, 2000);
            return data != null && data.Length >= 1 && data[0] == RspSamConfiguration;
        }

        /// <summary>PN532 InDataExchange (0x40). Returns [0x41, status, data...] or null.</summary>
        public byte[] Exchange(byte target, byte[] payload)
        {
            byte[] cmd = new byte[2 + payload.Length];
            cmd[0] = CmdInDataExchange;
            cmd[1] = target;
            Array.Copy(payload, 0, cmd, 2, payload.Length);
            byte[] data = Command(cmd, 2000);
            if (data == null || data.Length < 2) return null;
            if (data[0] != RspInDataExchange) return null;
            return data;   // data[0] = 0x41, data[1] = status, data[2..] = card response
        }

        /// <summary>Same as Exchange but keeps the last protocol error for the caller.</summary>
        public byte[] ExchangeChecked(byte target, byte[] payload, out string error)
        {
            error = null;
            byte[] resp = Exchange(target, payload);
            if (resp == null)
            {
                error = LastError != null ? LastError : "No response from the reader.";
                return null;
            }
            return resp;
        }

        /// <summary>PN532 InAuthenticate (0x22) - MIFARE Classic key authentication.</summary>
        public bool Authenticate(byte target, byte authCommand, int block, byte[] key, byte[] uid, out string error)
        {
            error = null;
            byte[] cmd = new byte[2 + 1 + 6 + uid.Length];
            cmd[0] = CmdInAuthenticate;
            cmd[1] = authCommand;          // 0x60 = Key A, 0x61 = Key B
            cmd[2] = (byte)block;
            Array.Copy(key, 0, cmd, 3, 6);
            Array.Copy(uid, 0, cmd, 9, uid.Length);

            byte[] data = Command(cmd, 2000);
            if (data == null) { error = "No response from reader."; return false; }
            if (data.Length < 2 || data[0] != RspInAuthenticate) { error = "Unexpected authentication response."; return false; }
            if (data[1] != 0x00) { error = "Authentication failed (status 0x" + data[1].ToString("X2") + ")."; return false; }
            return true;
        }
    }

    // ------------------------------------------------------------------ card model

    public class CardInfo
    {
        public byte[] Uid = new byte[0];
        public byte[] Atqa = new byte[0];
        public byte Sak;
        public byte TargetNumber;
        public string TypeName = "Unknown";
        public string Protocol = "ISO14443A";
        public int NumberOfBlocks;
        public int BlockSize = 16;
        public bool NeedsAuthentication;

        // ---- write support -------------------------------------------------
        /// <summary>True for MIFARE Ultralight / NTAG (4 byte pages).</summary>
        public bool IsUltralight;
        /// <summary>First page/block this application is willing to write.</summary>
        public int FirstWritablePage;
        /// <summary>Last page/block this application is willing to write (inclusive).</summary>
        public int LastWritablePage;
        /// <summary>Human readable description of the writable area.</summary>
        public string WritableRange = "";
        /// <summary>Set when the capability container (CC) has been read.</summary>
        public byte[] CapabilityContainer;
        /// <summary>False when the CC was read but its contents are not a valid NTAG21x layout.</summary>
        public bool CapabilityContainerValid = true;
        /// <summary>The raw access configuration (NTAG21x page 5).</summary>
        public byte[] AccessConfiguration;
        /// <summary>True when the card requires a password for protected pages.</summary>
        public bool PasswordProtected;
        /// <summary>First page that needs a password (NTAG21x).</summary>
        public int PasswordRequiredFromPage = 4;

        public bool IsWritable(int page)
        {
            return page >= FirstWritablePage && page <= LastWritablePage;
        }
    }

    public class CardReader
    {
        private readonly Pn532 _pn;

        public CardReader(Pn532 pn) { _pn = pn; }

        /// <summary>Polls for a passive ISO14443A target. Returns null when no card is present.</summary>
        public CardInfo PollA()
        {
            byte[] data;
            try
            {
                // 4 s: this reader needs roughly 0.8 s to answer when no card is present,
                // a 2 s timeout was cutting the poll short and confused the GUI.
                data = _pn.Command(new byte[] { Pn532.CmdInListPassiveTarget, 0x01, 0x00 }, 4000);
            }
            catch (Pn532Exception)
            {
                // A timeout only means "no card on the reader" - never let it escape,
                // otherwise the caller (GUI worker thread) would die on the first miss.
                return null;
            }
            if (data == null || data.Length < 3) return null;

            int p = 0;
            if (data[p] != Pn532.RspInListPassiveTarget) return null;
            p++;                                   // response code 0x4B
            int nbTargets = data[p++];
            if (nbTargets < 1) return null;

            CardInfo card = new CardInfo();
            if (p >= data.Length) return null;
            card.TargetNumber = data[p++];

            if (p + 2 > data.Length) return null;
            card.Atqa = new byte[] { data[p], data[p + 1] }; p += 2;
            if (p >= data.Length) return null;
            card.Sak = data[p++];
            if (p >= data.Length) return null;
            int uidLen = data[p++];
            if (uidLen < 0 || uidLen > 10 || p + uidLen > data.Length) return null;
            card.Uid = new byte[uidLen];
            Array.Copy(data, p, card.Uid, 0, uidLen);

            Describe(card);
            return card;
        }

        private static void Describe(CardInfo c)
        {
            int atqa = (c.Atqa[0] << 8) | c.Atqa[1];

            if (c.Uid.Length == 7 || atqa == 0x00DF)
            {
                c.TypeName = "MIFARE Ultralight / NTAG";
                c.Protocol = "ISO14443A";
                c.NumberOfBlocks = 45;          // NTAG213: 45 pages, reading stops on error
                c.BlockSize = 4;
                c.NeedsAuthentication = false;
                c.IsUltralight = true;
                // Pages 0-2 = UID/BCC, 3 = internal, 4 = CC, 5 = access config.
                // None of them are ever written by this application.
                // Until the CC has been read the safe NTAG213 limits are assumed:
                // user data pages 6-39, pages 40+ are lock / configuration pages.
                c.FirstWritablePage = 6;
                c.LastWritablePage = 39;
                c.WritableRange = "pages 6-39";
            }
            else if (c.Sak == 0x08)
            {
                c.TypeName = "MIFARE Classic 1K";
                c.NumberOfBlocks = 64; c.BlockSize = 16; c.NeedsAuthentication = true;
                c.IsUltralight = false;
                c.FirstWritablePage = 1;        // block 0 = manufacturer/UID block, never written
                c.LastWritablePage = 63;
                c.WritableRange = "blocks 1-63";
            }
            else if (c.Sak == 0x18)
            {
                c.TypeName = "MIFARE Classic 4K";
                c.NumberOfBlocks = 256; c.BlockSize = 16; c.NeedsAuthentication = true;
                c.IsUltralight = false;
                c.FirstWritablePage = 1;
                c.LastWritablePage = 255;
                c.WritableRange = "blocks 1-255";
            }
            else if (atqa == 0x0044)
            {
                c.TypeName = "MIFARE Classic 1K / Ultralight";
                c.NumberOfBlocks = 64; c.BlockSize = 16; c.NeedsAuthentication = true;
                c.IsUltralight = false;
                c.FirstWritablePage = 1;
                c.LastWritablePage = 63;
                c.WritableRange = "blocks 1-63";
            }
            else
            {
                c.TypeName = "ISO14443A target";
                c.NumberOfBlocks = 64; c.BlockSize = 16; c.NeedsAuthentication = true;
                c.IsUltralight = false;
                c.FirstWritablePage = 1;
                c.LastWritablePage = 63;
                c.WritableRange = "blocks 1-63";
            }
        }

        /// <summary>
        /// Refines the writable range once the capability container has been read.
        /// The CC (page 3 for NTAG21x, page 4 for plain Ultralight) tells us where
        /// the user memory starts and how big it is.
        /// </summary>
        public static void ApplyCapabilityContainer(CardInfo card, IDictionary<int, byte[]> pages)
        {
            if (!card.IsUltralight) return;

            // The access configuration can be evaluated even when the CC is broken.
            ApplyAccessConfiguration(card, pages);

            byte[] cc = null;
            int ccPage = -1;
            bool magicOk = false;

            // A valid CC starts with 0xE1. The high nibble is checked as well because
            // some tags have a damaged / one-time-programmable CC whose magic byte
            // can only ever gain bits (0xE1 -> 0xE5 etc.).
            if (pages.ContainsKey(3) && pages[3].Length == 4 && (pages[3][0] & 0xF0) == 0xE0)
            { cc = pages[3]; ccPage = 3; magicOk = pages[3][0] == 0xE1; }
            else if (pages.ContainsKey(4) && pages[4].Length == 4 && (pages[4][0] & 0xF0) == 0xE0)
            { cc = pages[4]; ccPage = 4; magicOk = pages[4][0] == 0xE1; }
            if (cc == null) return;

            card.CapabilityContainer = cc;

            // Capability container layout:
            //   byte 0 = 0xE1 (magic), byte 1 = version,
            //   byte 2 = MLe (user memory size in 8 byte units),
            //   byte 3 = MLc (access control size in 8 byte units)
            int mle = cc[2];
            int userBytes = mle * 8;
            int totalPages = userBytes / 4;

            if (ccPage == 3)
            {
                // NTAG21x (NTAG213/215/216): the CC sits on page 3, the user memory
                // (MLe * 8 bytes) spans pages 4..(3 + MLe*2), the lock/config pages
                // follow after that. Pages 4 and 5 hold the manufacturer id and the
                // access configuration, so the writable data area starts at page 6.
                card.FirstWritablePage = 6;
                card.LastWritablePage = 3 + totalPages;

                // Total page count of the NTAG21x family (UID + CC + user + lock/config)
                if (mle == 0x12) card.NumberOfBlocks = 45;       // NTAG213
                else if (mle == 0x28) card.NumberOfBlocks = 90;  // NTAG215
                else if (mle == 0x39) card.NumberOfBlocks = 130; // NTAG216
                else
                {
                    // Unknown MLe: the CC is damaged or the card is not an NTAG21x.
                    // Fall back to the smallest safe NTAG213 layout and flag it.
                    card.CapabilityContainerValid = false;
                    card.NumberOfBlocks = 45;
                    card.FirstWritablePage = 6;
                    card.LastWritablePage = 39;
                }
            }
            else
            {
                // plain MIFARE Ultralight: the CC sits on page 4 and MLe describes the
                // whole memory (page 0..31); pages 0-4 are static.
                card.FirstWritablePage = 5;
                card.LastWritablePage = 3 + totalPages;
                card.NumberOfBlocks = 4 + totalPages + 8;        // + lock / OTP / reserved
                if (mle == 0 || mle > 0x3F)
                {
                    card.CapabilityContainerValid = false;
                    card.NumberOfBlocks = 48;
                    card.FirstWritablePage = 5;
                    card.LastWritablePage = 39;
                }
            }
            if (!magicOk) card.CapabilityContainerValid = false;
            card.WritableRange = "pages " + card.FirstWritablePage + "-" + card.LastWritablePage;
        }

        /// <summary>
        /// Reads the NTAG21x access configuration (page 5) and works out whether
        /// the card needs a password for writing.
        ///
        /// Byte 3 of the access configuration:
        ///   bit 7-6 CM   (modulation)      bit 2-1 PWD_AUTH
        ///   bit 5   RFU                     bit 0   RFU
        ///
        /// PWD_AUTH: 0b11 = no password needed, 0b10 = from page 0x08,
        ///            0b01 = from page 0x10, 0b00 = for every memory page.
        /// </summary>
        public static void ApplyAccessConfiguration(CardInfo card, IDictionary<int, byte[]> pages)
        {
            if (!card.IsUltralight) return;
            if (!pages.ContainsKey(5) || pages[5].Length != 4) return;

            card.AccessConfiguration = pages[5];
            int ac = pages[5][3];
            int pwdAuth = (ac >> 1) & 0x03;

            switch (pwdAuth)
            {
                case 0x03: card.PasswordProtected = false; card.PasswordRequiredFromPage = 4; break;
                case 0x02: card.PasswordProtected = true; card.PasswordRequiredFromPage = 8; break;
                case 0x01: card.PasswordProtected = true; card.PasswordRequiredFromPage = 16; break;
                default: card.PasswordProtected = true; card.PasswordRequiredFromPage = 4; break;
            }
        }

        /// <summary>Reads a raw block/page from the card (read only).</summary>
        public bool ReadBlock(CardInfo card, int block, byte[] keyA, byte[] keyB, out byte[] data, out string error)
        {
            data = null;
            error = null;

            if (card.NeedsAuthentication)
            {
                if (!Authenticate(card, block, keyA, keyB, out error)) return false;
            }

            byte[] resp = _pn.Exchange(card.TargetNumber, new byte[] { Pn532.CmdMifareRead, (byte)block });
            if (resp == null) { error = "No response from reader."; return false; }
            if (resp.Length < 2) { error = "Empty response."; return false; }
            if (resp[1] != 0x00) { error = "Card returned error status 0x" + resp[1].ToString("X2"); return false; }

            int offset = 2;
            int len = resp.Length - offset;

            if (card.BlockSize == 16)
            {
                // MIFARE Classic replies with ACK (0x0A) + 16 data bytes + 2 CRC bytes
                if (len > 0 && resp[offset] == 0x0A) { offset++; len--; }
                if (len >= 18) len -= 2;                     // strip trailing CRC
            }
            else
            {
                // Ultralight FastRead returns exactly 16 bytes (4 pages). Be tolerant
                // about a leading 4 bit ACK by anchoring on the last 16 bytes.
                if (len > 16) offset = resp.Length - 16;
                len = 16;
            }

            if (len <= 0) { error = "No data returned."; return false; }

            int take = card.BlockSize;
            if (len < take) take = len;
            data = new byte[take];
            Array.Copy(resp, offset, data, 0, take);
            return true;
        }

        /// <summary>
        /// Reads the whole card into a page/block map.
        ///
        /// For Ultralight / NTAG the READ (FastRead) command returns four pages at
        /// once, so an NTAG213 needs 12 commands instead of 45 single page reads.
        /// </summary>
        public bool ReadAll(CardInfo card, IDictionary<int, byte[]> map, out string error)
        {
            error = null;
            map.Clear();

            if (card.IsUltralight)
            {
                for (int start = 0; start < card.NumberOfBlocks; start += 4)
                {
                    byte[] resp = _pn.Exchange(card.TargetNumber, new byte[] { Pn532.CmdMifareRead, (byte)start });
                    if (resp == null) { error = "No response from the reader."; return false; }
                    if (resp.Length < 2) { error = "Empty response."; return false; }
                    if (resp[1] != 0x00) { error = "Card returned error status 0x" + resp[1].ToString("X2"); return false; }

                    int off = 2;
                    int len = resp.Length - off;
                    if (len > 16) off = resp.Length - 16;      // tolerate a leading ACK
                    len = resp.Length - off;

                    for (int i = 0; i + 4 <= len; i += 4)
                    {
                        int page = start + i / 4;
                        if (page >= card.NumberOfBlocks) break; // the card wraps to page 0
                        byte[] p = new byte[4];
                        Array.Copy(resp, off + i, p, 0, 4);
                        map[page] = p;
                    }
                }
                if (map.Count == 0) { error = "No data returned."; return false; }
                return true;
            }

            // MIFARE Classic: one authenticated read per block
            for (int i = 0; i < card.NumberOfBlocks; i++)
            {
                byte[] data;
                if (!ReadBlock(card, i, null, null, out data, out error)) return false;
                map[i] = data;
            }
            return true;
        }

        /// <summary>MIFARE Classic authentication (Key A first, then Key B).</summary>
        public bool Authenticate(CardInfo card, int block, byte[] keyA, byte[] keyB, out string error)
        {
            error = null;
            byte[] key = keyA;
            if (key == null || key.Length != 6) key = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
            byte[] keyB2 = (keyB != null && keyB.Length == 6) ? keyB : key;

            string errA;
            if (_pn.Authenticate(card.TargetNumber, 0x60, block, key, card.Uid, out errA)) return true;

            string errB;
            if (_pn.Authenticate(card.TargetNumber, 0x61, block, keyB2, card.Uid, out errB)) return true;

            error = "Authentication failed (wrong key or card locked).";
            return false;
        }

        // ==================================================================
        //  WRITE
        // ==================================================================

        /// <summary>
        /// Writes one 4 byte page of a MIFARE Ultralight / NTAG card.
        ///
        /// Protocol (single WRITE, command 0xA2):
        ///   host  -> card : A2 | page | d0 d1 d2 d3
        ///   card -> host  : ACK (0x0A)
        /// </summary>
        public bool WriteUltralightPage(CardInfo card, int page, byte[] data, byte[] password, out string error)
        {
            error = null;

            if (!card.IsUltralight) { error = "Card is not a MIFARE Ultralight / NTAG."; return false; }
            if (data == null || data.Length != 4) { error = "Exactly 4 bytes of data are required."; return false; }
            if (page < 0 || page > 255) { error = "Page number out of range."; return false; }
            if (!card.IsWritable(page))
            {
                error = "Page " + page + " is outside the writable area (" + card.WritableRange + ").";
                return false;
            }

            // Optional NTAG password authentication.
            // The card only needs it when its access configuration says so - a card
            // without a password would refuse the PWD_AUTH on this reader anyway.
            if (card.PasswordProtected)
            {
                if (password == null || password.Length != 4)
                {
                    error = "This card is password protected - a 4 byte NTAG password is required.";
                    return false;
                }
                if (!AuthenticateUltralight(card, password, out error)) return false;
            }

            byte[] cmd = new byte[6];
            cmd[0] = Pn532.CmdUltralightWrite;
            cmd[1] = (byte)page;
            Array.Copy(data, 0, cmd, 2, 4);

            string protoError;
            byte[] resp = _pn.ExchangeChecked(card.TargetNumber, cmd, out protoError);
            if (resp == null) { error = protoError; return false; }
            if (resp.Length < 2) { error = "Empty response."; return false; }
            if (resp[1] != 0x00) { error = "Reader reported error 0x" + resp[1].ToString("X2"); return false; }

            // The PN532's ISO14443-3 layer consumes the 4 bit ACK/NAK of a WRITE,
            // so a successful write produces an EMPTY card response (body = 41 00).
            // A 4 bit NAK is reported by the reader status instead.
            if (resp.Length > 2)
            {
                byte ack = resp[2];
                if (ack == 0x0B) { error = "Card refused the write (NAK). The page may be read-only or password protected."; return false; }
                if (ack != 0x0A) { error = "Unexpected card answer 0x" + ack.ToString("X2"); return false; }
            }
            return true;
        }

        /// <summary>
        /// Writes four consecutive pages at once (NTAG MULTI WRITE, command 0xA3).
        /// The card requires 16 bytes of data; the start page must be a multiple of 4.
        ///
        /// Note: the firmware of this PCR532 rejects the MULTI WRITE command with a
        /// PN532 error frame (0x7F). In that case the four pages are written one by
        /// one with the single page WRITE command, which every NTAG supports.
        /// </summary>
        public bool WriteUltralightPages(CardInfo card, int startPage, byte[] data, byte[] password, out string error)
        {
            error = null;
            if (data == null || data.Length != 16) { error = "Exactly 16 bytes of data are required."; return false; }
            if (startPage % 4 != 0) { error = "MULTI WRITE must start on a page that is a multiple of 4."; return false; }
            if (!card.IsWritable(startPage) || !card.IsWritable(startPage + 3))
            {
                error = "Pages " + startPage + "-" + (startPage + 3) + " are outside the writable area (" + card.WritableRange + ").";
                return false;
            }

            if (card.PasswordProtected)
            {
                if (password == null || password.Length != 4)
                {
                    error = "This card is password protected - a 4 byte NTAG password is required.";
                    return false;
                }
                if (!AuthenticateUltralight(card, password, out error)) return false;
            }

            // --- try the atomic MULTI WRITE first
            byte[] cmd = new byte[2 + 16];
            cmd[0] = Pn532.CmdUltralightMultiWrite;
            cmd[1] = (byte)startPage;
            Array.Copy(data, 0, cmd, 2, 16);

            string protoError;
            byte[] resp = _pn.ExchangeChecked(card.TargetNumber, cmd, out protoError);
            if (resp != null && resp.Length >= 2 && resp[1] == 0x00 && (resp.Length <= 2 || resp[2] != 0x0B))
            {
                return true;     // accepted by the reader
            }

            // --- the reader refused the MULTI WRITE (0x7F error frame) -> write page by page
            if (resp == null && protoError != null && protoError.Contains("0x7F"))
            {
                for (int i = 0; i < 4; i++)
                {
                    byte[] pageData = new byte[4];
                    Array.Copy(data, i * 4, pageData, 0, 4);
                    string pageError;
                    if (!WriteUltralightPage(card, startPage + i, pageData, null, out pageError))
                    {
                        error = "MULTI WRITE is not supported by this reader (" + protoError + ") and the fallback write of page " + (startPage + i) + " failed: " + pageError;
                        return false;
                    }
                }
                return true;
            }

            if (resp == null) { error = protoError; return false; }
            if (resp.Length < 2) { error = "Empty response."; return false; }
            if (resp[1] != 0x00) { error = "Reader reported error 0x" + resp[1].ToString("X2"); return false; }
            if (resp.Length > 2 && resp[2] == 0x0B) { error = "Card refused the write (NAK)."; return false; }
            error = "The reader did not accept the MULTI WRITE command.";
            return false;
        }

        /// <summary>
        /// NTAG21x password authentication.
        ///   PWD_AUTH (0x24): 24 | version(0x01) | pwd(4)          -> ACK | pwd echo | 0x90
        ///   AUTH     (0x22): 22 | 00 | pwd(4)                      -> ACK | 0x90
        /// </summary>
        public bool AuthenticateUltralight(CardInfo card, byte[] password, out string error)
        {
            error = null;
            if (password == null || password.Length != 4) { error = "NTAG password must be 4 bytes."; return false; }

            // PWD_AUTH - version 0x01 for NTAG21x
            byte[] pwdAuth = new byte[6];
            pwdAuth[0] = Pn532.CmdUltralightPwdAuth;
            pwdAuth[1] = 0x01;
            Array.Copy(password, 0, pwdAuth, 2, 4);

            string protoError;
            byte[] resp = _pn.ExchangeChecked(card.TargetNumber, pwdAuth, out protoError);
            if (resp == null)
            {
                if (protoError != null && protoError.Contains("0x7F"))
                {
                    error = "This reader's firmware does not support the NTAG PWD_AUTH command "
                          + "(PN532 error frame 0x7F) - a password protected card cannot be written with it.";
                }
                else
                {
                    error = protoError != null ? protoError : "No response from the reader.";
                }
                return false;
            }
            if (resp.Length < 3) { error = "Empty PWD_AUTH response."; return false; }
            if (resp[1] != 0x00) { error = "Reader reported error 0x" + resp[1].ToString("X2"); return false; }
            if (resp[2] != 0x0A) { error = "Card refused PWD_AUTH (wrong password or unsupported)."; return false; }

            // AUTH with the password
            byte[] auth = new byte[6];
            auth[0] = Pn532.CmdUltralightAuth;
            auth[1] = 0x00;
            Array.Copy(password, 0, auth, 2, 4);

            byte[] resp2 = _pn.Exchange(card.TargetNumber, auth);
            if (resp2 == null) { error = "No response from reader."; return false; }
            if (resp2.Length < 3) { error = "Empty AUTH response."; return false; }
            if (resp2[1] != 0x00) { error = "Reader reported error 0x" + resp2[1].ToString("X2"); return false; }
            if (resp2[2] != 0x0A) { error = "Card refused AUTH (wrong password)."; return false; }

            card.PasswordProtected = true;
            return true;
        }

        /// <summary>
        /// Writes a block of bytes to consecutive pages of an Ultralight / NTAG card.
        /// The data is written page by page (4 bytes each), which works on every
        /// NTAG and does not depend on the MULTI WRITE command.
        /// </summary>
        public bool WriteUltralightBytes(CardInfo card, int startPage, byte[] data, byte[] password, out string error)
        {
            error = null;
            if (!card.IsUltralight) { error = "Card is not a MIFARE Ultralight / NTAG."; return false; }
            if (data == null) { error = "No data."; return false; }
            if (startPage < 0 || startPage > 255) { error = "Page number out of range."; return false; }

            int pages = (data.Length + 3) / 4;
            for (int i = 0; i < pages; i++)
            {
                int page = startPage + i;
                if (!card.IsWritable(page))
                {
                    error = "Page " + page + " is outside the writable area (" + card.WritableRange + ").";
                    return false;
                }

                byte[] chunk = new byte[4];
                int have = Math.Min(4, data.Length - i * 4);
                Array.Copy(data, i * 4, chunk, 0, have);

                // the password is only needed for the first page
                string pageError;
                if (!WriteUltralightPage(card, page, chunk, i == 0 ? password : null, out pageError))
                {
                    error = "Writing page " + page + " failed: " + pageError;
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Reads <paramref name="count"/> bytes starting at <paramref name="startPage"/>.
        /// </summary>
        public bool ReadUltralightBytes(CardInfo card, int startPage, int count, out byte[] data, out string error)
        {
            data = null;
            error = null;
            if (!card.IsUltralight) { error = "Card is not a MIFARE Ultralight / NTAG."; return false; }
            if (count < 0 || count > 1024) { error = "Invalid byte count."; return false; }

            int pages = (count + 3) / 4;
            byte[] result = new byte[pages * 4];

            for (int i = 0; i < pages; i++)
            {
                byte[] page;
                string pageError;
                if (!ReadBlock(card, startPage + i, null, null, out page, out pageError))
                {
                    error = "Reading page " + (startPage + i) + " failed: " + pageError;
                    return false;
                }
                Array.Copy(page, 0, result, i * 4, Math.Min(4, page.Length));
            }

            data = new byte[count];
            Array.Copy(result, 0, data, 0, count);
            return true;
        }

        /// <summary>
        /// Writes one 16 byte block of a MIFARE Classic card.
        ///
        /// Protocol:
        ///   host  -> card : A0 | block          -> card : ACK (0x0A)
        ///   host  -> card : 16 data bytes      -> card : ACK (0x0A) + 0x90
        ///
        /// The PN532 relays the card state between the two InDataExchange calls.
        /// If the split form is rejected, the combined form is tried as a fallback.
        /// </summary>
        public bool WriteClassicBlock(CardInfo card, int block, byte[] data, byte[] keyA, byte[] keyB, out string error)
        {
            error = null;
            if (data == null || data.Length != 16) { error = "Exactly 16 bytes of data are required."; return false; }
            if (block < 0 || block > 255) { error = "Block number out of range."; return false; }
            if (!card.IsWritable(block))
            {
                error = "Block " + block + " is outside the writable area (" + card.WritableRange + ").";
                return false;
            }

            if (card.NeedsAuthentication)
            {
                if (!Authenticate(card, block, keyA, keyB, out error)) return false;
            }

            // --- step 1: WRITE request, card answers with ACK
            byte[] resp = _pn.Exchange(card.TargetNumber, new byte[] { Pn532.CmdMifareWrite, (byte)block });
            if (resp == null) { error = "No response from reader."; return false; }
            if (resp.Length < 3) { error = "Empty response to WRITE request."; return false; }
            if (resp[1] != 0x00) { error = "Reader reported error 0x" + resp[1].ToString("X2"); return false; }
            if (resp[2] != 0x0A)
            {
                error = "Card refused the WRITE request (answer 0x" + resp[2].ToString("X2") + ").";
                return false;
            }

            // --- step 2: the 16 data bytes
            byte[] resp2 = _pn.Exchange(card.TargetNumber, data);
            if (resp2 != null && resp2.Length >= 4 && resp2[1] == 0x00 && resp2[2] == 0x0A && resp2[3] == 0x90)
            {
                return true;     // ACK + 4 bit ACK (0x90)
            }

            // --- fallback: one combined exchange
            byte[] combined = new byte[2 + 16];
            combined[0] = Pn532.CmdMifareWrite;
            combined[1] = (byte)block;
            Array.Copy(data, 0, combined, 2, 16);

            byte[] resp3 = _pn.Exchange(card.TargetNumber, combined);
            if (resp3 != null && resp3.Length >= 3 && resp3[1] == 0x00)
            {
                if (resp3[2] == 0x0A) return true;
                if (resp3[2] == 0x0B) { error = "Card refused the write (NAK)."; return false; }
            }

            error = "Write was not acknowledged by the card.";
            return false;
        }
    }
}
