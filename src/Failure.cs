using System;
using System.IO;
using System.Net.Sockets;

namespace RigolPower
{
    /// <summary>One short sentence about an error for the status line. The full text, often several lines from Windows, goes to the log only.</summary>
    public static class Failure
    {
        public const int Longest = 60;
        public static string Short(Exception error)
        {
            AggregateException several = error as AggregateException; if (several != null) error = several.GetBaseException();
            if (error is ScopeBusyException) return I18n.T("Skop başka bir programa bağlı.");
            if (error is ChannelOffException || error.Message.Length <= Longest && I18n.Own(error.Message)) return error.Message;
            for (Exception e = error; e != null; e = e.InnerException) { SocketException net = e as SocketException; if (net != null) return Network(net.SocketErrorCode); }
            if (error is TimeoutException) return I18n.T("Skop yanıt vermedi.");
            if (error is OutOfMemoryException) return I18n.T("Bellek yetersiz.");
            if (error is UnauthorizedAccessException) return I18n.T("Dosyaya yazma izni yok.");
            if (error is FileNotFoundException || error is DirectoryNotFoundException || error is DriveNotFoundException) return I18n.T("Dosya veya klasör bulunamadı.");
            if (error is PathTooLongException) return I18n.T("Dosya yolu çok uzun.");
            if (error is FormatException) return I18n.T("Skoptan beklenmeyen veri geldi.");
            if (error is IOException)
            {
                int code = error.HResult; if ((code & 0xFFFF0000) == 0x80070000) // the reason is one of Windows
                {
                    code &= 0xFFFF; return I18n.T(code == 32 || code == 33 ? "Dosya başka bir programda açık." : code == 112 || code == 39 ? "Disk dolu." : code == 19 ? "Dosyaya yazma izni yok." : "Dosyaya erişilemedi.");
                }
                return I18n.T("Skoptan veri alınamadı.");
            }
            return I18n.T("Beklenmeyen hata, ayrıntı günlükte.");
        }
        private static string Network(SocketError code)
        {
            switch (code)
            {
                case SocketError.HostNotFound: case SocketError.NoData: case SocketError.TryAgain: case SocketError.AddressNotAvailable: return I18n.T("Skop bulunamadı, IP adresini kontrol edin.");
                case SocketError.ConnectionRefused: return I18n.T("Skop bağlantıyı kabul etmedi.");
                case SocketError.NetworkDown: case SocketError.NetworkUnreachable: case SocketError.HostUnreachable: case SocketError.HostDown: return I18n.T("Ağ bağlantısı yok.");
                case SocketError.TimedOut: return I18n.T("Skop yanıt vermedi.");
                default: return I18n.T("Skop bağlantısı koptu.");
            }
        }
        /// <summary>What the short sentence leaves out, on one line; empty when it says everything.</summary>
        public static string Detail(Exception error)
        {
            string text = error.Message; for (Exception e = error.InnerException; e != null; e = e.InnerException) if (text.IndexOf(e.Message, StringComparison.Ordinal) < 0) text += "  <  " + e.Message;
            text = text.Replace("\r", "").Replace('\n', ' ').Trim(); return text == Short(error) ? "" : "[" + error.GetType().Name + "] " + text;
        }
        internal static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiratDeveci", "RigolPowerAnalyzer");
        /// <summary>Errors nobody expected are also kept in a file, because they may end the program together with its log.</summary>
        public static void Keep(Exception error)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, "error.log"); if (File.Exists(file) && new FileInfo(file).Length > 200000) File.Delete(file); File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + error + Environment.NewLine + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }
}
