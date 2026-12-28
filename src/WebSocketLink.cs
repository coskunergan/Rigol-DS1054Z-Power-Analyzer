using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RigolPower
{
    /// <summary>
    /// Small WebSocket client. The .NET one refuses the scope, because the scope answers "Connection: Upgrade,Keep-Alive".
    /// One thread may receive while others send.
    /// </summary>
    public sealed class WebSocketLink : IDisposable
    {
        private const int MaxMessage = 32 * 1024 * 1024;
        private readonly TcpClient client;
        private readonly Stream stream;
        private readonly object sending = new object();
        private readonly RandomNumberGenerator random = RandomNumberGenerator.Create();
        private readonly byte[] head = new byte[8];

        public WebSocketLink(string host, int port, int connectTimeout, int readTimeout)
        {
            client = new TcpClient { NoDelay = true };
            try
            {
                IAsyncResult pending = client.BeginConnect(host, port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(connectTimeout)) throw new TimeoutException(I18n.T("Skop yanıt vermedi."));
                client.EndConnect(pending); client.ReceiveTimeout = readTimeout; client.SendTimeout = 3000;
                stream = new BufferedStream(client.GetStream(), 65536);
                byte[] nonce = new byte[16]; random.GetBytes(nonce); string key = Convert.ToBase64String(nonce);
                byte[] request = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: " + host + ":" + port + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: " + key + "\r\nSec-WebSocket-Version: 13\r\n\r\n");
                client.GetStream().Write(request, 0, request.Length);
                StringBuilder answer = new StringBuilder();
                while (answer.Length < 4 || answer.ToString(answer.Length - 4, 4) != "\r\n\r\n")
                {
                    int value = stream.ReadByte(); if (value < 0 || answer.Length > 8192) throw new IOException(I18n.T("Skop bağlantıyı kapattı."));
                    answer.Append((char)value);
                }
                string expected; using (SHA1 sha = SHA1.Create()) expected = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                string text = answer.ToString();
                if (!text.StartsWith("HTTP/1.1 101") || text.IndexOf(expected, StringComparison.Ordinal) < 0) throw new IOException(I18n.T("Skop bağlantıyı kabul etmedi."));
            }
            catch { client.Close(); throw; }
        }

        /// <summary>Next whole message, or null when the scope closed the link.</summary>
        public byte[] Receive(out bool isText)
        {
            isText = false; MemoryStream message = null;
            while (true)
            {
                Fill(head, 2); int code = head[0] & 15; bool last = (head[0] & 128) != 0, masked = (head[1] & 128) != 0; long length = head[1] & 127;
                if (length == 126) { Fill(head, 2); length = head[0] << 8 | head[1]; }
                else if (length == 127) { Fill(head, 8); length = 0; for (int i = 0; i < 8; i++) length = length << 8 | head[i]; }
                if (length < 0 || length + (message == null ? 0 : message.Length) > MaxMessage) throw new IOException("WebSocket: " + length);
                byte[] mask = null; if (masked) { mask = new byte[4]; Fill(mask, 4); }
                byte[] data = new byte[length]; Fill(data, data.Length); if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
                if (code == 8) return null;
                if (code == 9) { Send(10, data); continue; }
                if (code == 10) continue;
                if (code != 0) isText = code == 1;
                if (last && message == null) return data;
                if (message == null) message = new MemoryStream();
                message.Write(data, 0, data.Length); if (last) return message.ToArray();
            }
        }
        public void SendText(string text) { Send(1, Encoding.UTF8.GetBytes(text)); }
        private void Send(int code, byte[] data)
        {
            int extra = data.Length < 126 ? 0 : 2; if (data.Length > 65535) throw new ArgumentException("data");
            byte[] mask = new byte[4]; random.GetBytes(mask); byte[] frame = new byte[6 + extra + data.Length];
            frame[0] = (byte)(128 | code); frame[1] = (byte)(128 | (extra == 0 ? data.Length : 126));
            if (extra > 0) { frame[2] = (byte)(data.Length >> 8); frame[3] = (byte)data.Length; }
            Buffer.BlockCopy(mask, 0, frame, 2 + extra, 4); for (int i = 0; i < data.Length; i++) frame[6 + extra + i] = (byte)(data[i] ^ mask[i & 3]);
            lock (sending) client.GetStream().Write(frame, 0, frame.Length);
        }
        private void Fill(byte[] target, int count)
        {
            for (int at = 0; at < count;) { int n = stream.Read(target, at, count - at); if (n <= 0) throw new IOException(I18n.T("Skop bağlantıyı kapattı.")); at += n; }
        }
        /// <summary>False when the other side has closed the link.</summary>
        public bool IsAlive { get { try { return !(client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0); } catch (Exception) { return false; } } }
        public void Dispose()
        {
            try { if (client.Connected) Send(8, new byte[0]); } catch (IOException) { } catch (InvalidOperationException) { }
            client.Close(); // also ends a waiting Receive
        }
    }
}
