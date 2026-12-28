using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media;
using Color = System.Drawing.Color;

namespace RigolPower
{
    /// <summary>
    /// A small PDF writer: lines, areas and text on A4 pages, measured in points from the top left corner. Only the used
    /// letters of the font are embedded, so Turkish and Greek letters look the same everywhere.
    /// </summary>
    public sealed class PdfFile
    {
        public const float Width = 595, Height = 842;
        private sealed class Face
        {
            public string Name; public GlyphTypeface Type; public readonly SortedDictionary<ushort, int> Used = new SortedDictionary<ushort, int>(); // glyph and its letter
            public ushort Glyph(char c) { ushort g; if (!Type.CharacterToGlyphMap.TryGetValue(c, out g)) { c = '?'; g = Type.CharacterToGlyphMap[c]; } Used[g] = c; return g; }
        }
        private readonly Face plain = Load("F1", "segoeui.ttf", "arial.ttf"), bold = Load("F2", "segoeuib.ttf", "arialbd.ttf");
        private readonly List<StringBuilder> pages = new List<StringBuilder>(); private StringBuilder page;
        public int Pages { get { return pages.Count; } }

        private static Face Load(string name, params string[] files)
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file = files.Select(f => Path.Combine(folder, f)).FirstOrDefault(File.Exists); if (file == null) throw new IOException(I18n.T("PDF için yazı tipi bulunamadı.")); return new Face { Name = name, Type = new GlyphTypeface(new Uri(file)) };
        }
        public void NewPage() { page = new StringBuilder("1 j 1 J\n"); pages.Add(page); }
        /// <summary>Goes back to an earlier page, for example for the page numbers.</summary>
        public void Select(int index) { page = pages[index]; }

        private static string N(double x) { return x.ToString("0.##", CultureInfo.InvariantCulture); }
        private static string Paint(Color c, string operation) { return (c.R / 255.0).ToString("0.###", CultureInfo.InvariantCulture) + " " + (c.G / 255.0).ToString("0.###", CultureInfo.InvariantCulture) + " " + (c.B / 255.0).ToString("0.###", CultureInfo.InvariantCulture) + " " + operation + " "; }
        private static string P(PointF p) { return N(p.X) + " " + N(Height - p.Y) + " "; }
        private static string Path_(IList<PointF> points) { StringBuilder s = new StringBuilder(P(points[0]) + "m "); for (int k = 1; k < points.Count; k++) s.Append(P(points[k])).Append("l "); return s.ToString(); }
        public void Lines(IList<PointF> points, Color color, float width, bool dashed = false) { if (points.Count > 1) page.Append(Paint(color, "RG") + N(width) + " w " + (dashed ? "[3 3] 0 d " : "") + Path_(points) + "S" + (dashed ? " [] 0 d" : "") + "\n"); }
        public void Line(float x1, float y1, float x2, float y2, Color color, float width) { Lines(new[] { new PointF(x1, y1), new PointF(x2, y2) }, color, width); }
        public void Fill(IList<PointF> points, Color color) { page.Append(Paint(color, "rg") + Path_(points) + "f\n"); }
        public void Fill(RectangleF r, Color color) { page.Append(Paint(color, "rg") + N(r.X) + " " + N(Height - r.Bottom) + " " + N(r.Width) + " " + N(r.Height) + " re f\n"); }
        public void Circle(PointF c, float radius, Color color, float width) { Lines(Enumerable.Range(0, 73).Select(k => new PointF(c.X + radius * (float)Math.Cos(k * Math.PI / 36), c.Y + radius * (float)Math.Sin(k * Math.PI / 36))).ToArray(), color, width); }
        public void Clip(RectangleF r) { page.Append("q " + N(r.X) + " " + N(Height - r.Bottom) + " " + N(r.Width) + " " + N(r.Height) + " re W n\n"); }
        public void EndClip() { page.Append("Q\n"); }

        public float Measure(string text, float size, bool strong = false) { Face f = strong ? bold : plain; return (float)text.Sum(c => f.Type.AdvanceWidths[f.Glyph(c)]) * size; }
        /// <summary>One line of text; y is its upper edge. Align: 0 from x to the right, 1 centered on x, 2 ending at x.</summary>
        public void Text(string text, float x, float y, float size, Color color, bool strong = false, int align = 0)
        {
            if (text.Length == 0) return; Face f = strong ? bold : plain; if (align > 0) x -= Measure(text, size, strong) * align / 2; StringBuilder glyphs = new StringBuilder(); foreach (char c in text) glyphs.Append(f.Glyph(c).ToString("X4"));
            page.Append("BT " + Paint(color, "rg") + "/" + f.Name + " " + N(size) + " Tf " + N(x) + " " + N(Height - y - size * 0.95) + " Td <" + glyphs + "> Tj ET\n");
        }
        /// <summary>Breaks a text into lines that fit the width.</summary>
        public List<string> Wrap(string text, float width, float size)
        {
            List<string> lines = new List<string>(); string line = ""; foreach (string word in text.Split(' ')) { string longer = line.Length == 0 ? word : line + " " + word; if (line.Length > 0 && Measure(longer, size) > width) { lines.Add(line); line = word; } else line = longer; } lines.Add(line); return lines;
        }

        // ----- file -----
        private static byte[] Ascii(string text) { return Encoding.ASCII.GetBytes(text); }
        private static byte[] Pack(byte[] data)
        {
            using (MemoryStream packed = new MemoryStream())
            {
                packed.WriteByte(0x78); packed.WriteByte(0x9C); using (DeflateStream deflate = new DeflateStream(packed, CompressionLevel.Optimal, true)) deflate.Write(data, 0, data.Length); uint a = 1, b = 0; foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                packed.Write(new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a }, 0, 4); return packed.ToArray();
            }
        }
        private static string Unicode(string text) { return "<FEFF" + String.Concat(Encoding.BigEndianUnicode.GetBytes(text).Select(b => b.ToString("X2"))) + ">"; }

        public void Save(string file, string title)
        {
            List<byte[]> objects = new List<byte[]>(); Func<int> reserve = () => { objects.Add(null); return objects.Count; }; Action<int, string> put = (id, text) => objects[id - 1] = Ascii(text);
            Func<byte[], string, int> stream = (data, extra) => { byte[] packed = Pack(data); int id = reserve(); objects[id - 1] = Ascii("<</Filter/FlateDecode/Length " + packed.Length + extra + ">>stream\n").Concat(packed).Concat(Ascii("\nendstream")).ToArray(); return id; };
            int catalog = reserve(), tree = reserve(), info = reserve(); string fonts = "";
            foreach (Face f in new[] { plain, bold })
            {
                if (f.Used.Count == 0) continue; byte[] subset = f.Type.ComputeSubset(f.Used.Keys.ToList()); int data = stream(subset, "/Length1 " + subset.Length); string name = "RPAAAA+" + (f == bold ? "ReportBold" : "Report");
                int descriptor = reserve(); put(descriptor, "<</Type/FontDescriptor/FontName/" + name + "/Flags 32/FontBBox[-600 -400 2000 1200]/ItalicAngle 0/Ascent " + N(f.Type.Baseline * 1000) + "/Descent " + N((f.Type.Baseline - f.Type.Height) * 1000) + "/CapHeight " + N(f.Type.CapsHeight * 1000) + "/StemV 80/FontFile2 " + data + " 0 R>>");
                int letters = reserve(); put(letters, "<</Type/Font/Subtype/CIDFontType2/BaseFont/" + name + "/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/FontDescriptor " + descriptor + " 0 R/CIDToGIDMap/Identity/W[" + String.Concat(f.Used.Keys.Select(g => g + "[" + N(f.Type.AdvanceWidths[g] * 1000) + "]")) + "]>>");
                StringBuilder map = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Map def /CMapType 2 def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n"); foreach (KeyValuePair<ushort, int> u in f.Used) map.Append("1 beginbfchar <" + u.Key.ToString("X4") + "> <" + u.Value.ToString("X4") + "> endbfchar\n"); map.Append("endcmap end end"); int unicode = stream(Ascii(map.ToString()), "");
                int font = reserve(); put(font, "<</Type/Font/Subtype/Type0/BaseFont/" + name + "/Encoding/Identity-H/DescendantFonts[" + letters + " 0 R]/ToUnicode " + unicode + " 0 R>>"); fonts += "/" + f.Name + " " + font + " 0 R";
            }
            List<int> sheets = new List<int>(); foreach (StringBuilder content in pages) { int body = stream(Ascii(content.ToString()), ""), sheet = reserve(); put(sheet, "<</Type/Page/Parent " + tree + " 0 R/MediaBox[0 0 " + N(Width) + " " + N(Height) + "]/Resources<</Font<<" + fonts + ">>>>/Contents " + body + " 0 R>>"); sheets.Add(sheet); }
            put(catalog, "<</Type/Catalog/Pages " + tree + " 0 R>>"); put(tree, "<</Type/Pages/Count " + sheets.Count + "/Kids[" + String.Join(" ", sheets.Select(s => s + " 0 R")) + "]>>"); put(info, "<</Title" + Unicode(title) + "/Producer(Rigol Power Analyzer)>>");
            ExcelFile.Finish(file, target =>
            {
                long at = 0; Action<byte[]> write = bytes => { target.Write(bytes, 0, bytes.Length); at += bytes.Length; }; List<long> places = new List<long>(); write(Ascii("%PDF-1.5\n%").Concat(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 10 }).ToArray());
                for (int k = 0; k < objects.Count; k++) { places.Add(at); write(Ascii((k + 1) + " 0 obj\n")); write(objects[k]); write(Ascii("\nendobj\n")); }
                long table = at; write(Ascii("xref\n0 " + (objects.Count + 1) + "\n0000000000 65535 f \n" + String.Concat(places.Select(p => p.ToString("D10") + " 00000 n \n")) + "trailer\n<</Size " + (objects.Count + 1) + "/Root " + catalog + " 0 R/Info " + info + " 0 R>>\nstartxref\n" + table + "\n%%EOF\n"));
            });
        }
    }
}
