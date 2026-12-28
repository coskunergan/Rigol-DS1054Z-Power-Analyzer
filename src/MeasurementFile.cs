using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace RigolPower
{
    /// <summary>
    /// A measurement on disk: the samples as the scope delivered them, not the results. Opening calculates again, so an old
    /// file gains from every later improvement of the program.
    /// </summary>
    public sealed class SavedMeasurement
    {
        public const string Extension = "rpa", Power = "Power", Efficiency = "Efficiency", ThreePhase = "ThreePhase", Spectrum = "Spectrum";
        /// <summary>One record: two channels (one may be missing) or four; for a spectrum every channel at its own place, any may be missing.</summary>
        public sealed class Part
        {
            public int Slot; public DateTime Taken; public string Mode = "", Device = ""; public bool Demo; public Wave[] Waves;
            public static Part Of(int slot, PowerResult r, params SignalResult[] signals) { return new Part { Slot = slot, Taken = r.Taken, Mode = r.Mode, Device = r.Device, Demo = r.Demo, Waves = signals.Select(s => s == null ? null : s.Wave).ToArray() }; }
            /// <summary>Gives a result that was calculated again its origin back.</summary>
            public void Mark(PowerResult r) { r.Taken = Taken; r.Mode = Mode; r.Device = Device; r.Demo = Demo; r.Opened = true; }
        }
        public string Kind; public readonly List<Part> Parts = new List<Part>();

        private const int Block = 1 << 20, MostPoints = 200000000;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RigolPower1\n");

        public void Save(string file, Action<double> progress)
        {
            ExcelFile.Finish(file, stream =>
            {
                double all = Math.Max(1, Parts.Sum(p => p.Waves.Sum(w => w == null ? 0L : w.Codes.Length))), done = 0; stream.Write(Magic, 0, Magic.Length); stream.Write(new byte[8], 0, 8); // room for the length of the file, a missing end is not noticed otherwise
                using (BinaryWriter w = new BinaryWriter(new BufferedStream(new GZipStream(stream, CompressionLevel.Fastest, true), 1 << 16), Encoding.UTF8))
                {
                    w.Write(Kind); w.Write(Parts.Count); byte[] bytes = new byte[2 * Block];
                    foreach (Part p in Parts)
                    {
                        w.Write(p.Slot); w.Write(p.Taken.Ticks); w.Write(p.Mode); w.Write(p.Device); w.Write(p.Demo); w.Write(p.Waves.Length);
                        foreach (Wave v in p.Waves)
                        {
                            w.Write(v != null); if (v == null) continue; w.Write(v.Channel); w.Write(v.Unit); foreach (double x in new[] { v.Step, v.Zero, v.Interval, v.Scale, v.Span }) w.Write(x); w.Write(v.Codes.Length);
                            for (int at = 0; at < v.Codes.Length; at += Block) { int n = Math.Min(Block, v.Codes.Length - at); Buffer.BlockCopy(v.Codes, 2 * at, bytes, 0, 2 * n); w.Write(bytes, 0, 2 * n); done += n; progress(done / all); }
                        }
                    }
                }
                byte[] length = BitConverter.GetBytes(stream.Length); stream.Position = Magic.Length; stream.Write(length, 0, 8);
            });
        }

        /// <summary>Throws an IOException with a reason for the user when the file is no measurement or damaged.</summary>
        public static SavedMeasurement Load(string file, Action<double> progress)
        {
            try { using (FileStream stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) return Read(stream, progress); }
            catch (Exception error) { if (error is InvalidDataException || error is EndOfStreamException || error is ArgumentException || error is FormatException || error is OverflowException) throw new IOException(I18n.T("Dosya bir ölçüm kaydı değil veya bozuk."), error); throw; }
        }
        private static void Must(bool valid) { if (!valid) throw new InvalidDataException(); }
        private static bool Positive(double x) { return x > 0 && !Double.IsInfinity(x); }
        private static SavedMeasurement Read(FileStream stream, Action<double> progress)
        {
            byte[] head = new byte[Magic.Length + 8]; int got = 0, more; while (got < head.Length && (more = stream.Read(head, got, head.Length - got)) > 0) got += more; Must(got == head.Length && head.Take(Magic.Length).SequenceEqual(Magic) && BitConverter.ToInt64(head, Magic.Length) == stream.Length);
            using (BinaryReader r = new BinaryReader(new BufferedStream(new GZipStream(stream, CompressionMode.Decompress), 1 << 16), Encoding.UTF8))
            {
                SavedMeasurement m = new SavedMeasurement { Kind = r.ReadString() }; Must(m.Kind == Power || m.Kind == Efficiency || m.Kind == ThreePhase || m.Kind == Spectrum); int parts = r.ReadInt32(), channels = m.Kind == Power ? 2 : 4; Must(parts >= 1 && parts <= (m.Kind == Efficiency ? 4 : 1)); byte[] bytes = new byte[2 * Block];
                for (int k = 0; k < parts; k++)
                {
                    Part p = new Part { Slot = r.ReadInt32(), Taken = new DateTime(r.ReadInt64()), Mode = r.ReadString(), Device = r.ReadString(), Demo = r.ReadBoolean() }; Must(p.Slot >= 0 && p.Slot < 4 && m.Parts.All(o => o.Slot != p.Slot) && r.ReadInt32() == channels); p.Waves = new Wave[channels];
                    for (int c = 0; c < channels; c++)
                    {
                        if (!r.ReadBoolean()) continue; Wave v = p.Waves[c] = new Wave { Channel = r.ReadInt32(), Unit = r.ReadString(), Step = r.ReadDouble(), Zero = r.ReadDouble(), Interval = r.ReadDouble(), Scale = r.ReadDouble(), Span = r.ReadDouble() }; int length = r.ReadInt32();
                        Must(v.Channel >= 1 && v.Channel <= 4 && Positive(v.Step) && Positive(v.Interval) && Positive(v.Scale) && v.Span >= 0 && !Double.IsNaN(v.Zero) && !Double.IsInfinity(v.Zero) && !Double.IsInfinity(v.Span) && length > 0 && length <= MostPoints); v.Codes = new ushort[length];
                        for (int at = 0; at < length; at += Block) { int n = 2 * Math.Min(Block, length - at); for (int have = 0; have < n;) { int part = r.Read(bytes, have, n - have); if (part == 0) throw new EndOfStreamException(); have += part; } Buffer.BlockCopy(bytes, 0, v.Codes, 2 * at, n); progress((double)stream.Position / stream.Length); }
                    }
                    Wave[] present = p.Waves.Where(v => v != null).ToArray(); Must(present.Length > 0 && (channels == 2 || m.Kind == Spectrum || present.Length == 4) && present.All(v => v.Codes.Length == present[0].Codes.Length)); m.Parts.Add(p);
                }
                Must(r.Read(bytes, 0, 1) == 0); return m; // reading to the end also checks the sum of the compressed data
            }
        }
    }
}
