using System;
using System.Collections.Generic;
using System.Text;

namespace NfcReader
{
    /// <summary>
    /// A small digital business card that is stored as an NDEF message on a
    /// MIFARE Ultralight / NTAG card.
    ///
    /// The message contains up to four records, each of which is self describing:
    ///
    ///   * a URI record with the business / social link  (the primary action)
    ///   * a text record with the name
    ///   * a URI record "tel:"      with the phone number
    ///   * a URI record "mailto:"  with the e-mail address
    ///
    /// A phone therefore offers "Open link", "Call" and "Send mail" directly
    /// after the card is tapped, and shows the name as text.
    ///
    /// On the card the message is wrapped in the NFC Forum Type 2 TLV block
    ///
    ///     03 | length | <NDEF message> | FE
    ///
    /// and stored in the user memory starting at page 6 - the same place the
    /// official wakdev "NFC Tools" application and the NFC Forum specification
    /// use for NTAG21x cards.
    /// </summary>
    public class BusinessCard
    {
        public string Name = "";
        public string Phone = "";
        public string Email = "";
        public string Link = "";

        /// <summary>Bytes used by the TLV block around the NDEF message (type + length + terminator).</summary>
        public const int ContainerOverhead = 3;

        /// <summary>Page on which the NDEF data starts on NTAG21x / Ultralight cards.</summary>
        public const int StartPage = 6;

        // NFC Forum URI prefix table (record type "U").
        private static readonly string[] UriPrefixes = new string[]
        {
            "", "http://www.", "https://www.", "http://", "https://",
            "tel:", "mailto:", "ftp://anonymous:anonymous@", "ftp://ftp.",
            "ftps://", "sftp://", "smb://", "nfs://", "ftp://", "dav://",
            "news:", "telnet://", "im:", "rtsp://", "urn:", "pop:", "sip:",
            "sips:", "tftp:", "btspp://", "btl2cap://", "btgoep://",
            "tcpobex://", "irdaobex://", "file://", "urn:epc:id:", "urn:epc:tag:",
            "urn:epc:pat:", "urn:epc:raw:", "urn:epc:", "urn:nfc:"
        };

        private const byte TlvNdefMessage = 0x03;
        private const byte TlvTerminator = 0xFE;
        private const byte TlvLockControl = 0x01;

        // ------------------------------------------------------------------ encoding

        /// <summary>The raw NDEF message (without the TLV wrapper).</summary>
        public byte[] EncodeMessage()
        {
            List<byte[]> records = new List<byte[]>();

            if (!string.IsNullOrEmpty(Link)) records.Add(UriRecord(Link));
            if (!string.IsNullOrEmpty(Name)) records.Add(TextRecord(Name));
            if (!string.IsNullOrEmpty(Phone)) records.Add(UriRecord("tel:" + Phone));
            if (!string.IsNullOrEmpty(Email)) records.Add(UriRecord("mailto:" + Email));

            List<byte> all = new List<byte>();
            for (int i = 0; i < records.Count; i++)
            {
                byte[] rec = records[i];
                if (i == 0) rec[0] |= 0x80;                    // MB - message begin
                if (i == records.Count - 1) rec[0] |= 0x40;   // ME - message end
                all.AddRange(rec);
            }
            return all.ToArray();
        }

        /// <summary>The bytes that are written to the card (TLV block).</summary>
        public byte[] EncodeCardData()
        {
            byte[] msg = EncodeMessage();

            List<byte> data = new List<byte>();
            data.Add(TlvNdefMessage);
            if (msg.Length <= 255)
            {
                data.Add((byte)msg.Length);
            }
            else
            {
                data.Add(0xFF);
                data.Add((byte)(msg.Length >> 16));
                data.Add((byte)(msg.Length >> 8));
                data.Add((byte)msg.Length);
            }
            data.AddRange(msg);
            data.Add(TlvTerminator);
            return data.ToArray();
        }

        /// <summary>Number of bytes the card data occupies.</summary>
        public int UsedBytes { get { return EncodeCardData().Length; } }

        /// <summary>Human readable summary of the stored fields.</summary>
        public string Summary()
        {
            List<string> parts = new List<string>();
            if (!string.IsNullOrEmpty(Name)) parts.Add(Name);
            if (!string.IsNullOrEmpty(Phone)) parts.Add(Phone);
            if (!string.IsNullOrEmpty(Email)) parts.Add(Email);
            if (!string.IsNullOrEmpty(Link)) parts.Add(Link);
            return string.Join("  |  ", parts.ToArray());
        }

        private static byte[] TextRecord(string text)
        {
            byte[] txt = Encoding.UTF8.GetBytes(text);

            List<byte> payload = new List<byte>();
            payload.Add(0x02);                     // status: UTF-8, language code length 2
            payload.Add((byte)'e');
            payload.Add((byte)'n');
            payload.AddRange(txt);

            return BuildRecord(0x01, "T", payload.ToArray());
        }

        private static byte[] UriRecord(string uri)
        {
            int prefix = 0;
            string rest = uri;

            for (int i = 1; i < UriPrefixes.Length; i++)
            {
                string p = UriPrefixes[i];
                if (p.Length > 0 && uri.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    prefix = i;
                    rest = uri.Substring(p.Length);
                    break;
                }
            }

            List<byte> payload = new List<byte>();
            payload.Add((byte)prefix);
            payload.AddRange(Encoding.UTF8.GetBytes(rest));

            return BuildRecord(0x01, "U", payload.ToArray());
        }

        private static byte[] BuildRecord(byte tnf, string type, byte[] payload)
        {
            byte[] typeBytes = Encoding.UTF8.GetBytes(type);

            List<byte> rec = new List<byte>();
            byte flags = (byte)(tnf & 0x0F);
            if (payload.Length <= 255) flags |= 0x10;        // SR - short record
            rec.Add(flags);
            rec.Add((byte)typeBytes.Length);
            if (payload.Length <= 255)
            {
                rec.Add((byte)payload.Length);
            }
            else
            {
                rec.Add(0);
                rec.Add((byte)(payload.Length >> 8));
                rec.Add((byte)payload.Length);
            }
            rec.Add(0);                                      // ID length
            rec.AddRange(typeBytes);
            rec.AddRange(payload);
            return rec.ToArray();
        }

        // ------------------------------------------------------------------ decoding

        /// <summary>
        /// Reads a business card back from the raw card data (the bytes starting
        /// at page 6). Returns null when the card does not contain an NDEF message.
        /// </summary>
        public static BusinessCard Decode(byte[] cardData, out string error)
        {
            error = null;
            BusinessCard bc = new BusinessCard();

            if (cardData == null || cardData.Length < 4)
            {
                error = "The card does not contain any business card data.";
                return null;
            }

            int p = 0;

            // skip an optional Lock Control TLV
            while (p + 1 < cardData.Length && cardData[p] == TlvLockControl)
            {
                int len = cardData[p + 1];
                p += 2 + len;
                if (p >= cardData.Length) break;
            }

            if (p >= cardData.Length || cardData[p] != TlvNdefMessage)
            {
                error = "The card does not contain an NDEF message.";
                return null;
            }
            p++;

            if (p >= cardData.Length) { error = "Truncated NDEF length."; return null; }
            int msgLen;
            if (cardData[p] == 0xFF)
            {
                if (p + 3 > cardData.Length) { error = "Truncated NDEF length."; return null; }
                msgLen = (cardData[p + 1] << 16) | (cardData[p + 2] << 8) | cardData[p + 3];
                p += 4;
            }
            else
            {
                msgLen = cardData[p];
                p++;
            }

            if (msgLen <= 0 || p + msgLen > cardData.Length)
            {
                error = "The NDEF message on the card is truncated.";
                return null;
            }

            byte[] msg = new byte[msgLen];
            Array.Copy(cardData, p, msg, 0, msgLen);

            int r = 0;
            List<string> texts = new List<string>();
            while (r + 3 <= msg.Length)
            {
                byte flags = msg[r++];
                int typeLen = msg[r++];
                int payloadLen;
                if ((flags & 0x10) != 0)
                {
                    if (r >= msg.Length) break;
                    payloadLen = msg[r++];
                }
                else
                {
                    if (r + 3 > msg.Length) break;
                    payloadLen = (msg[r] << 16) | (msg[r + 1] << 8) | msg[r + 2];
                    r += 3;
                }
                if (r >= msg.Length) break;
                int idLen = msg[r++];
                if (r + typeLen + idLen + payloadLen > msg.Length) break;

                string type = Encoding.UTF8.GetString(msg, r, typeLen);
                r += typeLen;
                r += idLen;

                byte[] payload = new byte[payloadLen];
                Array.Copy(msg, r, payload, 0, payloadLen);
                r += payloadLen;

                if (type == "T")
                {
                    if (payload.Length >= 1)
                    {
                        int langLen = payload[0] & 0x3F;
                        int textStart = 1 + langLen;
                        if (textStart <= payload.Length)
                        {
                            texts.Add(Encoding.UTF8.GetString(payload, textStart, payload.Length - textStart));
                        }
                    }
                }
                else if (type == "U" && payload.Length >= 1)
                {
                    int prefix = payload[0];
                    string rest = payload.Length > 1 ? Encoding.UTF8.GetString(payload, 1, payload.Length - 1) : "";
                    string full = (prefix >= 0 && prefix < UriPrefixes.Length ? UriPrefixes[prefix] : "") + rest;

                    if (full.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
                        bc.Phone = full.Substring(4);
                    else if (full.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                        bc.Email = full.Substring(7);
                    else
                        bc.Link = full;
                }
            }

            if (texts.Count > 0) bc.Name = texts[0];
            if (texts.Count > 1 && string.IsNullOrEmpty(bc.Phone)) bc.Phone = texts[1];

            return bc;
        }
    }
}
