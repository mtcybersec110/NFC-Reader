using System;

namespace NfcReader
{
    public static class SelfTestEntry
    {
        public static void Main(string[] args)
        {
            if (args.Length >= 1 && (args[0].ToLowerInvariant() == "write" || args[0].ToLowerInvariant() == "-w"))
            {
                // write <port> <baud> <page> <hex> [password-hex]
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

            if (args.Length >= 1 && (args[0].ToLowerInvariant() == "card" || args[0].ToLowerInvariant() == "-c"))
            {
                // card <port> <baud> <name> <phone> <email> <link>   -> write + read back
                string port = args.Length > 1 ? args[1] : "COM4";
                int baud = 115200;
                if (args.Length > 2) int.TryParse(args[2], out baud);
                string name = args.Length > 3 ? args[3] : "";
                string phone = args.Length > 4 ? args[4] : "";
                string email = args.Length > 5 ? args[5] : "";
                string link = args.Length > 6 ? args[6] : "";
                SelfTest.WriteCard(port, baud, name, phone, email, link);
                return;
            }

            if (args.Length >= 1 && (args[0].ToLowerInvariant() == "readcard" || args[0].ToLowerInvariant() == "-r"))
            {
                // readcard <port> <baud>
                string port = args.Length > 1 ? args[1] : "COM4";
                int baud = 115200;
                if (args.Length > 2) int.TryParse(args[2], out baud);
                SelfTest.ReadCard(port, baud);
                return;
            }

            string p = args.Length > 0 ? args[0] : "COM4";
            int b = 115200;
            if (args.Length > 1) int.TryParse(args[1], out b);
            SelfTest.Run(p, b);
        }
    }
}
