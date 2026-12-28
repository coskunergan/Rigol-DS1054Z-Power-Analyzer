using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace RigolPower
{
    public sealed class ScopeIdentity
    {
        public string Maker = "", Model = "", Serial = "", Version = "";
        public static ScopeIdentity Parse(string reply)
        {
            string[] parts = (reply ?? "").Split(',').Select(p => p.Trim()).ToArray();
            if (parts.Length < 4 || parts[0].IndexOf("RIGOL", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException(I18n.T("Bu adresteki cihaz bir Rigol skop değil:") + " " + reply);
            return new ScopeIdentity { Maker = parts[0], Model = parts[1], Serial = parts[2], Version = parts[3] };
        }
        /// <summary>Rigol encodes the channel count in the last digit of the model number (DHO1104 = 4, DHO1072 = 2).</summary>
        public int ChannelCount
        {
            get
            {
                string number = new string(Model.SkipWhile(c => !Char.IsDigit(c)).TakeWhile(Char.IsDigit).ToArray());
                return number.EndsWith("2") ? 2 : 4;
            }
        }
        /// <summary>
        /// Memory depths by number of active channels, as accepted by a real DHO1104 (firmware 00.02.14).
        /// A real HDO1204 (same firmware) takes 50M, 25M and 10M with one, two and four channels, and silently stays there
        /// when asked for more. Other series were not measured, so they only get depths that are safe everywhere.
        /// </summary>
        public long[] DepthOptions(int enabledChannels)
        {
            string number = new string(Model.SkipWhile(c => !Char.IsDigit(c)).TakeWhile(Char.IsDigit).ToArray());
            bool known = number.StartsWith("1") && number.Length == 4, less = Model.StartsWith("HDO", StringComparison.OrdinalIgnoreCase);
            if (Small) known = less = true; // measured on a DHO804 (firmware 00.01.04): 50M, 25M and 10M as well
            long most = !known ? 10000000 : less ? (enabledChannels <= 1 ? 50000000 : enabledChannels == 2 ? 25000000 : 10000000) : enabledChannels <= 1 ? 100000000 : enabledChannels == 2 ? 50000000 : 25000000;
            return new long[] { 100000, 1000000, 10000000, 25000000, 50000000, 100000000 }.Where(d => d <= most).ToArray();
        }
        /// <summary>DHO800 and DHO900.</summary>
        internal bool Small { get { string number = new string(Model.SkipWhile(c => !Char.IsDigit(c)).TakeWhile(Char.IsDigit).ToArray()); return Model.StartsWith("DHO", StringComparison.OrdinalIgnoreCase) && number.Length == 3 && (number[0] == '8' || number[0] == '9'); } }
        private static readonly double[] SmallRates = { 1.25e9, 6.25e8, 3.125e8, 1.5625e8, 6.25e7, 3.125e7, 1.25e7, 6.25e6, 2.5e6, 1.25e6, 5e5, 2.5e5, 1.25e5, 1e5 }; // measured on a DHO804; slower ones cannot be reached with 100k points or more
        private static readonly double[] Rates = { 1e9, 5e8, 2.5e8, 1.25e8, 5e7, 1e7 }; // below them 1-2-5 steps
        /// <summary>
        /// The scope has no command for the sampling rate; it takes the fastest one with which the memory covers the screen.
        /// Measured on a HDO1204: 1 GSa/s with one or two channels, 500 MSa/s with more, and these steps below. For other
        /// models the plain quotient is given.
        /// </summary>
        public double RateFor(long depth, double timeScale, int channels)
        {
            double needed = depth / (10 * timeScale) * (1 + 1e-9); if (Small) { double top = channels <= 1 ? 1.25e9 : channels == 2 ? 6.25e8 : 3.125e8; return SmallRates.Where(r => r <= top && r <= needed).DefaultIfEmpty(needed).First(); } if (!Model.StartsWith("HDO", StringComparison.OrdinalIgnoreCase)) return Math.Min(needed, Model.EndsWith("DEMO") ? 2e9 : channels <= 1 ? 2e9 : channels == 2 ? 1e9 : 5e8);
            double most = channels <= 2 ? 1e9 : 5e8; foreach (double rate in Rates) if (rate <= most && rate <= needed) return rate; double unit = Math.Pow(10, Math.Floor(Math.Log10(needed))); return new[] { 5, 2, 1 }.First(f => f * unit <= needed) * unit;
        }
    }

    public sealed class ChannelState
    {
        public int Number;
        public bool Enabled, Inverted;
        public double Scale, Offset, Probe;
        public string Unit = "", Coupling = "", Bandwidth = "";
        public static string UnitSymbol(string reply)
        {
            string value = (reply ?? "").ToUpperInvariant();
            return value.StartsWith("VOLT") ? "V" : value.StartsWith("AMP") ? "A" : value.StartsWith("WATT") ? "W" : "?";
        }
    }

    public sealed class ScopeState
    {
        public ChannelState[] Channels;
        public long Depth;
        public double SampleRate, TimeScale;
        public string AcquireType = "", Trigger = "";
        public int EnabledCount { get { return Channels.Count(c => c.Enabled); } }
        public bool Acquiring { get { return Trigger == "TD" || Trigger == "AUTO" || Trigger == "RUN"; } }
    }

    /// <summary>Blocking, serialized SCPI access. Call from a worker thread.</summary>
    public sealed class ScopeClient : IDisposable
    {
        /// <summary>Start of a suggested file name, from the model the scope reports.</summary>
        public static string FilePrefix(string model) { string name = System.Text.RegularExpressions.Regex.Replace(model ?? "", "[^A-Za-z0-9-]+", "_").Trim('_'); return (name.Length > 0 ? name : "Rigol") + "_"; }
        private readonly IScopeTransport transport;
        private readonly object gate = new object();
        private volatile bool faulted;
        public ScopeIdentity Identity { get; private set; }
        public event Action<bool, string> Traffic;

        public ScopeClient(IScopeTransport link)
        {
            transport = link;
            try { Identity = ScopeIdentity.Parse(FirstReply()); transport.DiscardPending(); }
            catch (IOException error)
            {
                // The scope accepts further TCP links but answers only one of them at a time.
                transport.Dispose(); throw new IOException(I18n.T("Skop yanıt vermiyor. Başka bir program skopa bağlı olabilir."), error);
            }
            catch { transport.Dispose(); throw; }
        }

        // The scope delivers replies left over from an abandoned link to the next one. Skip them until
        // something shaped like an identity (four comma separated fields) arrives.
        private string FirstReply()
        {
            string reply = Query("*IDN?");
            for (int skipped = 0; skipped < 200 && reply.Split(',').Length < 4; skipped++) reply = Exchange(() => transport.ReadLine());
            return reply;
        }
        private void Report(bool sent, string text) { Action<bool, string> handler = Traffic; if (handler != null) handler(sent, text); }

        // A failed exchange can leave a late reply in the stream, which would then answer
        // the next question. The link is therefore never reused after an error.
        private T Exchange<T>(Func<T> work)
        {
            lock (gate)
            {
                if (faulted) throw new InvalidOperationException(I18n.T("Skop bağlantısı kapalı."));
                try { return work(); }
                catch { faulted = true; throw; }
            }
        }
        public void Send(string command) { Exchange(() => { Report(true, command); transport.Send(command); return 0; }); }
        public string Query(string command)
        {
            return Exchange(() => { Report(true, command); transport.Send(command); string reply = transport.ReadLine(); Report(false, reply); return reply; });
        }
        /// <summary>Sends all questions in one packet. Much faster than waiting for every reply in turn.</summary>
        public string[] QueryAll(IList<string> commands)
        {
            return Exchange(() =>
            {
                foreach (string command in commands) Report(true, command);
                transport.Send(String.Join("\n", commands)); string[] replies = new string[commands.Count];
                for (int i = 0; i < replies.Length; i++) { replies[i] = transport.ReadLine(); Report(false, replies[i]); }
                return replies;
            });
        }
        /// <summary>The scope's screen as a PNG file, about half a second.</summary>
        public byte[] ReadScreen()
        {
            return Exchange(() =>
            {
                Report(true, ":DISPlay:DATA?"); transport.Send(":DISPlay:DATA?"); byte[] data = transport.ReadBlock(); Report(false, "PNG, " + data.Length + " B");
                if (data.Length < 8 || data[0] != 0x89 || data[1] != 80 || data[2] != 78 || data[3] != 71) throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi."));
                return data;
            });
        }
        /// <summary>
        /// Raw samples of a stopped scope, 16 bit. The scope only accepts a read range after the mode was left and entered
        /// again; otherwise the range of an earlier, longer record stays in force. Count 0 reads the whole record.
        /// </summary>
        public ushort[] ReadRaw(int channel, long first, long count, out string preamble)
        {
            string text = null; ushort[] codes = null; for (int attempt = 1; codes == null; attempt++) { if (attempt == 3) throw new GarbledException(); /* outside Exchange: the link is empty and still good */ codes = Exchange(() =>
            {
              try
              {
                string ask = ":WAVeform:SOURce CHANnel" + channel + "\n:WAVeform:FORMat WORD\n:WAVeform:MODE NORMal\n:WAVeform:MODE RAW\n"
                    + (count > 0 ? ":WAVeform:STARt " + first + "\n:WAVeform:STOP " + (first + count - 1) + "\n" : "") + ":WAVeform:PREamble?";
                Report(true, ask.Replace("\n", " ; ")); transport.Send(ask); text = transport.ReadLine(); Report(false, text);
                Report(true, ":WAVeform:DATA?"); transport.Send(":WAVeform:DATA?"); byte[] data = transport.ReadBlock(); Report(false, "WORD, " + data.Length + " B"); if (data.Length == 0 || count > 0 && data.Length != 2 * count || text.Split((char)44).Length != 10) throw new GarbledException();
                ushort[] words = new ushort[data.Length / 2]; Buffer.BlockCopy(data, 0, words, 0, words.Length * 2); return words;
              }
              catch (GarbledException) { Report(false, "?"); transport.DiscardPending(); System.Threading.Thread.Sleep(150); return null; } // a DHO804 sends nothing or too much when it is asked too early
            }); }
            preamble = text; return codes;
        }
        public int ReadTimeout { set { lock (gate) if (!faulted) transport.ReadTimeout = value; } }
        public double QueryNumber(string command) { return Number(command, Query(command)); }
        public static double Number(string command, string reply)
        {
            double value;
            if (!Double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new FormatException(I18n.T("Skop yanıtı sayıya çevrilemedi:") + " " + command + " → " + reply);
            return value;
        }

        public ScopeState ReadState()
        {
            string[] fields = { "DISPlay?", "SCALe?", "PROBe?", "UNITs?", "OFFSet?", "COUPling?", "BWLimit?", "INVert?" };
            List<string> ask = new List<string> { ":ACQuire:MDEPth?", ":ACQuire:SRATe?", ":TIMebase:MAIN:SCALe?", ":ACQuire:TYPE?", ":TRIGger:STATus?" };
            for (int i = 1; i <= Identity.ChannelCount; i++) foreach (string field in fields) ask.Add(":CHANnel" + i + ":" + field);
            string[] reply = QueryAll(ask); double shifted; if (Double.TryParse(reply[3], NumberStyles.Float, CultureInfo.InvariantCulture, out shifted)) { faulted = true; throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi.")); } /* the mode is a word; a number means that the replies no longer belong to their questions */ Func<int, double> number = i => Number(ask[i], reply[i]);
            ScopeState state = new ScopeState
            {
                Depth = (long)number(0), SampleRate = number(1), TimeScale = number(2), AcquireType = reply[3], Trigger = reply[4], Channels = new ChannelState[Identity.ChannelCount]
            };
            for (int i = 0; i < state.Channels.Length; i++)
            {
                int at = 5 + i * fields.Length;
                state.Channels[i] = new ChannelState
                {
                    Number = i + 1, Enabled = IsOn(reply[at]), Scale = number(at + 1), Probe = number(at + 2), Unit = ChannelState.UnitSymbol(reply[at + 3]),
                    Offset = number(at + 4), Coupling = reply[at + 5], Bandwidth = reply[at + 6], Inverted = IsOn(reply[at + 7])
                };
            }
            return state;
        }
        public static bool IsOn(string reply) { return reply == "1" || reply.Equals("ON", StringComparison.OrdinalIgnoreCase); }

        /// <summary>Lets a running exchange finish first, because the scope would hand its replies to the next link.</summary>
        public void Dispose()
        {
            bool idle = Monitor.TryEnter(gate, 1500);
            try { faulted = true; transport.Dispose(); } finally { if (idle) Monitor.Exit(gate); }
        }
    }
}
