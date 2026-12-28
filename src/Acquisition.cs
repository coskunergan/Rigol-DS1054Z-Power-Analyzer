using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace RigolPower
{
    /// <summary>Samples of one channel, kept in the 16 bit form of the scope so that long records fit in memory.</summary>
    public sealed class Wave
    {
        public const double CodesPerDiv = 7500; // measured: 20 V/div gives 2.667 mV per code
        public int Channel;
        public ushort[] Codes;
        public double Step, Zero, Interval, Scale, Span; // Span: seconds on the screen of the scope; the record can be longer
        public string Unit = "";
        public double this[int i] { get { return (Codes[i] - Zero) * Step; } }
        /// <summary>The preamble has ten fields: format, type, points, count, x step, x origin, x reference, y step, y origin, y reference.</summary>
        public static Wave FromPreamble(string preamble, ushort[] codes)
        {
            string[] f = (preamble ?? "").Split(','); if (f.Length < 10 || codes.Length == 0) throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi."));
            Func<int, double> n = i => ScopeClient.Number("PREamble", f[i]); Wave wave = new Wave { Codes = codes, Interval = n(4), Step = n(7), Zero = n(8) + n(9) };
            if (!(wave.Interval > 0) || !(wave.Step > 0)) throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi.")); return wave;
        }
        public void Limits(out ushort low, out ushort high) { low = UInt16.MaxValue; high = 0; foreach (ushort c in Codes) { if (c < low) low = c; if (c > high) high = c; } }
    }

    /// <summary>A channel that is off has no samples; asking for them would leave the scope silent.</summary>
    public sealed class ChannelOffException : Exception { public ChannelOffException(int channel) : base(String.Format(I18n.T("CH{0} skopta kapalı."), channel)) { } }

    /// <summary>
    /// Takes complete, new records from the scope and puts its settings back afterwards. Blocking; use from a worker thread.
    /// Measured on a DHO1104: RUN followed by STOP can return the previous record again, SINGle never does once the status
    /// has been seen to leave STOP. A read during an acquisition gets no answer at all.
    /// </summary>
    public sealed class ScopeSession
    {
        private const int Chunk = 1000000, NormalTimeout = 3000;
        public const double SlowestTimeBase = 1;
        private const string SweepKey = ":TRIGger:SWEep"; // stays at "single" when a record is given up
        private static readonly string[] Kept = { SweepKey, ":TIMebase:ROLL", ":WAVeform:SOURce", ":WAVeform:FORMat", ":WAVeform:MODE" };
        private readonly string[] before = new string[Kept.Length];
        private readonly string mode; // leaving the roll mode (50 ms/div and slower) makes the scope forget a mode chosen in it
        private readonly long depthBefore;
        private readonly bool stoppedBefore;
        private long wanted, accepted;
        private double longest;
        private ushort[] previous;
        public ScopeClient Client { get; private set; }
        /// <summary>The depth the scope really took; with more channels on it silently stays at a smaller one.</summary>
        public long Depth { get { return accepted; } }

        public ScopeSession(ScopeClient client)
        {
            Client = client; Patient(10 * client.QueryNumber(":TIMebase:MAIN:SCALe?")); string[] reply = client.QueryAll(Kept.Select(k => k + "?").Concat(new[] { ":ACQuire:MDEPth?", ":TRIGger:STATus?", ":ACQuire:TYPE?" }).ToArray()); mode = reply[Kept.Length + 2];
            Array.Copy(reply, before, Kept.Length); depthBefore = (long)ScopeClient.Number(":ACQuire:MDEPth?", reply[Kept.Length]); stoppedBefore = reply[Kept.Length + 1] == "STOP";
            // For about 0.2 s after a change of depth a running scope says STOP as well. Believing it would leave the scope stopped.
            for (System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); stoppedBefore && clock.ElapsedMilliseconds < 1000; Thread.Sleep(20)) stoppedBefore = client.Query(":TRIGger:STATus?") == "STOP";
        }

        /// <summary>On a slow time base the scope answers late, after a change of settings too (measured: 6.3 s at 200 ms/div). Holds until Restore; a slower screen from before still counts there.</summary>
        private void Patient(double span) { longest = Math.Max(longest, Math.Min(span, 10 * SlowestTimeBase)); Client.ReadTimeout = NormalTimeout + (int)(longest * 4000); }

        // With some sets of channels the raw memory comes from other channels than asked for, although the screen is right. Seen
        // on a HDO1204, firmware 00.02.14, by comparing with the screen: with only CH3 on its record is that of CH2, with
        // CH2, CH3 and CH4 on each gives the record of the one before it. These sets are right.
        private static readonly string[] Safe = { "1", "2", "12", "23", "24", "123", "1234" };
        internal static bool IsSafe(int[] on) { return on.Length == 0 || Safe.Contains(String.Concat(on)); }
        /// <summary>The smallest set with these channels that gives every channel its own record.</summary>
        public static int[] Complete(int[] on, int channels) { int[] sorted = on.OrderBy(c => c).ToArray(); return IsSafe(sorted) ? sorted : Safe.Select(s => s.Select(c => c - (char)48).ToArray()).Where(s => s.Max() <= channels && sorted.All(s.Contains)).OrderBy(s => s.Length).DefaultIfEmpty(sorted).First(); }
        private void MakeSafe()
        {
            int[] all = Enumerable.Range(1, Client.Identity.ChannelCount).ToArray(); string[] shown = Client.QueryAll(all.Select(c => ":CHANnel" + c + ":DISPlay?").ToArray()); int[] on = all.Where(c => ScopeClient.IsOn(shown[c - 1])).ToArray(); foreach (int c in Complete(on, all.Length).Except(on)) { if (!woken.Contains(c)) woken.Add(c); fillers.Add(c); Client.Send(":CHANnel" + c + ":DISPlay 1"); }
        }
        private readonly List<int> woken = new List<int>(), fillers = new List<int>(); // fillers: nobody asked for them, for the user they are still off
        /// <summary>Turns channels on until Restore. Returns them together with those that were on before.</summary>
        public int[] Wake(int[] wanted)
        {
            int[] all = Enumerable.Range(1, Client.Identity.ChannelCount).ToArray(); string[] on = Client.QueryAll(all.Select(c => ":CHANnel" + c + ":DISPlay?").ToArray());
            foreach (int c in wanted) if (!ScopeClient.IsOn(on[c - 1]) && !woken.Contains(c)) { woken.Add(c); Client.Send(":CHANnel" + c + ":DISPlay 1"); } return all.Where(c => ScopeClient.IsOn(on[c - 1]) || wanted.Contains(c)).ToArray();
        }

        /// <summary>The scope keeps triggering by itself afterwards, whatever it did before.</summary>
        public void LeaveAutomatic() { before[0] = "AUTO"; }

        /// <summary>The depth can only be changed while the scope runs. Slow time bases force a larger one, which is accepted.</summary>
        public void SetDepth(long points)
        {
            MakeSafe(); wanted = points; Client.Send(":RUN\n:TIMebase:ROLL 0\n:ACQuire:TYPE " + mode + "\n:ACQuire:MDEPth " + points.ToString(CultureInfo.InvariantCulture));
            accepted = (long)Client.QueryNumber(":ACQuire:MDEPth?");
        }

        public Wave[] Capture(int[] channels, CancellationToken stop, Action<double> progress)
        {
            List<string> ask = new List<string> { ":TIMebase:MAIN:SCALe?", ":ACQuire:MDEPth?" }; foreach (int c in channels) { ask.Add(":CHANnel" + c + ":DISPlay?"); ask.Add(":CHANnel" + c + ":UNITs?"); ask.Add(":CHANnel" + c + ":SCALe?"); }
            string[] state = Client.QueryAll(ask); double span = 10 * ScopeClient.Number(ask[0], state[0]);
            if (span > 10 * SlowestTimeBase * 1.001) throw new InvalidOperationException(I18n.T("Zaman tabanı ölçüm için çok yavaş. En çok 1 s/div olabilir."));
            for (int i = 0; i < channels.Length; i++) if (!ScopeClient.IsOn(state[2 + 3 * i]) || fillers.Contains(channels[i])) throw new ChannelOffException(channels[i]);
            Patient(span); if ((long)ScopeClient.Number(ask[1], state[1]) != accepted) SetDepth(wanted); // somebody changed it on the scope
            int empty = 0; for (int attempt = 0; ; attempt++)
            {
                bool seen = WaitForRecord(span, stop); if (Client.Identity.Small) Settle(span, stop); Wave[] waves = new Wave[channels.Length];
                try
                {
                  for (int i = 0; i < channels.Length; i++)
                  {
                    if (!ScopeClient.IsOn(Client.Query(ask[2 + 3 * i]))) throw new ChannelOffException(channels[i]);
                    int index = i; waves[i] = Read(channels[i], accepted, stop, part => { if (progress != null) progress((index + part) / channels.Length); });
                    waves[i].Channel = channels[i]; waves[i].Span = span; waves[i].Unit = ChannelState.UnitSymbol(state[3 + 3 * i]); waves[i].Scale = ScopeClient.Number(ask[4 + 3 * i], state[4 + 3 * i]);
                  }
                }
                catch (GarbledException) { if (++empty == 5) throw; attempt--; Client.Send(":RUN"); Thread.Sleep(500); continue; } // now and then a DHO804 has no data for a record, however often it is asked; after running for a moment the next one is fine (measured)
                bool repeated = !seen && previous != null && previous.SequenceEqual(waves[0].Codes); previous = waves[0].Codes;
                if (!repeated) return waves;
                if (attempt == 2) throw new TimeoutException(I18n.T("Skop yeni ölçüm almadı."));
            }
        }

        // Measured on a DHO804: read at once, the first block is empty or followed by old data. It may also say STOP too early.
        private void Settle(double span, CancellationToken stop)
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            do { Thread.Sleep(150); stop.ThrowIfCancellationRequested(); } while (Client.Query(":TRIGger:STATus?") != "STOP" && clock.Elapsed.TotalSeconds < 2 + 3 * span);
        }

        // True when the acquisition was seen to start. A very short one can end between two questions.
        private bool WaitForRecord(double span, CancellationToken stop)
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); double screen = span * 1000, force = 0, again = 1000 + 3 * screen; bool left = false; Client.Send(":SINGle");
            while (true)
            {
                stop.ThrowIfCancellationRequested(); string status = Client.Query(":TRIGger:STATus?"); double now = clock.Elapsed.TotalMilliseconds;
                if (status != "STOP") left = true; else if (left) return true; else if (now > 400 + 2 * screen) return false;
                // Which moment is recorded does not matter for the calculation, so a missing trigger must not delay it.
                // Sometimes the scope is not ready for the first force yet, so it is repeated.
                if (status == "WAIT" && now >= force) { Client.Send(":TFORce"); force = now + Math.Max(150, 1.5 * screen); }
                if (Client.Identity.Small && status != "STOP" && status != "WAIT" && now > again) { Client.Send(":SINGle"); again = now + 1000 + 3 * screen; } // a DHO804 sometimes misses it and goes on running
                if (now > 5000 + 5 * screen) throw new TimeoutException(I18n.T("Skop ölçümü tamamlamadı."));
                Thread.Sleep(4);
            }
        }
        private Wave Read(int channel, long points, CancellationToken stop, Action<double> progress)
        {
            string preamble; if (points <= Chunk) { ushort[] codes = Client.ReadRaw(channel, 0, 0, out preamble); progress(1); return Wave.FromPreamble(preamble, codes); }
            ushort[] all = new ushort[points]; long at = 0; Wave wave = null;
            while (at < points)
            {
                stop.ThrowIfCancellationRequested(); long count = Math.Min(Chunk, points - at); ushort[] part = Client.ReadRaw(channel, at + 1, count, out preamble);
                if (part.Length != count) throw new IOException(I18n.T("Skoptan beklenmeyen veri geldi.")); if (wave == null) wave = Wave.FromPreamble(preamble, part);
                Array.Copy(part, 0, all, at, count); at += count; progress((double)at / points);
            }
            wave.Codes = all; return wave;
        }

        /// <summary>
        /// Puts everything back. The depth comes last because it depends on the other settings, and as a plain number because
        /// the scope refuses its own "5.000E+07". May be repeated on a new link when the old one broke.
        /// </summary>
        public void Restore(ScopeClient client)
        {
            Client = client; Patient(0);
            try
            {
                List<string> commands = woken.Select(c => ":CHANnel" + c + ":DISPlay 0").Concat(Kept.Select((k, i) => k + " " + before[i])).ToList(); commands.Add(":ACQuire:TYPE " + mode); commands.Add(":RUN"); client.Send(String.Join("\n", commands));
                int on = client.QueryAll(Enumerable.Range(1, client.Identity.ChannelCount).Select(c => ":CHANnel" + c + ":DISPlay?").ToArray()).Count(ScopeClient.IsOn);
                // More channels may be on now than before; then the largest possible depth is the closest one.
                foreach (long depth in new[] { depthBefore }.Concat(client.Identity.DepthOptions(on).Where(d => d < depthBefore).Reverse()))
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        client.Send(":ACQuire:MDEPth " + depth.ToString(CultureInfo.InvariantCulture)); if (Math.Abs(client.QueryNumber(":ACQuire:MDEPth?") - depth) < depth * 0.001) { if (stoppedBefore) client.Send(":STOP"); return; }
                        Thread.Sleep(120);
                    }
                throw new InvalidOperationException(I18n.T("Skopun bellek derinliği geri yüklenemedi."));
            }
            finally { try { client.ReadTimeout = NormalTimeout; } catch (IOException) { } catch (ObjectDisposedException) { } }
        }
    }
}