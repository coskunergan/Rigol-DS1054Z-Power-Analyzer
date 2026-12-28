using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RigolPower
{
    /// <summary>The reply is not what was asked for. The link itself still works.</summary>
    public sealed class GarbledException : IOException { public GarbledException() : base(I18n.T("Skoptan beklenmeyen veri geldi.")) { } }

    /// <summary>Line based SCPI link. Implementations are not thread safe; ScopeClient serializes access.</summary>
    public interface IScopeTransport : IDisposable
    {
        void Send(string command);
        string ReadLine();
        /// <summary>Reads a binary block ("#", digit count, length, data, line end).</summary>
        byte[] ReadBlock();
        /// <summary>Throws away replies that nobody asked for on this link.</summary>
        void DiscardPending();
        /// <summary>Milliseconds without any data before a read fails.</summary>
        int ReadTimeout { set; }
    }

    public sealed class TcpTransport : IScopeTransport
    {
        public const int DefaultPort = 5555;
        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly byte[] buffer = new byte[65536];
        private int start, end;

        public TcpTransport(string host, int port, int connectTimeout, int readTimeout)
        {
            client = new TcpClient();
            try
            {
                IAsyncResult pending = client.BeginConnect(host, port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(connectTimeout)) throw new TimeoutException(I18n.T("Skop yanıt vermedi. IP adresini ve ağ bağlantısını kontrol edin."));
                client.EndConnect(pending);
                client.NoDelay = true; client.ReceiveBufferSize = 4 * 1024 * 1024;
                stream = client.GetStream(); stream.ReadTimeout = readTimeout; stream.WriteTimeout = readTimeout;
            }
            catch { client.Close(); throw; }
        }

        // A DHO804 (firmware 00.01.04) loses replies on this socket when a question arrives before the last one is answered,
        // and then stays silent for a while (measured). So only one question is under way; what follows it waits here.
        private readonly Queue<string> later = new Queue<string>(); private bool asked;
        public void Send(string command) { foreach (string line in command.Split((char)10)) later.Enqueue(line); SendNext(); }
        private void SendNext()
        {
            if (asked || later.Count == 0) return; StringBuilder text = new StringBuilder();
            while (later.Count > 0 && !asked) { string line = later.Dequeue(); asked = line.IndexOf((char)63) >= 0; text.Append(line).Append((char)10); }
            byte[] data = Encoding.ASCII.GetBytes(text.ToString()); stream.Write(data, 0, data.Length);
        }
        private void Answered() { asked = false; SendNext(); }

        public string ReadLine()
        {
            StringBuilder line = new StringBuilder();
            while (true)
            {
                while (start < end)
                {
                    char c = (char)buffer[start++];
                    if (c == '\n') { Answered(); return line.ToString().Trim(); }
                    line.Append(c);
                }
                start = 0; end = Receive(buffer, 0, buffer.Length);
                if (end == 0) throw new IOException(I18n.T("Skop bağlantıyı kapattı."));
            }
        }

        // Windows words a time out in a long sentence about hosts; what matters is that the scope did not answer.
        private int Receive(byte[] target, int from, int count)
        {
            try { return stream.Read(target, from, count); }
            catch (IOException error) { SocketException cause = error.InnerException as SocketException; if (cause != null && cause.SocketErrorCode == SocketError.TimedOut) throw new IOException(I18n.T("Skop yanıt vermedi."), error); throw; }
        }
        private int ReadByte() { if (start == end) { start = 0; end = Receive(buffer, 0, buffer.Length); if (end == 0) throw new IOException(I18n.T("Skop bağlantıyı kapattı.")); } return buffer[start++]; }
        public byte[] ReadBlock()
        {
            int digits = ReadByte() == 35 ? ReadByte() - 48 : 0; if (digits < 1 || digits > 9) throw new GarbledException();
            int length = 0; for (int i = 0; i < digits; i++) { int digit = ReadByte() - 48; if (digit < 0 || digit > 9) throw new GarbledException(); length = checked(length * 10 + digit); }
            byte[] data = new byte[length]; int at = Math.Min(length, end - start); Buffer.BlockCopy(buffer, start, data, 0, at); start += at;
            while (at < length) { int n = Receive(data, at, length - at); if (n == 0) throw new IOException(I18n.T("Skop bağlantıyı kapattı.")); at += n; }
            ReadByte(); if (later.Count == 0 && (end > start || stream.DataAvailable)) throw new GarbledException(); /* more than was announced */ Answered(); return data;
        }

        public void DiscardPending()
        {
            later.Clear(); asked = false; Thread.Sleep(30); for (System.Diagnostics.Stopwatch quiet = System.Diagnostics.Stopwatch.StartNew(), all = System.Diagnostics.Stopwatch.StartNew(); quiet.ElapsedMilliseconds < 80 && all.ElapsedMilliseconds < 5000; Thread.Sleep(5)) while (stream.DataAvailable) { stream.Read(buffer, 0, buffer.Length); quiet.Restart(); }
            start = end = 0;
        }

        public int ReadTimeout { set { stream.ReadTimeout = value; } }
        public void Dispose() { client.Close(); }
    }
}
