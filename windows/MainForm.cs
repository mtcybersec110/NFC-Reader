using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NfcReader
{
    public class MainForm : Form
    {
        // ----- controls
        private ComboBox _cmbPort;
        private ComboBox _cmbBaud;
        private Button _btnRefresh;
        private Button _btnConnect;
        private Label _lblStatus;
        private Label _lblType;
        private Label _lblUid;
        private Label _lblAtqa;
        private Label _lblSak;
        private Label _lblProto;
        private Label _lblFw;
        private ListView _lvBlocks;
        private TextBox _txtLog;
        private TextBox _txtKeyA;
        private TextBox _txtKeyB;
        private Button _btnRead;
        private Button _btnSave;
        private Button _btnClear;
        private Button _btnCopyUid;
        private CheckBox _chkAutoRead;

        // ----- write controls
        private NumericUpDown _numPage;
        private TextBox _txtWriteData;
        private TextBox _txtWritePwd;
        private CheckBox _chkArmWrite;
        private Button _btnWrite;
        private Button _btnWrite4;
        private Button _btnLoadFromList;
        private Label _lblWriteInfo;
        private Label _lblWriteCurrent;

        // ----- business card controls
        private TextBox _txtCardName;
        private TextBox _txtCardPhone;
        private TextBox _txtCardEmail;
        private TextBox _txtCardLink;
        private CheckBox _chkCardClear;
        private Label _lblCardInfo;
        private Label _lblCardStatus;

        // ----- state
        private Pn532 _pn;
        private CardReader _reader;
        private Thread _worker;
        private volatile bool _running;
        private volatile int _readRequested;
        private volatile int _cardReadRequested;
        private volatile BusinessCard _cardWriteRequest;
        private CardInfo _current;
        private readonly List<byte[]> _blocks = new List<byte[]>();
        private readonly Dictionary<int, byte[]> _blockMap = new Dictionary<int, byte[]>();
        private readonly Queue<WriteRequest> _writeQueue = new Queue<WriteRequest>();
        private System.Windows.Forms.Timer _portTimer;
        private string _logFilePath;
        private StreamWriter _logWriter;

        private class WriteRequest
        {
            public int Page;
            public byte[] Data;
            public byte[] Password;
            public bool MultiPage;
        }

        public MainForm()
        {
            BuildUi();
            LoadSettings();
            RefreshPorts();
            SetStatus("Not connected.");
        }

        // ------------------------------------------------------------------ UI

        private void BuildUi()
        {
            Text = "NFC/RFID Reader  -  PN532 / PCR532";
            ClientSize = new Size(1020, 690);
            MinimumSize = new Size(940, 610);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9F);

            // --- top connection bar
            var lblPort = new Label { Text = "Port:", Location = new Point(12, 18), AutoSize = true };
            _cmbPort = new ComboBox { Location = new Point(52, 15), Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };

            var lblBaud = new Label { Text = "Baud:", Location = new Point(204, 18), AutoSize = true };
            _cmbBaud = new ComboBox { Location = new Point(244, 15), Width = 100, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbBaud.Items.AddRange(new object[] { "115200", "57600", "38400", "230400", "9600" });

            _btnRefresh = new Button { Text = "Refresh", Location = new Point(350, 14), Width = 78 };
            _btnRefresh.Click += delegate { RefreshPorts(); };

            _btnConnect = new Button { Text = "Connect", Location = new Point(436, 14), Width = 92 };
            _btnConnect.Click += delegate { ToggleConnection(); };

            _lblStatus = new Label { Text = "", Location = new Point(538, 18), AutoSize = true, ForeColor = Color.DarkGreen };

            var lblKeyA = new Label { Text = "Key A:", Location = new Point(12, 50), AutoSize = true };
            _txtKeyA = new TextBox { Location = new Point(58, 47), Width = 132, Text = "FFFFFFFFFFFF" };

            var lblKeyB = new Label { Text = "Key B:", Location = new Point(200, 50), AutoSize = true };
            _txtKeyB = new TextBox { Location = new Point(246, 47), Width = 132, Text = "FFFFFFFFFFFF" };

            _chkAutoRead = new CheckBox { Text = "Auto-read card data", Location = new Point(392, 48), Width = 165, Checked = true };

            // --- card info
            var grpCard = new GroupBox { Text = "Card", Location = new Point(12, 82), Size = new Size(470, 128) };
            _lblType = MakeField(grpCard, "Type:", 15, 28, 210);
            _lblProto = MakeField(grpCard, "Protocol:", 15, 50, 210);
            _lblUid = MakeField(grpCard, "UID:", 15, 72, 320);
            _lblAtqa = MakeField(grpCard, "ATQA:", 258, 28, 120);
            _lblSak = MakeField(grpCard, "SAK:", 258, 50, 120);
            _lblFw = MakeField(grpCard, "Reader:", 258, 72, 200);

            // --- tabs: read / write
            var tabs = new TabControl { Location = new Point(12, 218), Size = new Size(470, 420) };

            var tabRead = new TabPage("Read");
            var tabWrite = new TabPage("Write");

            // ----- READ tab
            _btnRead = new Button { Text = "Read card", Location = new Point(8, 8), Width = 100, Height = 28 };
            _btnRead.Click += delegate { _readRequested = 1; };
            _btnSave = new Button { Text = "Save dump", Location = new Point(112, 8), Width = 100, Height = 28 };
            _btnSave.Click += delegate { SaveDump(); };
            _btnClear = new Button { Text = "Clear", Location = new Point(216, 8), Width = 72, Height = 28 };
            _btnClear.Click += delegate { ClearBlocks(); };
            _btnCopyUid = new Button { Text = "Copy UID", Location = new Point(292, 8), Width = 88, Height = 28 };
            _btnCopyUid.Click += delegate { CopyUid(); };
            var btnDriver = new Button { Text = "USB driver help...", Location = new Point(384, 8), Width = 78, Height = 28 };
            btnDriver.Click += delegate { ShowDriverHelp(); };

            _lvBlocks = new ListView
            {
                Location = new Point(8, 44),
                Size = new Size(446, 334),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                Font = new Font("Consolas", 9F)
            };
            _lvBlocks.Columns.Add("#", 48);
            _lvBlocks.Columns.Add("Data", 286);
            _lvBlocks.Columns.Add("ASCII", 108);

            tabRead.Controls.Add(_lvBlocks);
            tabRead.Controls.Add(_btnRead);
            tabRead.Controls.Add(_btnSave);
            tabRead.Controls.Add(_btnClear);
            tabRead.Controls.Add(_btnCopyUid);
            tabRead.Controls.Add(btnDriver);

            // ----- WRITE tab
            var lblTarget = new Label { Text = "Target page/block:", Location = new Point(10, 12), AutoSize = true };
            _numPage = new NumericUpDown { Location = new Point(118, 9), Width = 62, Minimum = 0, Maximum = 255, Value = 6 };
            _numPage.ValueChanged += delegate { UpdateWriteInfo(); };

            var lblData = new Label { Text = "New data (hex):", Location = new Point(10, 44), AutoSize = true };
            _txtWriteData = new TextBox { Location = new Point(118, 41), Width = 320, Text = "00000000" };
            _txtWriteData.TextChanged += delegate { UpdateWriteInfo(); };

            var lblPwd = new Label { Text = "NTAG password:", Location = new Point(10, 76), AutoSize = true };
            _txtWritePwd = new TextBox { Location = new Point(118, 73), Width = 120, Text = "" };
            var lblPwdHint = new Label
            {
                Text = "optional, 4 bytes hex",
                Location = new Point(244, 76),
                AutoSize = true,
                ForeColor = Color.Gray
            };

            _chkArmWrite = new CheckBox { Text = "Arm write mode", Location = new Point(10, 104), Width = 140 };
            _chkArmWrite.CheckedChanged += delegate { UpdateWriteInfo(); };

            _btnWrite = new Button { Text = "Write 1 page", Location = new Point(10, 136), Width = 116, Height = 32 };
            _btnWrite.Click += delegate { StartWrite(false); };
            _btnWrite4 = new Button { Text = "Write 4 pages", Location = new Point(132, 136), Width = 116, Height = 32 };
            _btnWrite4.Click += delegate { StartWrite(true); };
            _btnLoadFromList = new Button { Text = "Load from list", Location = new Point(254, 136), Width = 110, Height = 32 };
            _btnLoadFromList.Click += delegate { LoadFromList(); };

            _lblWriteInfo = new Label
            {
                Text = "",
                Location = new Point(10, 180),
                Size = new Size(438, 46),
                ForeColor = Color.DarkSlateGray
            };
            _lblWriteCurrent = new Label
            {
                Text = "",
                Location = new Point(10, 228),
                Size = new Size(438, 36),
                ForeColor = Color.DarkSlateGray
            };

            var lblGuard = new Label
            {
                Text = "UID / manufacturer pages (0-5) and the MIFARE Classic manufacturer block (0)\r\nare permanently protected and can never be written by this application.",
                Location = new Point(10, 266),
                Size = new Size(438, 44),
                ForeColor = Color.Firebrick
            };

            tabWrite.Controls.Add(lblTarget);
            tabWrite.Controls.Add(_numPage);
            tabWrite.Controls.Add(lblData);
            tabWrite.Controls.Add(_txtWriteData);
            tabWrite.Controls.Add(lblPwd);
            tabWrite.Controls.Add(_txtWritePwd);
            tabWrite.Controls.Add(lblPwdHint);
            tabWrite.Controls.Add(_chkArmWrite);
            tabWrite.Controls.Add(_btnWrite);
            tabWrite.Controls.Add(_btnWrite4);
            tabWrite.Controls.Add(_btnLoadFromList);
            tabWrite.Controls.Add(_lblWriteInfo);
            tabWrite.Controls.Add(_lblWriteCurrent);
            tabWrite.Controls.Add(lblGuard);

            tabs.TabPages.Add(tabRead);
            tabs.TabPages.Add(tabWrite);
            tabs.TabPages.Add(BuildBusinessCardTab());

            // --- log
            var grpLog = new GroupBox { Text = "Protocol log", Location = new Point(494, 82), Size = new Size(502, 556) };
            _txtLog = new TextBox
            {
                Location = new Point(12, 26),
                Size = new Size(476, 514),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5F),
                BackColor = Color.White
            };
            grpLog.Controls.Add(_txtLog);

            // --- status bar
            var sb = new StatusStrip();
            sb.Items.Add(new ToolStripStatusLabel("NFC Reader - read / write (protected areas are never written)"));
            Controls.Add(sb);

            Controls.Add(lblPort); Controls.Add(_cmbPort); Controls.Add(lblBaud); Controls.Add(_cmbBaud);
            Controls.Add(_btnRefresh); Controls.Add(_btnConnect); Controls.Add(_lblStatus);
            Controls.Add(lblKeyA); Controls.Add(_txtKeyA); Controls.Add(lblKeyB); Controls.Add(_txtKeyB);
            Controls.Add(_chkAutoRead);
            Controls.Add(grpCard);
            Controls.Add(tabs);
            Controls.Add(grpLog);

            FormClosing += delegate { StopWorker(); if (_logWriter != null) { try { _logWriter.Dispose(); } catch { } _logWriter = null; } };

            _portTimer = new System.Windows.Forms.Timer();
            _portTimer.Interval = 3000;
            _portTimer.Tick += delegate { if (!_running) RefreshPortsQuiet(); };
            _portTimer.Start();

            UpdateWriteInfo();
        }

        private static Label MakeField(Control parent, string caption, int x, int y, int width)
        {
            var cap = new Label { Text = caption, Location = new Point(x, y), AutoSize = true, ForeColor = Color.Gray };
            var val = new Label { Text = "-", Location = new Point(x + 70, y), Width = width, AutoSize = false };
            parent.Controls.Add(cap);
            parent.Controls.Add(val);
            return val;
        }

        // ------------------------------------------------------------------ business card tab

        private TabPage BuildBusinessCardTab()
        {
            TabPage tab = new TabPage("Business card");
            tab.Padding = new Padding(8);

            var lblTitle = new Label
            {
                Text = "Store your contact details on the card as an NDEF message.",
                Location = new Point(10, 10),
                Size = new Size(430, 20),
                ForeColor = Color.DarkSlateGray
            };

            var lblName = new Label { Text = "Name:", Location = new Point(12, 44), AutoSize = true };
            _txtCardName = new TextBox { Location = new Point(92, 41), Width = 340 };
            _txtCardName.TextChanged += delegate { UpdateCardInfo(); };

            var lblPhone = new Label { Text = "Phone:", Location = new Point(12, 74), AutoSize = true };
            _txtCardPhone = new TextBox { Location = new Point(92, 71), Width = 340 };
            _txtCardPhone.TextChanged += delegate { UpdateCardInfo(); };

            var lblEmail = new Label { Text = "E-mail:", Location = new Point(12, 104), AutoSize = true };
            _txtCardEmail = new TextBox { Location = new Point(92, 101), Width = 340 };
            _txtCardEmail.TextChanged += delegate { UpdateCardInfo(); };

            var lblLink = new Label { Text = "Link:", Location = new Point(12, 134), AutoSize = true };
            _txtCardLink = new TextBox { Location = new Point(92, 131), Width = 340 };
            _txtCardLink.TextChanged += delegate { UpdateCardInfo(); };

            var lblPhoneHint = new Label
            {
                Text = "international format, e.g. +491701234567",
                Location = new Point(12, 153),
                AutoSize = true,
                ForeColor = Color.Gray
            };
            var lblLinkHint = new Label
            {
                Text = "https://your-page.example  (opened when the card is tapped)",
                Location = new Point(12, 169),
                AutoSize = true,
                ForeColor = Color.Gray
            };

            _chkCardClear = new CheckBox
            {
                Text = "Clear the rest of the user memory",
                Location = new Point(12, 194),
                Width = 260,
                Checked = true
            };
            _chkCardClear.CheckedChanged += delegate { UpdateCardInfo(); };

            var btnWriteCard = new Button { Text = "Write business card", Location = new Point(12, 220), Width = 150, Height = 32 };
            btnWriteCard.Click += delegate { StartBusinessCardWrite(); };

            var btnReadCard = new Button { Text = "Read from card", Location = new Point(168, 220), Width = 120, Height = 32 };
            btnReadCard.Click += delegate { _cardReadRequested = 1; };

            var btnClearCard = new Button { Text = "Clear form", Location = new Point(294, 220), Width = 100, Height = 32 };
            btnClearCard.Click += delegate { ClearBusinessCardForm(); };

            _lblCardInfo = new Label
            {
                Text = "",
                Location = new Point(12, 266),
                Size = new Size(430, 44),
                ForeColor = Color.DarkSlateGray
            };
            _lblCardStatus = new Label
            {
                Text = "",
                Location = new Point(12, 312),
                Size = new Size(430, 40),
                ForeColor = Color.DarkSlateGray
            };

            var lblHow = new Label
            {
                Text = "The card keeps the data as an NFC Forum NDEF message in page 6 and following.\r\n" +
                       "A phone that taps the card shows the name and offers to call, to write a\r\n" +
                       "mail and to open the link. Pages 0-5 (UID, manufacturer, access config)\r\n" +
                       "are never touched.",
                Location = new Point(12, 356),
                Size = new Size(430, 52),
                ForeColor = Color.Gray
            };

            tab.Controls.Add(lblTitle);
            tab.Controls.Add(lblName); tab.Controls.Add(_txtCardName);
            tab.Controls.Add(lblPhone); tab.Controls.Add(_txtCardPhone);
            tab.Controls.Add(lblEmail); tab.Controls.Add(_txtCardEmail);
            tab.Controls.Add(lblLink); tab.Controls.Add(_txtCardLink);
            tab.Controls.Add(lblPhoneHint);
            tab.Controls.Add(lblLinkHint);
            tab.Controls.Add(_chkCardClear);
            tab.Controls.Add(btnWriteCard); tab.Controls.Add(btnReadCard); tab.Controls.Add(btnClearCard);
            tab.Controls.Add(_lblCardInfo);
            tab.Controls.Add(_lblCardStatus);
            tab.Controls.Add(lblHow);

            UpdateCardInfo();
            return tab;
        }

        private void ClearBusinessCardForm()
        {
            _txtCardName.Text = "";
            _txtCardPhone.Text = "";
            _txtCardEmail.Text = "";
            _txtCardLink.Text = "";
            UpdateCardInfo();
        }

        private BusinessCard CurrentBusinessCard()
        {
            BusinessCard bc = new BusinessCard();
            bc.Name = _txtCardName.Text.Trim();
            bc.Phone = _txtCardPhone.Text.Trim();
            bc.Email = _txtCardEmail.Text.Trim();
            bc.Link = _txtCardLink.Text.Trim();
            return bc;
        }

        private int CardCapacityBytes()
        {
            if (_current == null) return 0;
            if (!_current.IsUltralight) return 0;
            int pages = _current.LastWritablePage - _current.FirstWritablePage + 1;
            if (pages < 0) pages = 0;
            return pages * 4;
        }

        private void UpdateCardInfo()
        {
            if (_lblCardInfo == null) return;

            BusinessCard bc = CurrentBusinessCard();
            int used = bc.UsedBytes;
            int capacity = CardCapacityBytes();

            if (_current == null)
            {
                _lblCardInfo.Text = "No card detected - the values are only stored when a card is present.";
                _lblCardInfo.ForeColor = Color.Gray;
                return;
            }
            if (!_current.IsUltralight)
            {
                _lblCardInfo.Text = "The business card needs a MIFARE Ultralight / NTAG card.";
                _lblCardInfo.ForeColor = Color.Firebrick;
                return;
            }

            string text = "Message: " + used + " bytes" + (capacity > 0 ? " of " + capacity + " available" : "");
            if (capacity > 0)
            {
                text += "  (" + (capacity - used) + " bytes left)";
                if (used > capacity) text += "\r\nTOO BIG - shorten the text.";
            }
            _lblCardInfo.Text = text;
            _lblCardInfo.ForeColor = used > capacity ? Color.Firebrick : Color.DarkSlateGray;
        }

        private void StartBusinessCardWrite()
        {
            if (_current == null) { MessageBox.Show("No card detected.", "NFC Reader"); return; }
            if (!_current.IsUltralight) { MessageBox.Show("The business card needs a MIFARE Ultralight / NTAG card.", "NFC Reader"); return; }

            BusinessCard bc = CurrentBusinessCard();
            if (bc.Name == "" && bc.Phone == "" && bc.Email == "" && bc.Link == "")
            {
                MessageBox.Show("Please fill in at least one field.", "NFC Reader");
                return;
            }

            byte[] data = bc.EncodeCardData();
            int capacity = CardCapacityBytes();
            if (capacity > 0 && data.Length > capacity)
            {
                MessageBox.Show("The business card needs " + data.Length + " bytes but the card only has " +
                                capacity + " bytes of user memory.\r\n\r\nShorten one of the fields.",
                                "NFC Reader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult answer = MessageBox.Show(
                "Write the business card to " + Hex(_current.Uid) + "?\r\n\r\n" +
                bc.Summary() + "\r\n\r\n" +
                data.Length + " bytes are written to page " + BusinessCard.StartPage + " and following.",
                "Confirm write", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (answer != DialogResult.Yes) return;

            _cardWriteRequest = bc;
        }

        private void ProcessBusinessCardWrite(CardInfo card)
        {
            BusinessCard bc = _cardWriteRequest;
            _cardWriteRequest = null;
            if (bc == null) return;

            if (card == null)
            {
                Log("business card: no card on the reader");
                SetBusinessCardStatus("Write failed: no card on the reader.");
                return;
            }

            byte[] data = bc.EncodeCardData();
            int capacity = CardCapacityBytes();

            // optionally erase the rest of the user memory
            if (_chkCardClear.Checked && capacity > data.Length)
            {
                byte[] padded = new byte[capacity];
                Array.Copy(data, padded, data.Length);
                data = padded;
            }

            string error;
            if (!_reader.WriteUltralightBytes(card, BusinessCard.StartPage, data, null, out error))
            {
                Log("business card write FAILED: " + error);
                SetBusinessCardStatus("Write failed: " + error);
                return;
            }

            // read back and verify
            byte[] check;
            if (!_reader.ReadUltralightBytes(card, BusinessCard.StartPage, bc.UsedBytes, out check, out error))
            {
                Log("business card: write OK but read back failed: " + error);
                SetBusinessCardStatus("Written, but the card could not be read back.");
                return;
            }

            for (int i = 0; i < check.Length; i++)
            {
                if (check[i] != data[i])
                {
                    Log("business card: verification failed at byte " + i);
                    SetBusinessCardStatus("Write verification failed at byte " + i + ".");
                    return;
                }
            }

            Log("business card written and verified (" + bc.UsedBytes + " bytes)");
            SetBusinessCardStatus("Business card written and verified (" + bc.UsedBytes + " bytes).");
            SetStatus("Business card written to " + Hex(card.Uid));
        }

        private void ProcessBusinessCardRead(CardInfo card)
        {
            if (card == null)
            {
                SetBusinessCardStatus("No card on the reader.");
                return;
            }
            if (!_current.IsUltralight)
            {
                SetBusinessCardStatus("The business card needs a MIFARE Ultralight / NTAG card.");
                return;
            }

            int capacity = CardCapacityBytes();
            if (capacity <= 0) return;

            byte[] data;
            string error;
            if (!_reader.ReadUltralightBytes(card, BusinessCard.StartPage, capacity, out data, out error))
            {
                Log("business card read failed: " + error);
                SetBusinessCardStatus("Read failed: " + error);
                return;
            }

            string decodeError;
            BusinessCard bc = BusinessCard.Decode(data, out decodeError);
            if (bc == null)
            {
                Log("business card: " + decodeError);
                SetBusinessCardStatus(decodeError);
                return;
            }

            _txtCardName.Text = bc.Name;
            _txtCardPhone.Text = bc.Phone;
            _txtCardEmail.Text = bc.Email;
            _txtCardLink.Text = bc.Link;
            UpdateCardInfo();

            Log("business card read: " + bc.Summary());
            SetBusinessCardStatus("Business card read from the card.");
        }

        private void SetBusinessCardStatus(string text)
        {
            if (_lblCardStatus == null) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetBusinessCardStatus), text); return; }
            _lblCardStatus.Text = text;
        }

        /// <summary>True when the card currently holds a business card (an NDEF message).</summary>
        private bool CardHasBusinessCard()
        {
            if (_current == null || !_current.IsUltralight) return false;
            if (!_blockMap.ContainsKey(BusinessCard.StartPage)) return false;

            byte[] first = _blockMap[BusinessCard.StartPage];
            if (first.Length < 4) return false;
            if (first[0] != 0x03) return false;          // no NDEF Message TLV
            return first[1] > 0;                          // length must be plausible
        }

        // ------------------------------------------------------------------ settings

        private string SettingsPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NFCReader");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.ini");
            }
        }

        private void SaveSettings()
        {
            try
            {
                File.WriteAllLines(SettingsPath, new string[] {
                    "port=" + _cmbPort.Text,
                    "baud=" + _cmbBaud.Text,
                    "keyA=" + _txtKeyA.Text,
                    "keyB=" + _txtKeyB.Text
                });
            }
            catch { }
        }

        private void LoadSettings()
        {
            try
            {
                foreach (string line in File.ReadAllLines(SettingsPath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    string v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "port": _cmbPort.Text = v; break;
                        case "baud": if (_cmbBaud.Items.Contains(v)) _cmbBaud.Text = v; break;
                        case "keyA": _txtKeyA.Text = v; break;
                        case "keyB": _txtKeyB.Text = v; break;
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ helpers

        private void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), text); return; }
            _lblStatus.Text = text;
        }

        private void Log(string text)
        {
            if (_txtLog == null) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), text); return; }
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text;
            _txtLog.AppendText(line + Environment.NewLine);
            if (_txtLog.TextLength > 200000) _txtLog.Clear();

            if (_logWriter != null)
            {
                try { _logWriter.WriteLine(line); _logWriter.Flush(); } catch { }
            }
        }

        /// <summary>Optional path for a plain-text protocol log (troubleshooting).</summary>
        public string LogFilePath
        {
            get { return _logFilePath; }
            set
            {
                _logFilePath = value;
                try
                {
                    if (_logWriter != null) { _logWriter.Dispose(); _logWriter = null; }
                    if (!string.IsNullOrEmpty(value))
                    {
                        string dir = Path.GetDirectoryName(Path.GetFullPath(value));
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        _logWriter = new StreamWriter(value, true, Encoding.UTF8);
                    }
                }
                catch { _logWriter = null; }
            }
        }

        private void RefreshPorts()
        {
            string selected = _cmbPort.Text;
            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports);
            _cmbPort.Items.Clear();
            foreach (string p in ports) _cmbPort.Items.Add(p);
            if (_cmbPort.Items.Count == 0) _cmbPort.Items.Add("(no ports)");
            if (selected != null && _cmbPort.Items.Contains(selected)) _cmbPort.SelectedItem = selected;
            else if (_cmbPort.Items.Count > 0) _cmbPort.SelectedIndex = 0;
        }

        private void RefreshPortsQuiet()
        {
            string selected = _cmbPort.Text;
            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports);
            if (ports.Length == _cmbPort.Items.Count)
            {
                bool same = true;
                for (int i = 0; i < ports.Length; i++)
                    if (_cmbPort.Items[i].ToString() != ports[i]) { same = false; break; }
                if (same) return;
            }
            RefreshPorts();
        }

        // ------------------------------------------------------------------ connection

        /// <summary>Selects a port and connects (used by the --connect command line option).</summary>
        public void AutoConnect(string port, int baud)
        {
            _cmbPort.Text = port;
            _cmbBaud.Text = baud.ToString();
            ToggleConnection();
        }

        private void ToggleConnection()
        {
            if (_running) { StopWorker(); return; }

            string port = _cmbPort.Text;
            if (string.IsNullOrEmpty(port) || port.StartsWith("(")) { SetStatus("No serial port selected."); return; }
            int baud;
            if (!int.TryParse(_cmbBaud.Text, out baud)) baud = 115200;

            SaveSettings();

            _pn = new Pn532();
            _pn.LogLine += Log;
            try
            {
                _pn.Open(port, baud);
            }
            catch (Exception ex)
            {
                Log("open failed: " + ex.Message);
                SetStatus("Open failed: " + ex.Message);
                _pn.Dispose();
                _pn = null;
                return;
            }

            _reader = new CardReader(_pn);
            _running = true;
            _btnConnect.Text = "Disconnect";
            SetStatus("Connected on " + port);

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Start();
        }

        private void StopWorker()
        {
            _running = false;
            if (_pn != null)
            {
                try { _pn.Close(); } catch { }
            }
            if (_btnConnect != null)
            {
                if (InvokeRequired) { BeginInvoke(new Action(delegate { _btnConnect.Text = "Connect"; SetStatus("Disconnected."); })); }
                else { _btnConnect.Text = "Connect"; SetStatus("Disconnected."); }
            }
        }

        private void WorkerLoop()
        {
            try
            {
                Log("--- initialising PN532 ---");
                _pn.WakeUp();
                string fw = _pn.GetFirmwareVersion();
                Log("firmware: " + (fw ?? "no response"));
                if (fw == null)
                {
                    SetStatus("No PN532 response - check port/baud or the USB driver.");
                }
                else
                {
                    SetStatus("PN532 ready: " + fw);
                }
                if (_pn.ConfigureSam()) Log("SAM configured (normal mode)");

                string lastUid = null;
                while (_running)
                {
                    CardInfo card = null;
                    try
                    {
                        card = _reader.PollA();
                    }
                    catch (Pn532Exception ex)
                    {
                        // a timeout simply means "no card on the reader" - keep polling
                        Log("poll: " + ex.Message);
                        Thread.Sleep(300);
                        continue;
                    }
                    catch (Exception ex)
                    {
                        Log("poll error: " + ex.Message);
                        break;
                    }

                    if (card != null)
                    {
                        string uid = Hex(card.Uid);
                        if (uid != lastUid)
                        {
                            lastUid = uid;
                            ShowCard(card);
                            if (_chkAutoRead.Checked) _readRequested = 1;
                        }
                    }
                    else if (lastUid != null)
                    {
                        lastUid = null;
                        ClearBlocks();
                        if (InvokeRequired) BeginInvoke(new Action(delegate { _lblUid.Text = "- (no card)"; }));
                    }

                    if (_readRequested == 1 && card != null)
                    {
                        _readRequested = 0;
                        ReadCard(card);
                    }

                    if (_cardReadRequested == 1)
                    {
                        _cardReadRequested = 0;
                        ProcessBusinessCardRead(card);
                    }

                    if (_cardWriteRequest != null)
                    {
                        ProcessBusinessCardWrite(card);
                    }

                    ProcessWriteQueue(card);

                    Thread.Sleep(300);
                }
            }
            catch (Exception ex)
            {
                Log("worker stopped: " + ex.Message);
            }
            finally
            {
                _running = false;
            }
        }

        private void ShowCard(CardInfo card)
        {
            if (InvokeRequired) { BeginInvoke(new Action<CardInfo>(ShowCard), card); return; }
            _current = card;
            _lblType.Text = card.TypeName;
            _lblProto.Text = card.Protocol;
            _lblUid.Text = Hex(card.Uid);
            _lblAtqa.Text = Hex(card.Atqa);
            _lblSak.Text = "0x" + card.Sak.ToString("X2");
            _lblFw.Text = _pn == null ? "-" : (_pn.Firmware ?? _pn.PortName ?? "-");
            SetStatus("Card detected: " + Hex(card.Uid));
            UpdateWriteInfo();
            UpdateCardInfo();
        }

        private void ReadCard(CardInfo card)
        {
            if (InvokeRequired) { BeginInvoke(new Action<CardInfo>(ReadCard), card); return; }

            ClearBlocks();
            byte[] keyA = ParseKey(_txtKeyA.Text);
            byte[] keyB = ParseKey(_txtKeyB.Text);

            string unit = card.BlockSize == 4 ? "pages" : "blocks";
            SetStatus("Reading " + card.NumberOfBlocks + " " + unit + "...");

            Dictionary<int, byte[]> map = new Dictionary<int, byte[]>();
            string error;
            if (!_reader.ReadAll(card, map, out error))
            {
                Log("read failed: " + error);
                SetStatus("Read failed: " + error);
            }

            // The capability container tells us how many pages the card really has.
            // If it is bigger than the first pass covered, read again.
            CardReader.ApplyCapabilityContainer(card, map);
            if (card.NumberOfBlocks > map.Count)
            {
                Log("card reports " + card.NumberOfBlocks + " pages - reading the rest...");
                map.Clear();
                if (!_reader.ReadAll(card, map, out error)) Log("read failed: " + error);
                CardReader.ApplyCapabilityContainer(card, map);
            }

            for (int i = 0; i < card.NumberOfBlocks; i++)
            {
                if (!_running) return;
                byte[] data;
                if (!map.TryGetValue(i, out data)) break;
                AddBlock(i, data);
                if (i % 8 == 0) Application.DoEvents();
            }

            if (!card.CapabilityContainerValid)
            {
                Log("WARNING: the capability container is not a valid NTAG21x layout (" +
                    Hex(card.CapabilityContainer) + ") - using the safe NTAG213 limits.");
            }
            UpdateWriteInfo();
            UpdateCardInfo();

            SetStatus("Read complete: " + _blocks.Count + " " + unit + " from " + Hex(card.Uid));
        }

        private void AddBlock(int index, byte[] data)
        {
            ListViewItem item = new ListViewItem(index.ToString("00"));
            item.SubItems.Add(Hex(data));
            item.SubItems.Add(Ascii(data));
            _lvBlocks.Items.Add(item);
            _blocks.Add(data);
            _blockMap[index] = data;
        }

        private void ClearBlocks()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ClearBlocks)); return; }
            _lvBlocks.Items.Clear();
            _blocks.Clear();
            _blockMap.Clear();
        }

        private void CopyUid()
        {
            if (_current == null) { MessageBox.Show("No card detected.", "NFC Reader"); return; }
            string uid = Hex(_current.Uid);
            try { Clipboard.SetText(uid); SetStatus("UID copied: " + uid); }
            catch { MessageBox.Show(uid, "UID"); }
        }

        private void SaveDump()
        {
            if (_current == null || _blocks.Count == 0) { MessageBox.Show("Nothing to save yet.", "NFC Reader"); return; }
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dumps");
                Directory.CreateDirectory(dir);
                string name = Hex(_current.Uid).Replace(" ", "") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string path = Path.Combine(dir, name + ".dump");

                using (StreamWriter sw = new StreamWriter(path, false, Encoding.ASCII))
                {
                    sw.WriteLine("# NFC Reader dump");
                    sw.WriteLine("# UID      : " + Hex(_current.Uid));
                    sw.WriteLine("# Type     : " + _current.TypeName);
                    sw.WriteLine("# Protocol : " + _current.Protocol);
                    sw.WriteLine("# ATQA     : " + Hex(_current.Atqa));
                    sw.WriteLine("# SAK      : 0x" + _current.Sak.ToString("X2"));
                    sw.WriteLine("# Captured : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    sw.WriteLine();
                    foreach (KeyValuePair<int, byte[]> kv in _blockMap)
                    {
                        sw.WriteLine(kv.Key.ToString("00") + ": " + Hex(kv.Value) + "  |" + Ascii(kv.Value) + "|");
                    }
                }
                Log("dump saved: " + path);
                MessageBox.Show("Dump saved to:\n" + path, "NFC Reader");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not save dump: " + ex.Message, "NFC Reader");
            }
        }

        private void ShowDriverHelp()
        {
            MessageBox.Show(
                "This reader is a PN532 clone (PCR532) with an on-board USB CDC chip.\n\n" +
                "If the port does not appear in the list:\n" +
                "  1. Unplug and replug the reader, then press Refresh.\n" +
                "  2. This reader needs no extra driver - Windows already contains the\n" +
                "     CDC ACM driver (usbser.sys) it uses.\n" +
                "  3. For CH340/CH341 based clones run 'CH341SER.EXE' from the driver\n" +
                "     folder as Administrator (Windows may ask for the WCH signature).\n" +
                "  4. Check Device Manager > Ports (COM & LPT).",
                "USB driver", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ------------------------------------------------------------------ write UI

        private void UpdateWriteInfo()
        {
            if (_lblWriteInfo == null) return;

            string range = _current == null ? "no card" : _current.WritableRange;
            int page = (int)_numPage.Value;
            int expected = _current != null ? _current.BlockSize : 4;

            string pwd = _txtWritePwd.Text == null ? "" : _txtWritePwd.Text.Replace(" ", "");
            bool pwdOk = pwd.Length == 0 || (pwd.Length == 8 && IsHex(pwd));

            _lblWriteInfo.Text =
                "Card      : " + (_current == null ? "-" : _current.TypeName) + "\r\n" +
                "Writable  : " + range + "   |   expected data length: " + expected + " bytes";

            bool armed = _chkArmWrite.Checked;
            _btnWrite.Enabled = armed && _current != null;
            _btnWrite4.Enabled = armed && _current != null && _current.IsUltralight;

            byte[] current;
            if (_blockMap.TryGetValue(page, out current))
            {
                _lblWriteCurrent.Text = "Current content of " + _unitName() + " " + page + ": " + Hex(current);
            }
            else
            {
                _lblWriteCurrent.Text = "No content read for " + _unitName() + " " + page + " yet.";
            }

            if (_current != null && _current.IsUltralight)
            {
                if (_current.PasswordProtected)
                {
                    _lblWriteInfo.ForeColor = Color.Firebrick;
                    _lblWriteInfo.Text += "\r\nThis card is password protected (from page "
                        + _current.PasswordRequiredFromPage + ") - a NTAG password is required.";
                    if (!pwdOk)
                    {
                        _lblWriteInfo.Text += "\r\nThe password must be 4 bytes (8 hex digits).";
                    }
                    return;
                }
                _lblWriteInfo.Text += "\r\nNo password required for this card.";
            }

            if (_current != null && !_current.CapabilityContainerValid)
            {
                _lblWriteInfo.ForeColor = Color.Firebrick;
                _lblWriteInfo.Text += "\r\nWARNING: the capability container is damaged - the safe NTAG213 limits are used.";
                return;
            }

            if (!pwdOk)
            {
                _lblWriteInfo.ForeColor = Color.Firebrick;
                _lblWriteInfo.Text += "\r\nNTAG password must be 4 bytes (8 hex digits).";
            }
            else
            {
                _lblWriteInfo.ForeColor = Color.DarkSlateGray;
            }
        }

        private string _unitName()
        {
            if (_current == null) return "page";
            return _current.BlockSize == 4 ? "page" : "block";
        }

        private void LoadFromList()
        {
            if (_lvBlocks.SelectedItems.Count == 0) { MessageBox.Show("Select a row in the Read tab first.", "NFC Reader"); return; }
            ListViewItem it = _lvBlocks.SelectedItems[0];
            _numPage.Value = Convert.ToInt32(it.Text, 16);
            _txtWriteData.Text = it.SubItems[1].Text.Replace(" ", "");
            UpdateWriteInfo();
        }

        private void StartWrite(bool multi)
        {
            if (_current == null) { MessageBox.Show("No card detected.", "NFC Reader"); return; }
            if (!_chkArmWrite.Checked) { MessageBox.Show("Tick 'Arm write mode' first.", "NFC Reader"); return; }

            int page = (int)_numPage.Value;
            int expected = multi ? 16 : _current.BlockSize;

            byte[] data = ParseHexFlexible(_txtWriteData.Text);
            if (data == null) { MessageBox.Show("The data field is not valid hex.", "NFC Reader"); return; }
            if (data.Length != expected)
            {
                MessageBox.Show("Expected " + expected + " bytes (" + expected * 2 + " hex digits), got " + data.Length + ".",
                    "NFC Reader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            byte[] pwd = null;
            string pwdText = (_txtWritePwd.Text == null ? "" : _txtWritePwd.Text.Replace(" ", ""));
            if (pwdText.Length > 0)
            {
                pwd = ParseHexFlexible(pwdText);
                if (pwd == null || pwd.Length != 4)
                {
                    MessageBox.Show("The NTAG password must be exactly 4 bytes (8 hex digits).", "NFC Reader");
                    return;
                }
            }

            if (!_current.IsWritable(page))
            {
                MessageBox.Show("Page/block " + page + " is outside the writable area (" + _current.WritableRange + ").",
                    "NFC Reader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (multi && (page % 4 != 0 || !_current.IsWritable(page + 3)))
            {
                MessageBox.Show("A 4 page write must start on a page that is a multiple of 4 and stay inside " + _current.WritableRange + ".",
                    "NFC Reader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            byte[] old;
            string oldText = _blockMap.TryGetValue(page, out old) ? Hex(old) : "(not read)";

            string what = multi
                ? "pages " + page + " to " + (page + 3)
                : _unitName() + " " + page;

            string warning = "";
            if (CardHasBusinessCard() && page >= BusinessCard.StartPage)
            {
                warning = "\r\n\r\nWARNING: this page is inside the business card data - the write " +
                          "will destroy the business card on the card.";
            }

            DialogResult answer = MessageBox.Show(
                "Write to " + what + " of card " + Hex(_current.Uid) + "?\r\n\r\n" +
                "Current : " + oldText + "\r\n" +
                "New     : " + Hex(data) + "\r\n" +
                warning + "\r\n\r\n" +
                "This modifies the card permanently.",
                "Confirm write", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

            if (answer != DialogResult.Yes) return;

            WriteRequest req = new WriteRequest();
            req.Page = page;
            req.Data = data;
            req.Password = pwd;
            req.MultiPage = multi;

            lock (_writeQueue) { _writeQueue.Enqueue(req); }
            SetStatus("Write queued for " + what + "...");
        }

        private void ProcessWriteQueue(CardInfo card)
        {
            WriteRequest req = null;
            lock (_writeQueue)
            {
                if (_writeQueue.Count > 0) req = _writeQueue.Dequeue();
            }
            if (req == null) return;

            if (card == null)
            {
                Log("write: no card on the reader, request dropped");
                SetStatus("Write failed: no card on the reader.");
                return;
            }

            string error;
            bool ok;
            string unit = card.BlockSize == 4 ? "page" : "block";

            if (card.IsUltralight)
            {
                ok = req.MultiPage
                    ? _reader.WriteUltralightPages(card, req.Page, req.Data, req.Password, out error)
                    : _reader.WriteUltralightPage(card, req.Page, req.Data, req.Password, out error);
            }
            else
            {
                if (req.MultiPage)
                {
                    Log("write: 4 page write is only supported on Ultralight/NTAG cards");
                    ok = false; error = "4 page write is only supported on MIFARE Ultralight / NTAG cards.";
                }
                else
                {
                    ok = _reader.WriteClassicBlock(card, req.Page, req.Data,
                        ParseKey(_txtKeyA.Text), ParseKey(_txtKeyB.Text), out error);
                }
            }

            if (!ok)
            {
                Log("write FAILED: " + error);
                SetStatus("Write failed: " + error);
                return;
            }

            Log("write OK: " + unit + " " + req.Page + " = " + Hex(req.Data));

            // read back and verify
            byte[] check;
            string readError;
            if (_reader.ReadBlock(card, req.Page, ParseKey(_txtKeyA.Text), ParseKey(_txtKeyB.Text), out check, out readError))
            {
                Log("verify: " + Hex(check));
                if (check.Length >= req.Data.Length)
                {
                    bool same = true;
                    for (int i = 0; i < req.Data.Length; i++) if (check[i] != req.Data[i]) { same = false; break; }
                    if (same)
                    {
                        SetStatus("Write verified: " + unit + " " + req.Page + " = " + Hex(req.Data));
                        if (InvokeRequired) BeginInvoke(new Action(UpdateWriteInfo));
                        return;
                    }
                }
                SetStatus("Write done (verify mismatch): " + unit + " " + req.Page + " now " + Hex(check));
                return;
            }

            SetStatus("Write done (could not read back: " + readError + ")");
        }

        // ------------------------------------------------------------------ formatting

        private static string Hex(byte[] data)
        {
            if (data == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
            return sb.ToString();
        }

        private static string Ascii(byte[] data)
        {
            if (data == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (byte b in data)
                sb.Append((b >= 32 && b < 127) ? (char)b : '.');
            return sb.ToString();
        }

        private static bool IsHex(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        private static byte[] ParseKey(string hex)
        {
            byte[] b = ParseHexFlexible(hex);
            if (b == null || b.Length != 6) return null;
            return b;
        }

        private static byte[] ParseHexFlexible(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            string clean = hex.Replace(" ", "").Replace(":", "").Replace("-", "").Replace("\r", "").Replace("\n", "");
            if (clean.Length == 0 || clean.Length % 2 != 0) return null;
            if (!IsHex(clean)) return null;
            byte[] result = new byte[clean.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            return result;
        }
    }
}
