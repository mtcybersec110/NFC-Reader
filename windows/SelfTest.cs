using System;
using System.Collections.Generic;
using System.Threading;

namespace NfcReader
{
    /// <summary>Console harness that exercises the exact same Pn532/CardReader code as the GUI.</summary>
    public static class SelfTest
    {
        public static void Run(string port, int baud)
        {
            Pn532 pn = new Pn532();
            pn.LogLine += delegate(string s) { Console.WriteLine("    " + s); };

            Console.WriteLine("=== NFC Reader self-test ===");
            Console.WriteLine("port={0} baud={1}", port, baud);

            try { pn.Open(port, baud); }
            catch (Exception ex) { Console.WriteLine("OPEN FAILED: " + ex.Message); return; }

            try
            {
                Console.WriteLine("\n-- wakeup --");
                pn.WakeUp();

                Console.WriteLine("\n-- GetFirmwareVersion --");
                string fw = pn.GetFirmwareVersion();
                Console.WriteLine("  firmware: " + (fw ?? "NO RESPONSE"));

                Console.WriteLine("\n-- SAMConfiguration --");
                Console.WriteLine("  ok: " + pn.ConfigureSam());

                CardReader reader = new CardReader(pn);
                CardInfo card = null;

                Console.WriteLine("\n-- polling for a card (up to 15 s) --");
                for (int i = 0; i < 50 && card == null; i++)
                {
                    try { card = reader.PollA(); }
                    catch (Pn532Exception) { /* no card present */ }
                    if (card == null) Thread.Sleep(300);
                }

                if (card == null)
                {
                    Console.WriteLine("  no card detected");
                    return;
                }

                Console.WriteLine("\n-- card --");
                Console.WriteLine("  Type     : " + card.TypeName);
                Console.WriteLine("  Protocol : " + card.Protocol);
                Console.WriteLine("  ATQA     : " + Hex(card.Atqa));
                Console.WriteLine("  SAK      : 0x" + card.Sak.ToString("X2"));
                Console.WriteLine("  UID      : " + Hex(card.Uid));
                Console.WriteLine("  Blocks   : " + card.NumberOfBlocks + " x " + card.BlockSize + " bytes");
                Console.WriteLine("  Writable : " + card.WritableRange);

                byte[] keyA = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
                byte[] keyB = keyA;

                Console.WriteLine("\n-- reading --");
                List<byte[]> blocks = new List<byte[]>();
                Dictionary<int, byte[]> map = new Dictionary<int, byte[]>();
                string readError;
                if (!reader.ReadAll(card, map, out readError))
                    Console.WriteLine("  read error: " + readError);

                for (int i = 0; i < card.NumberOfBlocks; i++)
                {
                    byte[] data;
                    if (!map.TryGetValue(i, out data)) break;
                    blocks.Add(data);
                    Console.WriteLine("  " + i.ToString("00") + ": " + Hex(data) + "  |" + Ascii(data) + "|");
                }
                Console.WriteLine("\n  total pages read: " + blocks.Count);

                CardReader.ApplyCapabilityContainer(card, map);
                if (card.CapabilityContainer != null)
                    Console.WriteLine("  CC        : " + Hex(card.CapabilityContainer));
                if (!card.CapabilityContainerValid)
                    Console.WriteLine("  WARNING   : the capability container is not a valid NTAG21x layout - using the safe NTAG213 limits.");
                Console.WriteLine("  Pages     : " + card.NumberOfBlocks);
                Console.WriteLine("  Writable  : " + card.WritableRange);
                if (card.AccessConfiguration != null)
                    Console.WriteLine("  AC (p5)   : " + Hex(card.AccessConfiguration));
                Console.WriteLine("  Password  : " + (card.PasswordProtected
                    ? "required (from page " + card.PasswordRequiredFromPage + ")"
                    : "not required"));
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex);
            }
            finally
            {
                pn.Dispose();
            }
        }

        /// <summary>
        /// Write test: writes the given hex to a page and reads it back.
        /// Usage: WriteTest COM4 115200 <page> <hex> [password-hex]
        /// </summary>
        public static void WriteTest(string port, int baud, int page, string hex, string passwordHex)
        {
            byte[] data = ParseHex(hex);
            if (data == null)
            {
                Console.WriteLine("ERROR: the data argument is not valid hex.");
                return;
            }

            byte[] password = null;
            if (!string.IsNullOrEmpty(passwordHex))
            {
                password = ParseHex(passwordHex);
                if (password == null || password.Length != 4)
                {
                    Console.WriteLine("ERROR: the password must be exactly 4 bytes (8 hex digits).");
                    return;
                }
            }

            Pn532 pn = new Pn532();
            pn.LogLine += delegate(string s) { Console.WriteLine("    " + s); };

            Console.WriteLine("=== NFC Reader write test ===");
            Console.WriteLine("port={0} baud={1} page={2} data={3}", port, baud, page, Hex(data));

            try { pn.Open(port, baud); }
            catch (Exception ex) { Console.WriteLine("OPEN FAILED: " + ex.Message); return; }

            try
            {
                pn.WakeUp();
                pn.GetFirmwareVersion();
                pn.ConfigureSam();

                CardReader reader = new CardReader(pn);
                CardInfo card = null;
                for (int i = 0; i < 40 && card == null; i++)
                {
                    try { card = reader.PollA(); }
                    catch (Pn532Exception) { }
                    if (card == null) Thread.Sleep(300);
                }
                if (card == null) { Console.WriteLine("ERROR: no card detected."); return; }

                Console.WriteLine("  card      : " + card.TypeName + "  UID " + Hex(card.Uid));

                byte[] keyA = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
                byte[] keyB = keyA;

                // read the whole card first so that the capability container is known
                Dictionary<int, byte[]> map = new Dictionary<int, byte[]>();
                string readError;
                if (!reader.ReadAll(card, map, out readError))
                    Console.WriteLine("  read error: " + readError);
                CardReader.ApplyCapabilityContainer(card, map);

                Console.WriteLine("  pages     : " + card.NumberOfBlocks);
                Console.WriteLine("  writable  : " + card.WritableRange);
                if (card.AccessConfiguration != null)
                    Console.WriteLine("  AC (p5)   : " + Hex(card.AccessConfiguration));
                Console.WriteLine("  password  : " + (card.PasswordProtected
                    ? "required (from page " + card.PasswordRequiredFromPage + ")"
                    : "not required"));
                if (!card.CapabilityContainerValid)
                    Console.WriteLine("  WARNING   : damaged capability container - safe NTAG213 limits are used.");

                if (!card.IsWritable(page))
                {
                    Console.WriteLine("  ERROR: page " + page + " is outside the writable area (" + card.WritableRange + ") - nothing was written.");
                    return;
                }

                // warn when the target page is inside an existing business card
                if (page >= BusinessCard.StartPage && map.ContainsKey(BusinessCard.StartPage))
                {
                    byte[] first = map[BusinessCard.StartPage];
                    if (first.Length >= 4 && first[0] == 0x03 && first[1] > 0)
                    {
                        Console.WriteLine("  WARNING: page " + page + " is inside the business card data - this write destroys the business card.");
                    }
                }

                byte[] before; string err;
                if (reader.ReadBlock(card, page, keyA, keyB, out before, out err))
                    Console.WriteLine("  before    : " + Hex(before));
                else
                    Console.WriteLine("  before    : (unreadable: " + err + ")");

                bool ok;
                bool fourPages = data.Length == 16 && card.IsUltralight && page % 4 == 0;
                if (card.IsUltralight)
                {
                    if (fourPages)
                        ok = reader.WriteUltralightPages(card, page, data, password, out err);
                    else
                        ok = reader.WriteUltralightPage(card, page, data, password, out err);
                }
                else
                {
                    ok = reader.WriteClassicBlock(card, page, data, keyA, keyB, out err);
                }

                if (!ok)
                {
                    Console.WriteLine("  WRITE FAILED: " + err);
                    return;
                }
                Console.WriteLine("  write     : OK (" + Hex(data) + ")");

                int pagesToCheck = fourPages ? 4 : 1;
                bool allSame = true;
                for (int p = 0; p < pagesToCheck; p++)
                {
                    byte[] after;
                    if (reader.ReadBlock(card, page + p, keyA, keyB, out after, out err))
                    {
                        Console.WriteLine("  after     : page " + (page + p) + " = " + Hex(after));
                        for (int i = 0; i < 4 && i < after.Length; i++)
                        {
                            if (after[i] != data[p * 4 + i]) { allSame = false; break; }
                        }
                    }
                    else
                    {
                        Console.WriteLine("  after     : page " + (page + p) + " (unreadable: " + err + ")");
                        allSame = false;
                    }
                }
                Console.WriteLine(allSame ? "  VERIFIED  : yes" : "  VERIFIED  : NO (content differs)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex);
            }
            finally
            {
                pn.Dispose();
            }
        }

        /// <summary>
        /// Business card test: writes a business card to the card and reads it back.
        /// Usage: WriteCard COM4 115200 <name> <phone> <email> <link>
        /// An empty string ("") skips a field.
        /// </summary>
        public static void WriteCard(string port, int baud, string name, string phone, string email, string link)
        {
            Pn532 pn = new Pn532();
            pn.LogLine += delegate(string s) { Console.WriteLine("    " + s); };

            BusinessCard bc = new BusinessCard();
            bc.Name = name ?? "";
            bc.Phone = phone ?? "";
            bc.Email = email ?? "";
            bc.Link = link ?? "";

            Console.WriteLine("=== NFC Reader business card test ===");
            Console.WriteLine("port={0} baud={1}", port, baud);
            Console.WriteLine("  name    : " + bc.Name);
            Console.WriteLine("  phone   : " + bc.Phone);
            Console.WriteLine("  email   : " + bc.Email);
            Console.WriteLine("  link    : " + bc.Link);
            Console.WriteLine("  message : " + bc.UsedBytes + " bytes");

            byte[] data = bc.EncodeCardData();
            Console.WriteLine("  NDEF    : " + Hex(bc.EncodeMessage()));
            Console.WriteLine("  card    : " + Hex(data));

            try { pn.Open(port, baud); }
            catch (Exception ex) { Console.WriteLine("OPEN FAILED: " + ex.Message); return; }

            try
            {
                pn.WakeUp();
                pn.GetFirmwareVersion();
                pn.ConfigureSam();

                CardReader reader = new CardReader(pn);
                CardInfo card = null;
                for (int i = 0; i < 40 && card == null; i++)
                {
                    try { card = reader.PollA(); }
                    catch (Pn532Exception) { }
                    if (card == null) Thread.Sleep(300);
                }
                if (card == null) { Console.WriteLine("ERROR: no card detected."); return; }

                Console.WriteLine("  card    : " + card.TypeName + "  UID " + Hex(card.Uid));

                Dictionary<int, byte[]> map = new Dictionary<int, byte[]>();
                string readError;
                if (!reader.ReadAll(card, map, out readError))
                    Console.WriteLine("  read error: " + readError);
                CardReader.ApplyCapabilityContainer(card, map);

                int capacity = (card.LastWritablePage - card.FirstWritablePage + 1) * 4;
                Console.WriteLine("  writable: " + card.WritableRange + " (" + capacity + " bytes)");

                if (data.Length > capacity)
                {
                    Console.WriteLine("  ERROR: the message needs " + data.Length + " bytes, the card has " + capacity + ".");
                    return;
                }

                string error;
                byte[] writeData = data;
                if (writeData.Length < capacity)
                {
                    // clear the rest of the user memory, exactly like the GUI does
                    writeData = new byte[capacity];
                    Array.Copy(data, writeData, data.Length);
                }

                if (!reader.WriteUltralightBytes(card, BusinessCard.StartPage, writeData, null, out error))
                {
                    Console.WriteLine("  WRITE FAILED: " + error);
                    return;
                }
                Console.WriteLine("  write   : OK (" + writeData.Length + " bytes)");

                byte[] check;
                if (!reader.ReadUltralightBytes(card, BusinessCard.StartPage, data.Length, out check, out error))
                {
                    Console.WriteLine("  read back failed: " + error);
                    return;
                }

                bool same = true;
                for (int i = 0; i < data.Length; i++) if (check[i] != data[i]) { same = false; break; }
                Console.WriteLine("  after   : " + Hex(check));
                Console.WriteLine(same ? "  VERIFIED: yes" : "  VERIFIED: NO (content differs)");

                string decodeError;
                BusinessCard back = BusinessCard.Decode(check, out decodeError);
                if (back == null)
                {
                    Console.WriteLine("  DECODE FAILED: " + decodeError);
                }
                else
                {
                    Console.WriteLine("  decoded : " + back.Summary());
                    bool ok = back.Name == bc.Name && back.Phone == bc.Phone
                           && back.Email == bc.Email && back.Link == bc.Link;
                    Console.WriteLine(ok ? "  ROUND TRIP: ok" : "  ROUND TRIP: FAILED");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex);
            }
            finally
            {
                pn.Dispose();
            }
        }

        /// <summary>
        /// Reads the business card back from the card.
        /// Usage: ReadCard COM4 115200
        /// </summary>
        public static void ReadCard(string port, int baud)
        {
            Pn532 pn = new Pn532();
            pn.LogLine += delegate(string s) { Console.WriteLine("    " + s); };

            Console.WriteLine("=== NFC Reader business card read ===");
            Console.WriteLine("port={0} baud={1}", port, baud);

            try { pn.Open(port, baud); }
            catch (Exception ex) { Console.WriteLine("OPEN FAILED: " + ex.Message); return; }

            try
            {
                pn.WakeUp();
                pn.GetFirmwareVersion();
                pn.ConfigureSam();

                CardReader reader = new CardReader(pn);
                CardInfo card = null;
                for (int i = 0; i < 40 && card == null; i++)
                {
                    try { card = reader.PollA(); }
                    catch (Pn532Exception) { }
                    if (card == null) Thread.Sleep(300);
                }
                if (card == null) { Console.WriteLine("ERROR: no card detected."); return; }

                Console.WriteLine("  card    : " + card.TypeName + "  UID " + Hex(card.Uid));

                int capacity = (card.LastWritablePage - card.FirstWritablePage + 1) * 4;
                byte[] data;
                string error;
                if (!reader.ReadUltralightBytes(card, BusinessCard.StartPage, capacity, out data, out error))
                {
                    Console.WriteLine("  read failed: " + error);
                    return;
                }

                string decodeError;
                BusinessCard bc = BusinessCard.Decode(data, out decodeError);
                if (bc == null)
                {
                    Console.WriteLine("  " + decodeError);
                    Console.WriteLine("  raw     : " + Hex(data));
                    return;
                }

                Console.WriteLine("  name    : " + bc.Name);
                Console.WriteLine("  phone   : " + bc.Phone);
                Console.WriteLine("  email   : " + bc.Email);
                Console.WriteLine("  link    : " + bc.Link);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex);
            }
            finally
            {
                pn.Dispose();
            }
        }

        private static byte[] ParseHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            string clean = hex.Replace(" ", "").Replace(":", "").Replace("-", "");
            if (clean.Length == 0 || clean.Length % 2 != 0) return null;
            byte[] r = new byte[clean.Length / 2];
            for (int i = 0; i < r.Length; i++)
            {
                try { r[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16); }
                catch { return null; }
            }
            return r;
        }

        private static string Hex(byte[] data)
        {
            if (data == null) return "";
            string[] parts = new string[data.Length];
            for (int i = 0; i < data.Length; i++) parts[i] = data[i].ToString("X2");
            return string.Join(" ", parts);
        }

        private static string Ascii(byte[] data)
        {
            if (data == null) return "";
            char[] c = new char[data.Length];
            for (int i = 0; i < data.Length; i++) c[i] = (data[i] >= 32 && data[i] < 127) ? (char)data[i] : '.';
            return new string(c);
        }
    }
}
