using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace RigolPower
{
    /// <summary>
    /// Writes a measurement as an .xlsx workbook without Excel: the samples as numbers, and a summary in which Excel
    /// formulas repeat the calculation, so that it can be checked and continued by hand.
    /// </summary>
    public static class ExcelFile
    {
        public const int MostRows = 1000000; // a sheet ends at 1,048,576
        private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Package = "http://schemas.openxmlformats.org/package/2006/";

        private static string Number(double x) { return Double.IsNaN(x) || Double.IsInfinity(x) ? "" : x.ToString("R", CultureInfo.InvariantCulture); }
        private static string Text(string at, string text, int style) { return "<c r=\"" + at + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">" + SecurityElement.Escape(text) + "</t></is></c>"; }
        private static string Value(string at, double x, int style) { return Double.IsNaN(x) ? "" : "<c r=\"" + at + "\" s=\"" + style + "\"><v>" + Number(x) + "</v></c>"; }
        private static string Formula(string at, string formula, double x) { return "<c r=\"" + at + "\" s=\"2\"><f>" + SecurityElement.Escape(formula) + "</f><v>" + Number(x) + "</v></c>"; }
        private static void Part(ZipArchive zip, string name, Action<StreamWriter> write) { using (StreamWriter w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false), 1 << 16)) { w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"); write(w); } }

        /// <summary>Writes at most MostRows samples from first on.</summary>
        public static void Save(string file, PowerResult r, int first, int count, string device, bool demo, Action<double> progress)
        {
            if (count > MostRows) throw new ArgumentException("too many rows"); Finish(file, stream => { using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create)) Write(zip, r, first, count, device, demo, progress); });
        }
        /// <summary>Any number of samples as text. Decimal sign and separator are the ones Excel expects for the language.</summary>
        public static void SaveText(string file, PowerResult r, int first, int count, bool demo, CultureInfo culture, Action<double> progress)
        {
            Finish(file, stream =>
            {
                Wave v = r.Voltage == null ? null : r.Voltage.Wave, i = r.Current == null ? null : r.Current.Wave; char split = culture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ','; string mark = demo ? "DEMO " : "";
                using (StreamWriter w = new StreamWriter(stream, new UTF8Encoding(true), 1 << 20))
                {
                    List<string> warnings = PowerPage.Warnings(r); if (warnings.Count > 0) w.Write("\"" + I18n.T("Not") + ": " + String.Join("  ·  ", warnings) + "\"\r\n");
                    w.Write(mark + I18n.T("Zaman") + " (s)"); if (v != null) w.Write(split + mark + I18n.T("Gerilim") + " CH" + v.Channel + " (V)"); if (i != null) w.Write(split + mark + I18n.T("Akım") + " CH" + i.Channel + " (A)"); if (v != null && i != null) w.Write(split + mark + I18n.T("Güç") + " (W)"); w.Write("\r\n");
                    for (int n = 0; n < count; n++)
                    {
                        int k = first + n; w.Write((k * r.Interval).ToString("G10", culture)); double a = v == null ? 0 : v[k], b = i == null ? 0 : i[k]; if (v != null) { w.Write(split); w.Write(a.ToString("G8", culture)); } if (i != null) { w.Write(split); w.Write(b.ToString("G8", culture)); } if (v != null && i != null) { w.Write(split); w.Write((a * b).ToString("G8", culture)); }
                        w.Write("\r\n"); if (n % 100000 == 0) progress((double)n / count);
                    }
                }
            });
        }
        // The file appears only when it is complete.
        internal static void Finish(string file, Action<Stream> write)
        {
            string half = file + ".tmp"; try { using (FileStream stream = new FileStream(half, FileMode.Create)) write(stream); File.Delete(file); /* fails with a clear reason when it is open elsewhere */ File.Move(half, file); }
            finally { try { File.Delete(half); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        private static void Write(ZipArchive zip, PowerResult r, int first, int count, string device, bool demo, Action<double> progress)
        {
            Wave v = r.Voltage == null ? null : r.Voltage.Wave, i = r.Current == null ? null : r.Current.Wave; int rows = count; string data = I18n.T("Ölçümler"), summary = I18n.T("Özet");
            string cv = "B", ci = v == null ? "B" : "C", cp = "D"; bool both = v != null && i != null;
            // Rows of the whole periods the program calculated with; row 1 holds the captions.
            bool inside = r.First >= first && r.First + r.Count <= first + count; int from = r.First - first, to = from + r.Count - 1; double sv = 0, si = 0, vv = 0, ii = 0, vi = 0;
            Part(zip, "xl/worksheets/sheet2.xml", w =>
            {
                w.Write("<worksheet xmlns=\"" + Main + "\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols><col min=\"1\" max=\"4\" width=\"18\" customWidth=\"1\"/></cols><sheetData><row r=\"1\">");
                w.Write(Text("A1", I18n.T("Zaman") + " (s)", 1)); if (v != null) w.Write(Text(cv + "1", I18n.T("Gerilim") + " CH" + v.Channel + " (V)", 1)); if (i != null) w.Write(Text(ci + "1", I18n.T("Akım") + " CH" + i.Channel + " (A)", 1)); if (both) w.Write(Text(cp + "1", I18n.T("Güç") + " (W)", 1)); w.Write("</row>\n");
                CultureInfo plain = CultureInfo.InvariantCulture; StringBuilder line = new StringBuilder();
                for (int n = 0; n < rows; n++)
                {
                    int k = first + n; double a = v == null ? 0 : v[k], b = i == null ? 0 : i[k]; string row = (n + 2).ToString(plain); if (inside && n >= from && n <= to) { sv += a; si += b; vv += a * a; ii += b * b; vi += a * b; }
                    line.Clear().Append("<row r=\"").Append(row).Append("\"><c r=\"A").Append(row).Append("\"><v>").Append((k * r.Interval).ToString("G10", plain)).Append("</v></c>");
                    if (v != null) line.Append("<c r=\"").Append(cv).Append(row).Append("\"><v>").Append(a.ToString("G8", plain)).Append("</v></c>"); if (i != null) line.Append("<c r=\"").Append(ci).Append(row).Append("\"><v>").Append(b.ToString("G8", plain)).Append("</v></c>"); if (both) line.Append("<c r=\"").Append(cp).Append(row).Append("\"><v>").Append((a * b).ToString("G8", plain)).Append("</v></c>");
                    w.Write(line.Append("</row>\n").ToString()); if (n % 20000 == 0) progress((double)n / rows);
                }
                w.Write("</sheetData></worksheet>");
            });
            Part(zip, "xl/worksheets/sheet1.xml", w =>
            {
                int at = 1; w.Write("<worksheet xmlns=\"" + Main + "\"><cols><col min=\"1\" max=\"1\" width=\"26\" customWidth=\"1\"/><col min=\"2\" max=\"3\" width=\"20\" customWidth=\"1\"/><col min=\"4\" max=\"4\" width=\"10\" customWidth=\"1\"/></cols><sheetData>");
                Action<string> row = cells => { w.Write("<row r=\"" + at + "\">" + cells + "</row>\n"); at++; }; Action<string, string> info = (name, text) => row(Text("A" + at, name, 0) + Text("B" + at, text, 0));
                row(Text("A" + at, I18n.T("Güç Kalitesi"), 1)); if (demo) row(Text("A" + at, I18n.T("DEMO: gerçek ölçüm değildir"), 1));
                info(I18n.T("Tarih"), r.Taken.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)); info(I18n.T("Cihaz"), device); info("Time/Div", Units.Format(r.Screen / 10, "s")); info(I18n.T("Örnekleme"), Units.Format(1 / r.Interval, "Sa/s")); info(I18n.T("Mod"), r.Mode); foreach (string warning in PowerPage.Warnings(r)) info(I18n.T("Not"), warning); row(Text("A" + at, I18n.T("Satır"), 0) + Value("B" + at, rows, 0));
                at++; row(Text("A" + at, I18n.T("Büyüklük"), 1) + Text("B" + at, I18n.T("Program"), 1) + Text("C" + at, I18n.T("Excel Formülü"), 1) + Text("D" + at, I18n.T("Birim"), 1));
                double size = to - from + 1, rmsV = Math.Sqrt(vv / size), rmsI = Math.Sqrt(ii / size), p = vi / size, s = rmsV * rmsI; string sign = r.Phi < -0.5 ? "-" : "";
                Func<string, string> range = c => "'" + data + "'!" + c + (from + 2) + ":" + c + (to + 2); Func<string, string> rms = c => "SQRT(SUMSQ(" + range(c) + ")/COUNT(" + range(c) + "))";
                Action<string, double, string, string, double> line = (name, value, unit, formula, cached) => row(Text("A" + at, name, 0) + Value("B" + at, value, 2) + (inside && formula != null && !Double.IsNaN(cached) ? Formula("C" + at, formula, cached) : "") + Text("D" + at, unit, 0));
                string aV = "", aI = "", aP = "", aS = ""; if (v != null) { aV = "C" + at; line("V RMS", r.Voltage.Rms, "V", rms(cv), rmsV); } if (i != null) { aI = "C" + at; line("I RMS", r.Current.Rms, "A", rms(ci), rmsI); }
                if (both)
                {
                    aP = "C" + at; line("P", r.P, "W", "AVERAGE(" + range(cp) + ")", p); aS = "C" + at; line("S", r.S, "VA", aV + "*" + aI, s); line("Q", r.Q, "var", Double.IsNaN(r.Q) ? null : sign + "SQRT(MAX(0," + aS + "^2-" + aP + "^2))", (sign == "" ? 1 : -1) * Math.Sqrt(Math.Max(0, s * s - p * p)));
                    line("PF", r.PF, "", aP + "/" + aS, s > 0 ? p / s : Double.NaN); line("Cos φ", r.CosPhi, "", null, 0); line("φ", r.Phi, "°", null, 0);
                }
                line(I18n.T("Frekans"), r.Frequency, "Hz", null, 0);
                foreach (SignalResult x in new[] { r.Voltage, r.Current }) if (x != null)
                {
                    string c = x == r.Voltage ? cv : ci, unit = x == r.Voltage ? "V" : "A", head = "CH" + x.Wave.Channel + "  "; line(head + I18n.T("Ortalama (DC)"), x.Mean, unit, "AVERAGE(" + range(c) + ")", (x == r.Voltage ? sv : si) / size); line(head + I18n.T("Tepe +"), x.Max, unit, null, 0); line(head + I18n.T("Tepe −"), x.Min, unit, null, 0); line(head + I18n.T("Tepe Faktörü"), x.Crest, "", null, 0); line(head + "THD", x.Alternating ? x.Thd : Double.NaN, "%", null, 0); line(head + I18n.T("Temel (RMS)"), x.Alternating ? x.Fundamental : Double.NaN, unit, null, 0);
                }
                if (inside) { at++; row(Text("A" + at, I18n.T("Formüller, programın kullandığı tam periyotların satırlarını kullanır."), 0)); } w.Write("</sheetData></worksheet>");
            });
            Frame(zip, summary, data);
        }
        /// <summary>Table of the harmonics with the limits, as shown on the page.</summary>
        public static void SaveHarmonics(string file, HarmonicData d, string heading, string verdict, string notes, string device, bool demo)
        {
            Finish(file, stream =>
            {
                using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    Part(zip, "xl/worksheets/sheet1.xml", w =>
                    {
                        int at = 1; w.Write("<worksheet xmlns=\"" + Main + "\"><cols><col min=\"1\" max=\"8\" width=\"17\" customWidth=\"1\"/></cols><sheetData>"); Action<string> row = cells => { w.Write("<row r=\"" + at + "\">" + cells + "</row>\n"); at++; }; Action<string, string> info = (name, text) => row(Text("A" + at, name, 0) + Text("B" + at, text, 0)); Action<string, double, string> number = (name, x, unit) => row(Text("A" + at, name, 0) + Value("B" + at, x, 2) + Text("C" + at, unit, 0));
                        PowerResult r = d.Result; SignalResult s = d.Signal; row(Text("A" + at, I18n.T("Harmonikler") + "   " + heading, 1)); if (demo) row(Text("A" + at, I18n.T("DEMO: gerçek ölçüm değildir"), 1)); info(I18n.T("Tarih"), r.Taken.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)); info(I18n.T("Cihaz"), device); info(I18n.T("Mod"), r.Mode);
                        number(I18n.T("Frekans"), r.Frequency, "Hz"); number("RMS", s.Rms, d.Unit); number("THD (2-" + PowerMath.ThdOrders + ")", s.Thd, "%"); if (!Double.IsNaN(r.P)) number("P", r.P, "W"); info(I18n.T("Sonuç"), verdict); if (notes.Length > 0) info(I18n.T("Not"), notes); at++;
                        string[] heads = { I18n.T("Sıra"), I18n.T("Frekans") + " (Hz)", "RMS (" + d.Unit + ")", "%", I18n.T("Açı") + " (°)", I18n.T("Sınır") + " (" + d.Unit + ")", I18n.T("Sınır") + " (%)", I18n.T("Sonuç") }; string line = ""; for (int c = 0; c < heads.Length; c++) line += Text((char)(65 + c) + at.ToString(CultureInfo.InvariantCulture), heads[c], 1); row(line);
                        for (int n = 1; n <= s.Harmonics.Length; n++) { double x = s.Harmonics[n - 1], limit = d.Check.Limits[n - 1]; LimitState state = d.Check.States[n - 1]; row(Value("A" + at, n, 0) + Value("B" + at, n * r.Frequency, 2) + Value("C" + at, x, 2) + Value("D" + at, x / s.Fundamental * 100, 2) + Value("E" + at, HarmonicLimits.Angle(r, s, n), 2) + Value("F" + at, limit, 2) + Value("G" + at, limit / s.Fundamental * 100, 2) + (state == LimitState.None ? "" : Text("H" + at, I18n.T(state == LimitState.Fail ? "KALDI" : state == LimitState.Ignored ? "Dikkate Alınmaz" : "GEÇTİ"), 0))); }
                        w.Write("</sheetData></worksheet>");
                    });
                    Frame(zip, I18n.T("Harmonikler"));
                }
            });
        }
        /// <summary>A small workbook of one sheet: text and numbers row by row; rows marked with a true first cell are headings.</summary>
        public static void SaveTable(string file, string sheet, IEnumerable<object[]> rows)
        {
            Finish(file, stream =>
            {
                using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    Part(zip, "xl/worksheets/sheet1.xml", w =>
                    {
                        int at = 0; w.Write("<worksheet xmlns=\"" + Main + "\"><cols><col min=\"1\" max=\"1\" width=\"30\" customWidth=\"1\"/><col min=\"2\" max=\"10\" width=\"17\" customWidth=\"1\"/></cols><sheetData>");
                        foreach (object[] cells in rows)
                        {
                            at++; bool head = cells.Length > 0 && cells[0] is bool; string line = ""; for (int c = head ? 1 : 0; c < cells.Length; c++) { string place = (char)(65 + c - (head ? 1 : 0)) + at.ToString(CultureInfo.InvariantCulture); if (cells[c] is double) line += Value(place, (double)cells[c], 2); else if (cells[c] != null) line += Text(place, (string)cells[c], head ? 1 : 0); }
                            w.Write("<row r=\"" + at + "\">" + line + "</row>\n");
                        }
                        w.Write("</sheetData></worksheet>");
                    });
                    Frame(zip, sheet);
                }
            });
        }
        // Everything around the sheets, which are named sheet1.xml and so on.
        private static void Frame(ZipArchive zip, params string[] names)
        {
            string sheets = "", links = "", types = "", kind = "application/vnd.openxmlformats-officedocument.spreadsheetml."; for (int n = 1; n <= names.Length; n++) { sheets += "<sheet name=\"" + names[n - 1] + "\" sheetId=\"" + n + "\" r:id=\"rId" + n + "\"/>"; links += "<Relationship Id=\"rId" + n + "\" Type=\"" + Office + "/worksheet\" Target=\"worksheets/sheet" + n + ".xml\"/>"; types += "<Override PartName=\"/xl/worksheets/sheet" + n + ".xml\" ContentType=\"" + kind + "worksheet+xml\"/>"; }
            Part(zip, "xl/styles.xml", w => w.Write("<styleSheet xmlns=\"" + Main + "\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.000000\"/></numFmts><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"3\"><xf xfId=\"0\"/><xf xfId=\"0\" fontId=\"1\" applyFont=\"1\"/><xf xfId=\"0\" numFmtId=\"164\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>"));
            Part(zip, "xl/workbook.xml", w => w.Write("<workbook xmlns=\"" + Main + "\" xmlns:r=\"" + Office + "\"><sheets>" + sheets + "</sheets><calcPr fullCalcOnLoad=\"1\"/></workbook>"));
            Part(zip, "xl/_rels/workbook.xml.rels", w => w.Write("<Relationships xmlns=\"" + Package + "relationships\">" + links + "<Relationship Id=\"rId" + (names.Length + 1) + "\" Type=\"" + Office + "/styles\" Target=\"styles.xml\"/></Relationships>"));
            Part(zip, "_rels/.rels", w => w.Write("<Relationships xmlns=\"" + Package + "relationships\"><Relationship Id=\"rId1\" Type=\"" + Office + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"));
            Part(zip, "[Content_Types].xml", w => w.Write("<Types xmlns=\"" + Package + "content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"" + kind + "sheet.main+xml\"/>" + types + "<Override PartName=\"/xl/styles.xml\" ContentType=\"" + kind + "styles+xml\"/></Types>"));
        }
    }
}