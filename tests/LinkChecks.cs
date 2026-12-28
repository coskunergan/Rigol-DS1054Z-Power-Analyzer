using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RigolPower;

internal static partial class Checks
{
    /// <summary>Stand-in for the VXI-11 side of the scope. Sends its answers in fragments, as the protocol allows.</summary>
    private sealed class FakeVxi : IDisposable
    {
        private readonly TcpListener mapper = new TcpListener(IPAddress.Loopback, 0), core = new TcpListener(IPAddress.Loopback, 0);
        public readonly List<string> Commands = new List<string>(); public int Closed; private byte[] answer, next = Encoding.ASCII.GetBytes("AUTO\n"); private int given; public bool Behind; /* answers with the reply to the command before */ public uint Held; public int Stuck, Asked; /* 1 refuses to free a link, 2 says it did and keeps it */ public int Dead, Links; // the first links never answer
        public int Port { get { return ((IPEndPoint)mapper.LocalEndpoint).Port; } }
        public FakeVxi() { mapper.Start(); core.Start(); Task.Run(() => Serve(mapper)); Task.Run(() => Serve(core)); }
        public void Dispose() { mapper.Stop(); core.Stop(); }
        private static uint U(byte[] d, int at) { return (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]); }
        private static byte[] B(params uint[] v) { return v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x }).ToArray(); }
        private static void Fill(Stream s, byte[] d) { for (int at = 0; at < d.Length;) { int n = s.Read(d, at, d.Length - at); if (n == 0) throw new IOException(); at += n; } }
        private void Serve(TcpListener listener)
        {
            try
            {
                while (true) { TcpClient next = listener.AcceptTcpClient(); Task.Run(() => { using (TcpClient peer = next)
                    try
                    {
                        NetworkStream s = peer.GetStream(); while (true)
                        {
                            byte[] head = new byte[4]; Fill(s, head); byte[] call = new byte[U(head, 0) & 0x7fffffff]; Fill(s, call); byte[] body = B(U(call, 0), 1, 0, 0, 0, 0).Concat(Answer(U(call, 12), U(call, 20), call.Skip(40).ToArray())).ToArray(); int half = body.Length / 2;
                            byte[] reply = B((uint)half).Concat(body.Take(half)).Concat(B(0x80000000u | (uint)(body.Length - half))).Concat(body.Skip(half)).ToArray(); s.Write(reply, 0, reply.Length);
                        }
                    }
                    catch (IOException) { } }); }
            }
            catch (SocketException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }
        private byte[] Answer(uint program, uint procedure, byte[] a)
        {
            if (program == 100000) return B((uint)((IPEndPoint)core.LocalEndpoint).Port);
            if (procedure == 10) { Asked++; if (Held != 0) return B(9, Held, 0, 0); Links++; answer = null; Held = 4 + (uint)Links; return B(0, Held, 0, 1024); } if (procedure == 23) { if (Stuck > 0) return B(Stuck == 1 ? 4u : 0); if (U(a, 0) != Held) return B(4); Held = 0; Closed++; return B(0); }
            if (procedure == 11)
            {
                string text = Encoding.ASCII.GetString(a, 20, (int)U(a, 16)).Trim(); lock (Commands) Commands.Add(text); given = 0; byte[] before = next;
                next = text == "*IDN?" ? Encoding.ASCII.GetBytes("RIGOL TECHNOLOGIES,DHO1104,S,1\n") : text == ":ACQuire:TYPE?" ? Encoding.ASCII.GetBytes("NORM\n") : text == "SILENT?" ? null : text == "" ? Encoding.ASCII.GetBytes("\n") : text == "A?" ? Encoding.ASCII.GetBytes("1\n") : text == "B?" ? Encoding.ASCII.GetBytes("2\n") : text == "BLOCK?" ? Encoding.ASCII.GetBytes("#15a\nb\nc\n") : null; answer = Links <= Dead ? null : Behind ? before : next; return B(0, U(a, 16));
            }
            if (answer == null) return B(15, 0, 0); // nothing to say: input/output timeout
            int count = Math.Min(3, answer.Length - given); byte[] part = new byte[(count + 3) & ~3]; Array.Copy(answer, given, part, 0, count); given += count; bool end = given == answer.Length; if (end) { answer = null; given = 0; } return B(0, end ? 4u : 0, (uint)count).Concat(part).ToArray();
        }
    }
    private static void Vxi()
    {
        foreach (bool behind in new[] { false, true }) using (FakeVxi fake = new FakeVxi { Behind = behind, Dead = behind ? 0 : 3 })
        {
            using (VxiTransport link = new VxiTransport("127.0.0.1", 1000, 1000, fake.Port)) using (ScopeClient client = new ScopeClient(link))
            {
                Equal("DHO1104", client.Identity.Model, "reply in pieces"); Equal("1,2,1", String.Join(",", client.QueryAll(new[] { "A?", "B?", "A?" })), "several questions at once"); client.Send("X 1\nY 2"); Equal("2", client.Query("B?"), "commands have no reply");
                link.Send("BLOCK?"); Equal("a\nb\nc", Encoding.ASCII.GetString(link.ReadBlock()), "line ends inside a block"); Throws<IOException>(() => client.Query("SILENT?")); Throws<InvalidOperationException>(() => client.Query("A?"));
            }
            True(fake.Commands.Contains("X 1") && fake.Commands.Contains("Y 2"), "every command arrives"); True(BecomesTrue(() => fake.Closed == fake.Dead + 1), "every link given back");
        }
    }

    // The scope never frees a link by itself. Ours is given back in every case, one of another program never.
    private static void OneLink()
    {
        using (FakeVxi fake = new FakeVxi())
        {
            Func<VxiTransport> open = () => new VxiTransport("127.0.0.1", 1000, 1000, fake.Port); Func<VxiTransport, string> note = t => (string)typeof(VxiTransport).GetProperty("Note", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(t, null);
            VxiTransport first = open(); string file = note(first); True(File.Exists(file), "note"); Throws<ScopeBusyException>(() => open()); first.Send("A?"); Equal("1", first.ReadLine(), "the first link goes on"); True(fake.Closed == 0, "a link in use stays");
            Field<TcpClient>(first, "client").Close(); first.Dispose(); Equal(0u, fake.Held, "given back on a new connection"); True(!File.Exists(file), "note removed");
            fake.Held = 77; Throws<ScopeBusyException>(() => open()); Equal(77u, fake.Held, "link of an unknown program stays");
            using (Process me = Process.GetCurrentProcess()) { File.WriteAllText(file, "77 " + me.Id + " " + me.StartTime.Ticks); Throws<ScopeBusyException>(() => open()); Equal(77u, fake.Held, "its program is still running"); File.WriteAllText(file, "76 " + me.Id + " 1"); Throws<ScopeBusyException>(() => open()); Equal(77u, fake.Held, "note about another link"); File.WriteAllText(file, "77 " + me.Id + " 1"); }
            for (fake.Stuck = 1; fake.Stuck <= 2; fake.Stuck++) { fake.Asked = 0; Task<bool> trying = Task.Run(() => { try { open().Dispose(); return false; } catch (ScopeBusyException) { return true; } }); True(trying.Wait(10000), "a link the scope never frees ends the tries"); True(trying.Result && fake.Asked >= 4 && fake.Asked <= 7, "says busy after a few tries: " + fake.Asked); } fake.Stuck = 0;
            using (open()) True(fake.Held != 77 && fake.Held != 0, "link of a killed program is given back"); Equal(0u, fake.Held, "closed"); True(!File.Exists(file), "nothing left behind");
        }
    }

    /// <summary>A demo scope whose cable can be pulled.</summary>
    private sealed class Cable : IScopeTransport
    {
        public static bool Out; public static int Tries; private readonly DemoTransport demo = new DemoTransport(); private bool dead;
        public static IScopeTransport Open(string address) { Tries++; if (Out) throw new IOException("cable is out"); return new Cable(); }
        private void Test() { dead |= Out; if (dead) throw new IOException("cable is out"); }
        public void Send(string c) { Test(); demo.Send(c); } public string ReadLine() { Test(); return demo.ReadLine(); } public byte[] ReadBlock() { Test(); return demo.ReadBlock(); } public void DiscardPending() { } public int ReadTimeout { set { } } public void Dispose() { }
    }
    private static void Retry()
    {
        Cable.Out = false; Cable.Tries = 0; using (MainForm form = new MainForm(new UserPreferences(TempFile()), Cable.Open))
        {
            form.Show(); typeof(MainForm).GetField("retryPause", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(form, 60); Field<System.Windows.Forms.Timer>(form, "poll").Interval = 100;
            Action connect = () => { Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") != null && !Field<bool>(form, "busy"), 3000, "connect"); }; connect(); ScopeClient first = Field<ScopeClient>(form, "scope"); PowerPage page = Field<PowerPage>(form, "power"); ThemeLabel line = Field<ThemeLabel>(form, "status"); Button single = Field<Button>(page, "single");
            Cable.Tries = 0; Cable.Out = true; Pump(() => Cable.Tries >= 3, 5000, "third try"); True(line.Text.Contains("yeniden deneniyor") && !single.Enabled, "says so, and nothing can be started: " + line.Text); Cable.Out = false; Pump(() => Field<ScopeClient>(form, "scope") != first && !Field<bool>(form, "polling"), 5000, "back again"); True(Field<ScopeClient>(form, "scope") != null && single.Enabled && line.Text.StartsWith("Bağlandı"), "connected again: " + line.Text);
            Cable.Tries = 0; Cable.Out = true; Pump(() => Field<ScopeClient>(form, "scope") == null, 8000, "gives up in the end"); Equal(6, Cable.Tries, "tries"); True(line.Text.Contains("Bağlantı kayboldu"), "reason: " + line.Text);
            Pump(() => !Field<bool>(form, "polling"), 2000, "idle"); Cable.Out = false; connect(); Cable.Tries = 0; Cable.Out = true; Pump(() => Cable.Tries >= 2, 5000, "trying"); Field<Button>(form, "disconnect").PerformClick(); Pump(() => !Field<bool>(form, "polling"), 3000, "stopped"); int tries = Cable.Tries; True(tries < 6 && Field<ScopeClient>(form, "scope") == null && line.Text.Contains("Bağlantı kesildi"), "disconnecting ends the tries: " + line.Text); Cable.Out = false; connect(); Pump(() => !Field<bool>(form, "polling"), 3000, "idle"); form.Close();
        }
    }
    private static void Wheel(WaveView view, int x, int y, int delta) { typeof(WaveView).GetMethod("OnMouseWheel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(view, new object[] { new MouseEventArgs(MouseButtons.None, 0, x, y, delta) }); }
    // The wheel over an axis changes only that axis, and the choice stays for the next record.
    private static void Vertical(MainForm form, PowerPage page, Action measure)
    {
        WaveView view = Field<WaveView>(page, "wave"); view.ResetView(); form.Refresh(); double count = view.Count; double[] auto = Field<double[]>(view, "automatic"); Wheel(view, 20, 40, -120); True(view.Tops[0] > auto[0] && view.Tops[1] == 0 && view.Tops[2] == 0, "voltage axis only"); Close(count, view.Count, 1e-9, "time stays"); Wheel(view, view.Width - 20, 40, -240); Close(1.21, view.Tops[1] / auto[1], 1e-6, "current axis, a tenth per notch"); Wheel(view, 20, view.Height - 60, 120); True(view.Tops[2] > 0 && view.Tops[2] < auto[2] && view.Tops[3] == 0, "active power only"); Wheel(view, view.Width - 20, view.Height - 60, -120); True(view.Tops[3] > auto[3] && view.Tops[2] < auto[2], "apparent power by itself"); Shot(form, "p7-vertical");
        double[] chosen = view.Tops; measure(); True(chosen.SequenceEqual(view.Tops), "stays for the next record"); True(Field<Button>(page, "reset").Enabled, "can be reset"); Report.Plot plot = page.MakeReport().Plots[0]; True(chosen.SequenceEqual(plot.Tops), "same in the report"); view.ResetScaleAt(new System.Drawing.Point(20, 40)); True(view.Tops[0] == 0 && view.Tops[1] > 0, "one axis automatic again"); for (int k = 0; k < 40; k++) Wheel(view, 20, 40, 120); Shot(form, "p7-closest"); Field<Button>(page, "reset").PerformClick(); True(!view.Scaled, "all automatic");
        Wheel(view, 20, 40, -120); ScopeClient client = Field<ScopeClient>(form, "scope"); string scale = client.Query(":CHANnel1:SCALe?"); client.Send(":CHANnel1:SCALe 200"); measure(); True(!view.Scaled, "another V/div on the scope starts afresh"); client.Send(":CHANnel1:SCALe " + scale); measure();
    }

    // Long records again and again over one link. This is where the plain socket of the scope fell silent.
    private static void RealLong(string address)
    {
        UserPreferences settings = new UserPreferences(TempFile()); settings.Host = address; settings.SinglePoints = 10000000; int[] pair; using (ScopeClient ask = new ScopeClient(VxiTransport.Open(address, 3000, 3000))) pair = ask.ReadState().Channels.Where(c => c.Enabled).Select(c => c.Number).Take(2).ToArray(); if (pair.Length < 2) { Console.WriteLine("      NOT TESTED: two channels have to be on"); return; } settings.SetRole(pair[0], ChannelRole.Voltage); settings.SetRole(pair[1], ChannelRole.Current); settings.VoltageChannel = pair[0]; settings.CurrentChannel = pair[1];
        using (MainForm form = new MainForm(settings, a => VxiTransport.Open(a, 3000, 3000)))
        {
            form.Show(); Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") != null && !Field<bool>(form, "busy"), 8000, "connect"); ScopeClient client = Field<ScopeClient>(form, "scope"); PowerPage page = Field<PowerPage>(form, "power"); ComboBox depth = Field<ComboBox>(page, "depth"); Field<Button[]>(form, "tabs")[2].PerformClick();
            Console.WriteLine("      link: " + Field<IScopeTransport>(client, "transport").GetType().Name); List<int> off = new List<int>(); string status = "";
            Action<string, int> measure = (points, times) =>
            {
                for (int k = 0; k < times; k++)
                {
                    PowerResult old = page.Last; string notice = ""; Action<string, Tone, string> hear = (text, tone, detail) => notice = text; page.Notice += hear; Stopwatch clock = Stopwatch.StartNew(); depth.SelectedIndex = depth.Items.IndexOf(points); longestBlock = 0; page.PressSingle(); Pump(() => !page.Working, 60000, points); page.Notice -= hear; status = page.StateText;
                    Console.WriteLine("      " + points + ": " + (page.Last == old ? "NO RESULT" : page.Last.Points + " points") + " in " + clock.ElapsedMilliseconds + " ms, longest window block " + longestBlock.ToString("0") + " ms  " + notice); True(page.Last != old, points + " failed: " + status + " " + notice); True(client == Field<ScopeClient>(form, "scope"), "link was lost");
                }
            };
            try
            {
                measure("10M", 2); if (depth.Items.Contains("25M")) measure("25M", 1); Shot(form, "l1-long");
                foreach (int c in Enumerable.Range(1, client.Identity.ChannelCount).Except(pair)) if (ScopeClient.IsOn(client.Query(":CHANnel" + c + ":DISPlay?"))) { off.Add(c); client.Send(":CHANnel" + c + ":DISPlay 0"); }
                Pump(() => depth.Items.Contains("25M"), 6000, "two channels allow more"); string offered = String.Join(",", depth.Items.Cast<string>()); Console.WriteLine("      offered with two channels: " + offered); measure("25M", 2); Equal(25000000, page.Last.Points, "the scope takes what is offered"); Shot(form, "l2-long");
            }
            finally { ScopeClient now = Field<ScopeClient>(form, "scope"); if (now != null) { foreach (int c in off) now.Send(":CHANnel" + c + ":DISPlay 1"); now.Send(":ACQuire:MDEPth 10000000"); ScopeState s = now.ReadState(); Console.WriteLine("      afterwards: " + s.EnabledCount + " channels, depth " + s.Depth + ", " + s.Trigger); } }
            Pump(() => !Field<bool>(form, "polling"), 3000, "idle"); form.Close(); Pump(() => form.IsDisposed, 8000, "close");
        }
    }
}
