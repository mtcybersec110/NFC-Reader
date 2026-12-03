using System;
using System.Reflection;
using System.Windows.Forms;

// Product identity - the C# compiler turns these into the version resource
// of the executable. They make the file look like a normal, released
// application instead of an anonymous build.
[assembly: AssemblyTitle("NFC Reader")]
[assembly: AssemblyDescription("Reads and writes NFC/RFID cards with a PN532 / PCR532 reader.")]
[assembly: AssemblyCompany("NFC Reader")]
[assembly: AssemblyProduct("NFC Reader")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0.0")]

namespace NfcReader
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            // Console helpers ----------------------------------------------------
            if (args.Length > 0)
            {
                string mode = args[0].ToLowerInvariant();
                if (mode == "--selftest" || mode == "-t" || mode == "/selftest")
                {
                    string port = args.Length > 1 ? args[1] : "COM4";
                    int baud = 115200;
                    if (args.Length > 2) int.TryParse(args[2], out baud);
                    SelfTest.Run(port, baud);
                    return;
                }
                if (mode == "--writetest" || mode == "-w" || mode == "/writetest")
                {
                    // --writetest <port> <baud> <page> <hex> [password-hex]
                    string port = args.Length > 1 ? args[1] : "COM4";
                    int baud = 115200;
                    if (args.Length > 2) int.TryParse(args[2], out baud);
                    int page = 0;
                    if (args.Length > 3) int.TryParse(args[3], out page);
                    string hex = args.Length > 4 ? args[4] : "";
                    string password = args.Length > 5 ? args[5] : "";
                    SelfTest.WriteTest(port, baud, page, hex, password);
                    return;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            MainForm form = new MainForm();

            // Optional headless-friendly options:
            //   NFCReader.exe --connect COM4 115200 [--log C:\path\log.txt]
            if (args.Length >= 2 && args[0].ToLowerInvariant() == "--connect")
            {
                string port = args[1];
                int baud = 115200;
                if (args.Length > 2) int.TryParse(args[2], out baud);

                for (int i = 1; i < args.Length - 1; i++)
                {
                    if (args[i].ToLowerInvariant() == "--log") form.LogFilePath = args[i + 1];
                }

                form.Shown += delegate { form.AutoConnect(port, baud); };
            }

            Application.Run(form);
        }
    }
}
