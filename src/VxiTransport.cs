using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace RigolPower
{
    /// <summary>The one place the scope has for a program is taken.</summary>
    public sealed class ScopeBusyException : IOException
    {
        public ScopeBusyException() : base(I18n.T("Skop başka bir programa bağlı ya da önceki bağlantı yarım kalmış. Diğer programı kapatın; olmazsa skopu kapatıp açın.")) { }
    }

    /// <summary>
    /// SCPI over VXI-11, the scope's second command route. Measured on an HDO1204 (firmware 00.02.14): the plain socket on
    /// port 5555 can fall silent for good in the middle of a long record and then answers no new link either, while this
    /// route goes on working. Every reply has a marked end here.
    /// The scope has room for one link and never frees it by itself, not even when the connection is long gone (measured). A
    /// program that ends without saying goodbye would lock everybody out until the scope is switched off. The refusal names
    /// the link in the way, so a link of our own that was left behind can be given back; one of another program stays.
    /// </summary>
    public sealed class VxiTransport : IScopeTransport
    {
        private const uint PortMapper = 100000, Core = 395183, CreateLink = 10, DeviceWrite = 11, DeviceRead = 12, DestroyLink = 23;
        private const int EndFlag = 8, EndReason = 4, ReadSize = 1 << 20, LinkTries = 8, ReturnTries = 3, NoRoom = 9;
        private TcpClient client;
        private NetworkStream stream;
        private readonly Queue<byte[]> replies = new Queue<byte[]>();
        private uint link, call;
        private int longestWrite, timeout;
        private bool owed; // a question was sent whose reply has not been fetched yet

        private bool open; // false while a call is under way or after one failed; goodbye then needs a new connection
        private readonly string host; private readonly int corePort; private bool linked, gone;

        // On a DHO804 (firmware 00.01.04) this route can fall silent until the scope is restarted: links open, nothing is
        // answered. The plain socket goes on working there, also for long records. Such a scope is not asked here again.
        private static readonly HashSet<string> Silent = new HashSet<string>();
        private const int LinkTriesBeforeSocket = 5;
        /// <summary>This route where the scope has it and answers on it, otherwise the plain socket.</summary>
        public static IScopeTransport Open(string host, int connectTimeout, int readTimeout)
        {
            bool silent; lock (Silent) silent = Silent.Contains(host); if (silent) return new TcpTransport(host, TcpTransport.DefaultPort, connectTimeout, readTimeout);
            int port = 0; try { port = FindCore(host, connectTimeout, readTimeout, 111); }
            catch (IOException) { } catch (SocketException) { } catch (TimeoutException) { }
            if (port > 0) try { return new VxiTransport(host, port, connectTimeout, readTimeout, true, LinkTriesBeforeSocket); }
                catch (ScopeBusyException) { throw; }
                catch (IOException)
                {
                    TcpTransport plain = null; try { plain = new TcpTransport(host, TcpTransport.DefaultPort, connectTimeout, readTimeout); plain.Send("*IDN?"); if (plain.ReadLine().Length > 0) { lock (Silent) Silent.Add(host); return plain; } }
                    catch (IOException) { } catch (SocketException) { } catch (TimeoutException) { }
                    if (plain != null) plain.Dispose(); throw;
                }
            return new TcpTransport(host, TcpTransport.DefaultPort, connectTimeout, readTimeout); // a scope that has this route is never asked on the other one at the same time
        }
        private static int FindCore(string host, int connectTimeout, int readTimeout, int mapperPort)
        {
            using (TcpClient mapper = Dial(host, mapperPort, connectTimeout, readTimeout))
            {
                int port = (int)new VxiTransport().Call(mapper.GetStream(), PortMapper, 2, 3, w => { w.Number(Core); w.Number(1); w.Number(6); w.Number(0); }).Number(); if (port <= 0 || port > 65535) throw Unexpected(); return port;
            }
        }
        private VxiTransport() { }
        public VxiTransport(string host, int connectTimeout, int readTimeout, int mapperPort = 111) : this(host, FindCore(host, connectTimeout, readTimeout, mapperPort), connectTimeout, readTimeout, true) { }
        private VxiTransport(string address, int port, int connectTimeout, int readTimeout, bool core, int tries = LinkTries)
        {
            host = address; corePort = port; int refused = 0, returned = 0;
            // Now and then the scope opens a link on which it never answers anything; one of the next links works again (measured:
            // up to four such links in a row). So the first tries wait only briefly, and later ones longer for a busy scope.
            for (int attempt = 1; ; attempt++)
            {
                client = Dial(host, port, connectTimeout, readTimeout);
                try
                {
                    stream = client.GetStream(); ReadTimeout = Math.Min(readTimeout, 300 * attempt); Reader reply = Call(stream, Core, 1, CreateLink, w => { w.Number(1); w.Number(0); w.Number(0); w.Block(Encoding.ASCII.GetBytes("inst0"), 0, 5); });
                    uint error = reply.Number(), id = reply.Number();
                    if (error == NoRoom)
                    {
                        // Our own old link is given back, but not for ever: a scope that keeps it all the same counts as busy.
                        bool freed = LeftBehind(id) && ++returned <= ReturnTries && GiveBack(id);
                        if (!freed) { if (++refused >= 4) throw new ScopeBusyException(); System.Threading.Thread.Sleep(200); } // our own last link may just be closing
                        client.Close(); continue;
                    }
                    Check(error); link = id; linked = true; gone = false; Remember(); reply.Number(); longestWrite = (int)Math.Min(65536, Math.Max(256, reply.Number())); Synchronize(); ReadTimeout = readTimeout; return;
                }
                catch (ScopeBusyException) { client.Close(); throw; }
                catch (IOException) { Dispose(); if (attempt >= tries) throw; owed = false; replies.Clear(); }
                catch { Dispose(); throw; }
            }
        }

        // ----- the one link the scope has room for -----
        private static readonly Dictionary<string, VxiTransport> owners = new Dictionary<string, VxiTransport>(); // the last link of this program to each scope
        private string Key { get { return host + "_" + corePort; } }
        // The note survives a program that crashed or was killed: link, process and its start.
        private string Note { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiratDeveci", "RigolPowerAnalyzer", "link-" + System.Text.RegularExpressions.Regex.Replace(Key, "[^A-Za-z0-9.-]", "_") + ".txt"); } }
        private void Remember()
        {
            lock (owners) owners[Key] = this;
            try { Directory.CreateDirectory(Path.GetDirectoryName(Note)); using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess()) File.WriteAllText(Note, link + " " + me.Id + " " + me.StartTime.Ticks); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        private void Forget()
        {
            linked = false; lock (owners) { VxiTransport last; if (!owners.TryGetValue(Key, out last) || last != this) return; owners.Remove(Key); try { File.Delete(Note); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        /// <summary>True for a link of this program that nobody uses any more; anything uncertain counts as in use.</summary>
        private bool LeftBehind(uint id)
        {
            lock (owners) { VxiTransport last; if (owners.TryGetValue(Key, out last) && last.link == id) return last.gone; }
            try
            {
                string[] note = File.ReadAllText(Note).Split((char)32); if (note.Length != 3 || note[0] != id.ToString()) return false;
                try { using (System.Diagnostics.Process owner = System.Diagnostics.Process.GetProcessById(Int32.Parse(note[1]))) return owner.StartTime.Ticks.ToString() != note[2]; }
                catch (ArgumentException) { return true; } // that program is not running any more
            }
            catch (Exception) { return false; }
        }
        private bool GiveBack(uint id) { return Call(stream, Core, 1, DestroyLink, w => w.Number(id)).Number() == 0; }
        // When a program talks to the scope on port 5555 meanwhile, or one was closed in the middle of a question, it can fall one
        // reply behind: every question then brings the answer to the one before, on all later links too (measured on an
        // HDO1204). An empty line after each question pushes the right answer out. Two different questions show the state.
        private bool behind;
        private void Synchronize()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                behind = false; Ask("*IDN?"); behind = Identifies(Ask(":ACQuire:TYPE?"));
                if (Identifies(Ask("*IDN?")) && !Identifies(Ask(":ACQuire:TYPE?")) && Identifies(Ask("*IDN?"))) return;
            }
            throw Unexpected();
        }
        private string Ask(string question) { Send(question); return ReadLine(); }
        private static bool Identifies(string reply) { return reply.Split(',').Length >= 4; }
        private static TcpClient Dial(string host, int port, int connectTimeout, int readTimeout)
        {
            TcpClient one = new TcpClient();
            try
            {
                IAsyncResult pending = one.BeginConnect(host, port, null, null); if (!pending.AsyncWaitHandle.WaitOne(connectTimeout)) throw new TimeoutException(I18n.T("Skop yanıt vermedi. IP adresini ve ağ bağlantısını kontrol edin."));
                one.EndConnect(pending); one.NoDelay = true; one.ReceiveBufferSize = 4 * 1024 * 1024; one.ReceiveTimeout = one.SendTimeout = readTimeout; return one;
            }
            catch { one.Close(); throw; }
        }

        // ----- remote procedure calls -----
        private sealed class Writer
        {
            public readonly MemoryStream Data = new MemoryStream();
            public void Number(uint v) { Data.WriteByte((byte)(v >> 24)); Data.WriteByte((byte)(v >> 16)); Data.WriteByte((byte)(v >> 8)); Data.WriteByte((byte)v); }
            public void Block(byte[] d, int from, int count) { Number((uint)count); Data.Write(d, from, count); while (Data.Length % 4 != 0) Data.WriteByte(0); }
        }
        private sealed class Reader
        {
            private readonly byte[] data; private int at;
            public Reader(byte[] d) { data = d; }
            public uint Number() { if (at + 4 > data.Length) throw Unexpected(); uint v = (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]); at += 4; return v; }
            public void CopyBlock(MemoryStream target) { int count = (int)Number(); if (count < 0 || count > data.Length - at) throw Unexpected(); target.Write(data, at, count); at += (count + 3) & ~3; }
        }
        private static IOException Unexpected() { return new IOException(I18n.T("Skoptan beklenmeyen veri geldi.")); }
        private static void Check(uint error) { if (error == 15 || error == 17) throw new IOException(I18n.T("Skop yanıt vermedi.")); if (error != 0) throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi.") + " (VXI-11 " + error + ")"); }
        private Reader Call(NetworkStream to, uint program, uint version, uint procedure, Action<Writer> arguments)
        {
            open = false; Writer w = new Writer(); uint id = ++call; w.Number(0); w.Number(id); w.Number(0); w.Number(2); w.Number(program); w.Number(version); w.Number(procedure); for (int i = 0; i < 4; i++) w.Number(0); arguments(w);
            byte[] message = w.Data.ToArray(); uint mark = 0x80000000u | (uint)(message.Length - 4); for (int i = 0; i < 4; i++) message[i] = (byte)(mark >> (24 - 8 * i)); to.Write(message, 0, message.Length);
            MemoryStream all = new MemoryStream(); byte[] head = new byte[4]; bool last = false;
            while (!last)
            {
                Fill(to, head, 4); last = (head[0] & 128) != 0; int length = (head[0] & 127) << 24 | head[1] << 16 | head[2] << 8 | head[3]; if (length > 64 * 1024 * 1024) throw Unexpected();
                byte[] part = new byte[length]; Fill(to, part, length); if (last && all.Length == 0) { open = true; return Accept(part, id); } all.Write(part, 0, length);
            }
            open = true; return Accept(all.ToArray(), id);
        }
        private static Reader Accept(byte[] data, uint id)
        {
            Reader r = new Reader(data); if (r.Number() != id || r.Number() != 1 || r.Number() != 0) throw Unexpected(); r.Number(); r.CopyBlock(new MemoryStream()); if (r.Number() != 0) throw Unexpected(); return r;
        }
        private static void Fill(NetworkStream from, byte[] target, int count) { for (int at = 0; at < count;) { int n = from.Read(target, at, count - at); if (n == 0) throw new IOException(I18n.T("Skop bağlantıyı kapattı.")); at += n; } }

        // ----- commands -----
        public void Send(string commands)
        {
            foreach (string command in commands.Split('\n'))
            {
                if (owed) Fetch(); // a new command would throw away the reply to the last question
                Write(command); owed = command.EndsWith("?") || command.IndexOf("? ", StringComparison.Ordinal) > 0; if (owed && behind) Write("");
            }
        }
        private void Write(string command)
        {
            byte[] data = Encoding.ASCII.GetBytes(command + "\n");
            for (int at = 0; at < data.Length;)
            {
                int from = at, count = Math.Min(longestWrite, data.Length - at); bool end = from + count == data.Length;
                Reader r = Call(stream, Core, 1, DeviceWrite, w => { w.Number(link); w.Number((uint)timeout); w.Number((uint)timeout); w.Number(end ? (uint)EndFlag : 0); w.Block(data, from, count); });
                Check(r.Number()); int taken = (int)r.Number(); if (taken <= 0 || taken > count) throw Unexpected(); at += taken;
            }
        }
        private void Fetch()
        {
            owed = false; MemoryStream all = new MemoryStream(); uint reason;
            do
            {
                Reader r = Call(stream, Core, 1, DeviceRead, w => { w.Number(link); w.Number(ReadSize); w.Number((uint)timeout); w.Number((uint)timeout); w.Number(0); w.Number(0); });
                Check(r.Number()); reason = r.Number(); long before = all.Length; r.CopyBlock(all); if (all.Length == before && (reason & EndReason) == 0) throw Unexpected();
            }
            while ((reason & EndReason) == 0);
            replies.Enqueue(all.ToArray());
        }
        private byte[] Next() { if (replies.Count == 0) { if (!owed) throw new IOException(I18n.T("Skop yanıt vermedi.")); Fetch(); } return replies.Dequeue(); }
        public string ReadLine() { return Encoding.ASCII.GetString(Next()).Trim(); }
        public byte[] ReadBlock()
        {
            byte[] all = Next(); int digits = all.Length > 2 && all[0] == 35 ? all[1] - 48 : 0; if (digits < 1 || digits > 9 || all.Length < 2 + digits) throw Unexpected();
            int length = 0; for (int i = 0; i < digits; i++) { int digit = all[2 + i] - 48; if (digit < 0 || digit > 9) throw Unexpected(); length = checked(length * 10 + digit); } if (all.Length < 2 + digits + length) throw Unexpected();
            byte[] data = new byte[length]; Buffer.BlockCopy(all, 2 + digits, data, 0, length); return data;
        }
        public void DiscardPending() { if (owed) Fetch(); replies.Clear(); }
        /// <summary>The scope is told the time limit as well; the link waits a little longer, so that its own report arrives.</summary>
        public int ReadTimeout { set { timeout = value; stream.ReadTimeout = value + 1000; stream.WriteTimeout = value; } }
        public void Dispose()
        {
            if (linked && open) try { stream.ReadTimeout = 500; GiveBack(link); Forget(); } catch (Exception) { }
            if (client != null) client.Close(); if (!linked) return;
            // The connection broke or a call was under way: goodbye on a new one. Without network the next link does it.
            try { client = Dial(host, corePort, 700, 700); stream = client.GetStream(); GiveBack(link); Forget(); } catch (Exception) { } finally { gone = true; client.Close(); }
        }
    }
}
