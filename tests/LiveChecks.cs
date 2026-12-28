using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using RigolPower;

/// <summary>Live screen checks. The stand-in scope plays tests\live.bin, a few seconds recorded from the real scope.</summary>
internal static partial class Checks
{
    private sealed class FakeScreen : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly List<byte[]> video = new List<byte[]>();
        private readonly int[] breakAfter;
        private volatile bool closed;
        public int Links, Open;
        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

        /// <param name="messagesPerLink">The n-th link is cut after so many messages; later links stay.</param>
        public FakeScreen(string file, params int[] messagesPerLink)
        {
            breakAfter = messagesPerLink;
            using (BinaryReader reader = new BinaryReader(File.OpenRead(file))) while (reader.BaseStream.Position < reader.BaseStream.Length) { reader.ReadInt64(); video.Add(reader.ReadBytes(reader.ReadInt32())); }
            listener.Start(); new Thread(Accept) { IsBackground = true }.Start();
        }
        private void Accept() { try { while (true) { TcpClient peer = listener.AcceptTcpClient(); int number = Links++; new Thread(() => Serve(peer, number)) { IsBackground = true }.Start(); } } catch (SocketException) { } catch (InvalidOperationException) { } }
        private void Serve(TcpClient peer, int number)
        {
            Interlocked.Increment(ref Open);
            try
            {
                using (peer)
                {
                    NetworkStream stream = peer.GetStream(); StringBuilder request = new StringBuilder(); while (!request.ToString().EndsWith("\r\n\r\n")) request.Append((char)stream.ReadByte());
                    string key = Regex.Match(request.ToString(), "Sec-WebSocket-Key: (.+)\r\n").Groups[1].Value, accept; using (SHA1 sha = SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade,Keep-Alive\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"); stream.Write(answer, 0, answer.Length);
                    Send(stream, 1, Encoding.ASCII.GetBytes("{\"action\":\"init\",\"width\":1280,\"height\":800}")); int limit = number < breakAfter.Length ? breakAfter[number] : Int32.MaxValue;
                    for (int i = 0; i < limit && !closed; i++) { Send(stream, 2, video[i % video.Count]); Thread.Sleep(12); }
                }
            }
            catch (IOException) { } catch (ObjectDisposedException) { }
            finally { Interlocked.Decrement(ref Open); }
        }
        private static void Send(Stream stream, int code, byte[] data)
        {
            byte[] head = data.Length < 126 ? new byte[] { (byte)(128 | code), (byte)data.Length } : data.Length < 65536 ? new byte[] { (byte)(128 | code), 126, (byte)(data.Length >> 8), (byte)data.Length }
                : new byte[] { (byte)(128 | code), 127, 0, 0, 0, 0, (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
            stream.Write(head, 0, head.Length); stream.Write(data, 0, data.Length);
        }
        public void Dispose() { closed = true; listener.Stop(); }
    }

    /// <summary>Collects the text messages of one touch link after another.</summary>
    private sealed class FakeTouch : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly List<string> texts = new List<string>();
        public int CloseAfter = Int32.MaxValue;
        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        public string[] Texts { get { lock (texts) return texts.ToArray(); } }
        public FakeTouch() { listener.Start(); new Thread(Run) { IsBackground = true }.Start(); }
        private void Run()
        {
            try
            {
                while (true) using (TcpClient peer = listener.AcceptTcpClient())
                {
                    NetworkStream stream = peer.GetStream(); StringBuilder request = new StringBuilder(); while (!request.ToString().EndsWith("\r\n\r\n")) request.Append((char)stream.ReadByte());
                    string key = Regex.Match(request.ToString(), "Sec-WebSocket-Key: (.+)\r\n").Groups[1].Value, accept; using (SHA1 sha = SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade,Keep-Alive\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"); stream.Write(answer, 0, answer.Length);
                    BinaryReader reader = new BinaryReader(stream);
                    try
                    {
                        for (int n = 0; n < CloseAfter; n++)
                        {
                            int code = reader.ReadByte() & 15, length = reader.ReadByte() & 127; if (length == 126) length = reader.ReadByte() << 8 | reader.ReadByte();
                            byte[] mask = reader.ReadBytes(4), data = reader.ReadBytes(length); for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
                            if (code == 8) break; lock (texts) texts.Add(Encoding.UTF8.GetString(data));
                        }
                    }
                    catch (IOException) { }
                }
            }
            catch (SocketException) { } catch (InvalidOperationException) { }
        }
        public void Dispose() { listener.Stop(); }
    }

    private static string Files { get { return Path.Combine(output, "files"); } }
    private static string answer; // file name the "user" picks next; null means cancel
    private static string AnswerPath(string name, string description, string extension) { Directory.CreateDirectory(Files); return answer == null ? null : Path.Combine(Files, answer + "." + extension); }
    private static void Mouse(Control view, int message, int x, int y) { SendMessage(view.Handle, message, new IntPtr(message == 0x202 ? 0 : 1), new IntPtr(y << 16 | x)); }
    private static int CountBoxes(string file, string name) { byte[] data = File.ReadAllBytes(file), tag = Encoding.ASCII.GetBytes(name); int n = 0; for (int i = 0; i + 4 <= data.Length; i++) if (data[i] == tag[0] && data[i + 1] == tag[1] && data[i + 2] == tag[2] && data[i + 3] == tag[3]) n++; return n; }

    private static void LiveOffline(string stream)
    {
        // First link breaks after 40 messages while recording; the picture and the file must go on.
        using (FakeScreen screen = new FakeScreen(stream, 40)) using (FakeTouch touch = new FakeTouch { CloseAfter = 3 })
        using (Form form = new Form { ClientSize = new Size(1076, 474) }) using (LivePage page = new LivePage(new UserPreferences(TempFile())) { AskPath = AnswerPath, VideoPort = screen.Port, TouchPort = touch.Port })
        {
            List<string> notices = new List<string>(); page.Notice += (text, tone, detail) => notices.Add(tone + ":" + text + ":" + detail); answer = "first"; form.Controls.Add(page); form.Show(); page.SetScope("127.0.0.1", false); Application.DoEvents(); Equal(0, screen.Links, "no video while the tab is hidden");
            page.Active = true; LiveVideo video = Field<LiveVideo>(page, "video"); Pump(() => video.Pictures > 5, 4000, "first pictures");
            answer = null; Field<UiButton>(page, "record").PerformClick(); Pump(() => !Field<bool>(page, "recordBusy"), 2000, "cancelled"); True(!page.IsRecording && notices.Count == 0, "cancel records nothing"); answer = "first";
            Field<UiButton>(page, "record").PerformClick(); Pump(() => page.IsRecording, 2000, "recording starts: " + String.Join("; ", notices));
            Pump(() => screen.Links == 2 && video.Pictures > 90, 6000, "picture continues after a break"); page.Active = false; True(Field<LiveVideo>(page, "video") == video, "recording goes on when the tab is left"); page.Active = true;
            Field<UiButton>(page, "record").PerformClick(); Pump(() => !page.IsRecording && !Field<bool>(page, "recordBusy"), 3000, "recording stops"); string file = Path.Combine(Files, "first.mp4"); True(notices.Last() == "Success:✓  Kaydedildi:" + file, "saved notice: " + notices.Last()); Equal(Files, Field<UserPreferences>(page, "preferences").SaveFolder, "folder remembered");
            page.ReadScreen = () => new byte[] { 1, 2, 3 }; Field<UiButton>(page, "shot").PerformClick(); Pump(() => !Field<bool>(page, "shotBusy"), 2000, "screenshot"); Equal(3L, new FileInfo(Path.Combine(Files, "first.png")).Length, "screenshot where the user said");
            True(new FileInfo(file).Length > 100000 && CountBoxes(file, "moov") > 0 && CountBoxes(file, "avc1") > 0, "mp4 is complete");
            // Mouse, including a server that drops the link after three messages.
            VideoView view = Field<VideoView>(page, "view"); Rectangle at = view.Picture; int x = at.X + at.Width / 2, y = at.Y + at.Height / 2; Equal(Point.Empty, at.Location, "picture sticks to the top left"); form.Size = new Size(form.Width, form.Height + 300); Application.DoEvents(); Equal(at, view.Picture, "a taller window leaves the picture where it is"); form.Size = new Size(form.Width, form.Height - 300);
            Mouse(view, 0x201, x, y); Mouse(view, 0x200, x + 50, y); Mouse(view, 0x202, x + 50, y); Pump(() => touch.Texts.Length >= 3, 2000, "touch messages"); Pump(() => false == Field<bool>(Field<TouchLink>(page, "touch"), "pressed"), 1000, "released");
            Stopwatch pause = Stopwatch.StartNew(); Pump(() => pause.ElapsedMilliseconds > 200, 1000, "pause"); Mouse(view, 0x201, at.X + 1, at.Y + 1); Mouse(view, 0x202, at.X + 1, at.Y + 1); Pump(() => touch.Texts.Length >= 5, 3000, "touch after a dropped link");
            string[] sent = touch.Texts; True(sent[0].Contains("\"onmousedown\"") && Near(sent[0], 640, 400) && sent[1].Contains("\"onmousemove\"") && sent[2].Contains("\"onmouseup\"") && Near(sent[2], 640 + 50 * 1280.0 / at.Width, 400) && sent[3].Contains("\"onmousedown\"") && Near(sent[3], 1.7, 1.7), "touch: " + String.Join(" ", sent));
            Field<CheckBox>(page, "mouse").Checked = false; Mouse(view, 0x201, x, y); Mouse(view, 0x202, x, y); pause.Restart(); Pump(() => pause.ElapsedMilliseconds > 200, 1000, "pause"); Equal(5, touch.Texts.Length, "mouse control off");
            // Closing in the middle of a recording must still leave a complete file.
            answer = "second"; Field<UiButton>(page, "record").PerformClick(); Pump(() => page.IsRecording, 2000, "second recording"); pause.Restart(); Pump(() => pause.ElapsedMilliseconds > 300, 1000, "pause"); page.Shutdown();
            string second = Path.Combine(Files, "second.mp4"); True(CountBoxes(second, "moov") > 0, "recording survives closing"); Pump(() => screen.Open == 0, 2000, "video link closed"); form.Close();
        }
        // A fast mouse: far fewer moves reach the scope, but the end is exact and the release comes last.
        using (FakeTouch touch = new FakeTouch()) using (TouchLink link = new TouchLink("127.0.0.1", touch.Port))
        {
            link.Down(100, 100); Stopwatch dragging = Stopwatch.StartNew(); for (int i = 1; i <= 125; i++) { link.Move(100 + i, 100); Thread.Sleep(8); } link.Up(225, 100); double most = dragging.ElapsedMilliseconds / 33.0 + 3; Pump(() => touch.Texts.Length > 2 && touch.Texts.Last().Contains("onmouseup"), 3000, "fast drag");
            string[] drag = touch.Texts; int moves = drag.Count(d => d.Contains("onmousemove")); Console.WriteLine("      125 mouse moves became " + moves + " (at most " + most.ToString("0") + ")"); True(moves >= 8 && moves <= most && moves < 100, "moves sent: " + moves);
            True(drag[0].Contains("onmousedown") && Near(drag[drag.Length - 2], 225, 100) && Near(drag.Last(), 225, 100), "drag ends exactly: " + drag[drag.Length - 2]);
        }
        // Someone else keeps taking the screen over: give up with an explanation instead of fighting for it.
        using (FakeScreen screen = new FakeScreen(stream, Enumerable.Repeat(12, 50).ToArray())) using (Form form = new Form { ClientSize = new Size(1076, 474) }) using (LivePage page = new LivePage(new UserPreferences(TempFile())) { AskPath = AnswerPath, VideoPort = screen.Port, TouchPort = 1 })
        {
            form.Controls.Add(page); form.Show(); page.SetScope("127.0.0.1", false); page.Active = true; Pump(() => Field<VideoView>(page, "view").Message.Contains("Ekranı başka bir cihaz"), 8000, "gives up"); Equal(5, screen.Links, "attempts"); page.Shutdown(); form.Close();
        }
    }
    private static bool Near(string json, double x, double y)
    {
        Match m = Regex.Match(json, "\"clientX\":([0-9.]+),\"clientY\":([0-9.]+)"); System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
        return m.Success && Math.Abs(Double.Parse(m.Groups[1].Value, c) - x) < 3 && Math.Abs(Double.Parse(m.Groups[2].Value, c) - y) < 3;
    }

    private static void RealLive(string address)
    {
        UserPreferences settings = new UserPreferences(TempFile()); settings.Host = address; answer = "real";
        using (MainForm form = new MainForm(settings, a => VxiTransport.Open(a, 3000, 3000)))
        {
            form.Show(); Field<Button>(form, "connect").PerformClick(); Pump(() => !Field<bool>(form, "busy"), 8000, "connect"); LivePage page = Field<LivePage>(form, "live"); page.AskPath = AnswerPath; Stopwatch clock = Stopwatch.StartNew();
            Field<UiButton[]>(form, "tabs")[1].PerformClick(); LiveVideo video = Field<LiveVideo>(page, "video"); Pump(() => video.Pictures > 0, 8000, "first picture"); long first = clock.ElapsedMilliseconds;
            longestBlock = 0; clock.Restart(); int before = video.Pictures; Pump(() => clock.ElapsedMilliseconds > 4000, 5000, "watch"); double rate = (video.Pictures - before) / clock.Elapsed.TotalSeconds;
            Console.WriteLine("      first picture " + first + " ms, " + rate.ToString("0.0") + " pictures/s, longest window block " + longestBlock.ToString("0") + " ms"); True(rate > 8, "picture rate"); True(longestBlock < 700, "window froze"); Shot(form, "7-live-dark");
            Field<UiButton>(page, "record").PerformClick(); Pump(() => page.IsRecording, 3000, "recording"); clock.Restart(); Field<UiButton>(page, "shot").PerformClick(); Pump(() => !Field<bool>(page, "shotBusy"), 5000, "screenshot"); Console.WriteLine("      screenshot in " + clock.ElapsedMilliseconds + " ms");
            using (Image image = Image.FromFile(Path.Combine(Files, "real.png"))) { Console.WriteLine("      screen " + image.Size); Equal(video.Screen, image.Size, "screenshot as large as the live picture"); }
            Pump(() => clock.ElapsedMilliseconds > 3000, 4000, "record"); Shot(form, "7-live-recording"); Field<UiButton>(page, "record").PerformClick(); Pump(() => !page.IsRecording, 3000, "recording stops");
            // The STOP/RUN key on the scope's screen, pressed twice so that the scope ends as it was.
            Func<bool> running = () => { ScopeState s = Field<ScopeState>(form, "scopeState"); return s != null && s.Trigger != "STOP"; }; bool original = running(); VideoView view = Field<VideoView>(page, "view");
            Field<System.Windows.Forms.Timer>(form, "poll").Interval = 200;
            // The key bar can be scrolled. Never press blindly: the key shows large green or red letters at this place.
            int letters = 0; video.UseFrame(f => { if (f.Width == 1280) for (int py = 12; py < 50; py++) for (int px = 940; px < 1000; px++) { int p = f.Pixels[py * f.Width + px], red = p >> 16 & 255, green = p >> 8 & 255, blue = p & 255; if (blue < 90 && (green > 170 && red < 90 || red > 170 && green < 90)) letters++; } });
            bool keyShown = letters > 150; if (!keyShown) Console.WriteLine("      NOT TESTED: mouse click, the STOP/RUN key is scrolled out of the scope's bar (" + letters + ")"); 
            try
            {
                for (int i = 0; i < 2 && keyShown; i++) { bool now = running(); Rectangle at = view.Picture; int x = at.X + 969 * at.Width / 1280, y = at.Y + 31 * at.Height / 800; clock.Restart(); Mouse(view, 0x201, x, y); Mouse(view, 0x202, x, y); Pump(() => running() != now, 4000, "STOP/RUN pressed with the mouse"); Console.WriteLine("      mouse click seen by the scope after " + clock.ElapsedMilliseconds + " ms"); clock.Restart(); Pump(() => clock.ElapsedMilliseconds > 700, 1000, "pause"); }
            }
            finally { if (running() != original) Field<ScopeClient>(form, "scope").Send(original ? ":RUN" : ":STOP"); }
            Equal(original, running(), "scope left as it was"); Field<ThemeSwitch>(form, "ThemeToggle").Checked = false; form.Size = new Size(1500, 900); clock.Restart(); Pump(() => clock.ElapsedMilliseconds > 500, 1000, "pause"); Shot(form, "8-live-light-large");
            Field<UiButton[]>(form, "tabs")[0].PerformClick(); True(Field<LiveVideo>(page, "video") == null, "video stops when the tab is left"); Pump(() => !Field<bool>(form, "polling"), 3000, "idle"); form.Close();
        }
    }
}
