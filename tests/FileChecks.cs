using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using RigolPower;

internal static partial class Checks
{
    private static string Saved_(string name) { string folder = Path.Combine(output, "files"); Directory.CreateDirectory(folder); string file = Path.Combine(folder, name); File.Delete(file); return file; }
    private static PowerResult Pair(string unitV, string unitI, double scaleI) { PowerResult r = PowerMath.Analyze(Make(t => 325 * Math.Sin(314.159 * t), 200000, 1e-6, 100, 1, unitV, 0.01), Make(t => 3 * Math.Sin(314.159 * t - 0.4) + 1.2 * Math.Sin(3 * 314.159 * t), 200000, 1e-6, scaleI, 2, unitI, 0.01)); r.Device = "HDO1104  ÖRNEK1"; r.Mode = "Normal"; return r; }

    private static void Warned()
    {
        I18n.SetLanguage(false); PowerResult good = Pair("V", "A", 2), volts = Pair("V", "V", 2), amps = Pair("A", "A", 2);
        True(HarmonicLimits.Check(good, good.Current, 1, 0).Passed != null, "right units give a verdict"); foreach (int kind in new[] { 0, 1, 2, 3 }) { HarmonicCheck c = HarmonicLimits.Check(volts, volts.Current, 1, kind); True(c.Passed == null && c.Notes.Any(n => n.Contains("CH2 birimi A değil")) && c.States.All(s => s == LimitState.None), "no verdict for a current in volts, class " + kind); }
        HarmonicCheck d = HarmonicLimits.Check(amps, amps.Current, 1, 3), a = HarmonicLimits.Check(amps, amps.Current, 1, 0); True(d.Passed == null && d.Notes.Any(n => n.Contains("CH1 birimi V değil")), "class D needs a true power"); True(a.Passed != null && a.Notes.Any(n => n.Contains("CH1 birimi V değil")), "class A does not, but it is said");
        // Too small a scale: the warning must go into both kinds of file.
        PowerResult wrong = Pair("V", "A", 0.5); True(wrong.Current.Clipped, "clipped"); string csv = Saved_("warned.csv"), book = Saved_("warned.xlsx"); ExcelFile.SaveText(csv, wrong, 0, 1000, false, I18n.Culture, p => { }); ExcelFile.Save(book, wrong, 0, 200000, "x", false, p => { });
        True(File.ReadLines(csv).First().Contains("CH2 ekrandan taşıyor"), "warning in the text file"); True(File.ReadLines(csv).Skip(1).First().StartsWith("Zaman"), "captions follow"); using (System.IO.Compression.ZipArchive zip = new System.IO.Compression.ZipArchive(File.OpenRead(book))) using (StreamReader sheet = new StreamReader(zip.Entries.First(x => x.Name == "sheet1.xml").Open())) { string text = sheet.ReadToEnd(); True(text.Contains("CH2 ekrandan taşıyor"), "warning in the workbook"); True(text.Contains("SQRT(SUMSQ("), "formulas are still there"); }
        ExcelFile.SaveText(csv, good, 0, 10, false, I18n.Culture, p => { }); True(File.ReadLines(csv).First().StartsWith("Zaman"), "no line without a warning");
    }

    private static void FileRoundTrip()
    {
        I18n.SetLanguage(false); PowerResult r = Pair("V", "A", 2); r.Demo = true; r.Taken = new DateTime(2026, 5, 4, 3, 2, 1); SavedMeasurement m = new SavedMeasurement { Kind = SavedMeasurement.Power }; m.Parts.Add(SavedMeasurement.Part.Of(0, r, r.Voltage, r.Current)); string file = Saved_("trip.rpa"); double last = 0; m.Save(file, p => last = p); Equal(1.0, last, "progress");
        SavedMeasurement back = SavedMeasurement.Load(file, p => { }); SavedMeasurement.Part q = back.Parts[0]; PowerResult n = PowerMath.Analyze(q.Waves[0], q.Waves[1]); q.Mark(n); Equal(r.P, n.P, "P"); Equal(r.Frequency, n.Frequency, "frequency"); Equal(r.Current.Thd, n.Current.Thd, "THD"); Equal(r.Screen, n.Screen, "screen"); True(q.Waves[0].Codes.SequenceEqual(r.Voltage.Wave.Codes) && q.Waves[1].Codes.SequenceEqual(r.Current.Wave.Codes), "every sample"); True(n.Demo && n.Opened && n.Taken == r.Taken && n.Device == r.Device && n.Mode == "Normal" && n.Current.Wave.Unit == "A", "origin");
        m.Parts[0] = SavedMeasurement.Part.Of(0, r, null, r.Current); m.Save(file, p => { }); q = SavedMeasurement.Load(file, p => { }).Parts[0]; True(q.Waves[0] == null && q.Waves[1] != null, "one channel missing"); m.Parts[0] = SavedMeasurement.Part.Of(0, r, r.Voltage, r.Current); m.Save(file, p => { });
        // Damaged and foreign files are refused with a reason, wherever the damage is.
        byte[] all = File.ReadAllBytes(file); string bad = Saved_("bad.rpa"); Action<byte[], string> refused = (data, what) => { File.WriteAllBytes(bad, data); string reason = null; try { SavedMeasurement.Load(bad, p => { }); } catch (IOException error) { reason = error.Message; } True(reason != null && reason.Contains("ölçüm kaydı değil"), what + ": " + reason); };
        refused(new byte[0], "empty"); refused(Encoding.ASCII.GetBytes("hello, this is a text"), "text"); refused(all.Take(all.Length / 2).ToArray(), "half"); refused(all.Take(all.Length - 9).ToArray(), "last bytes missing"); Random random = new Random(1); for (int k = 0; k < 40; k++) { byte[] hurt = (byte[])all.Clone(); hurt[random.Next(31, all.Length)] ^= (byte)(1 << random.Next(8)); refused(hurt, "one bit, " + k); }
        Console.WriteLine("      400k samples in " + all.Length / 1000 + " kB");
        Wave big = Make(t => 325 * Math.Sin(314.159 * t), 25000000, 1e-8, 100, 1, "V", 0.02), two = Make(t => 3 * Math.Sin(314.159 * t), 25000000, 1e-8, 1, 2, "A", 0.02); m.Parts[0].Waves = new[] { big, two }; System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); m.Save(file, p => { }); long wrote = clock.ElapsedMilliseconds, size = new FileInfo(file).Length; clock.Restart(); q = SavedMeasurement.Load(file, p => { }).Parts[0]; True(q.Waves[1].Codes.SequenceEqual(two.Codes), "long record"); Console.WriteLine("      2 x 25M samples: " + size / 1000000 + " MB, saved in " + wrote + " ms, read in " + clock.ElapsedMilliseconds + " ms"); File.Delete(file);
    }

    private static void FileForm()
    {
        Dictionary<int, string> files = new Dictionary<int, string>(), shown = new Dictionary<int, string>(); Func<MainForm, int, string> values = (form, tab) => String.Join("|", Field<ThemeLabel[]>(tab == 2 ? (object)Field<PowerPage>(form, "power") : tab == 3 ? (object)Field<HarmonicPage>(form, "harmonics") : Field<QuadPage>(form, tab == 4 ? "efficiency" : "phases"), "tiles").Select(t => t.Text));
        Func<MainForm, PowerPage> power = form => Field<PowerPage>(form, "power"); Action<MainForm, string, string> write = (form, button, file) => { power(form).AskPath = (string name, string filter, string extension, ref int choice) => { True(file.EndsWith("." + extension), "ending " + extension); True(name.StartsWith("DHO1104_DEMO_"), "name " + name); return file; }; Field<Button>(form, button).PerformClick(); Pump(() => !power(form).Saving, 20000, button); Application.DoEvents(); True(new FileInfo(file).Length > 5000, file); True(Field<ThemeLabel>(form, "status").Text.Contains(I18n.T("Kaydedildi")), "status: " + Field<ThemeLabel>(form, "status").Text); };
        using (MainForm form = new MainForm(new UserPreferences(TempFile()), a => { throw new IOException("unreachable"); }))
        {
            form.Show(); Button save = Field<Button>(form, "saveFile"), pdf = Field<Button>(form, "pdf"), open = Field<Button>(form, "openFile"); Button[] tabs = Field<Button[]>(form, "tabs"); True(open.Enabled && !save.Enabled && !pdf.Enabled, "nothing to save yet"); Field<AddressBox>(form, "host").Text = "Demo Skop"; Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") != null && !Field<bool>(form, "busy"), 3000, "connect"); PowerPage page = power(form); QuadPage eff = Field<QuadPage>(form, "efficiency"), three = Field<QuadPage>(form, "phases"); Field<ComboBox>(page, "depth").SelectedIndex = 0;
            tabs[2].PerformClick(); Field<Button>(page, "single").PerformClick(); True(!open.Enabled && !save.Enabled, "not while measuring"); Pump(() => !page.Working, 8000, "power"); Application.DoEvents(); True(save.Enabled && pdf.Enabled && open.Enabled, "can be saved"); tabs[1].PerformClick(); True(!save.Enabled, "nothing on the live page"); tabs[4].PerformClick(); True(!save.Enabled, "no efficiency yet");
            Field<Button>(eff, "single").PerformClick(); Pump(() => !page.Working, 8000, "efficiency"); Field<ComboBox>(eff, "target").SelectedIndex = 2; Field<Button>(eff, "single").PerformClick(); Pump(() => !page.Working, 8000, "third output"); tabs[5].PerformClick(); Field<Button>(three, "single").PerformClick(); Pump(() => !page.Working, 8000, "three phases"); Application.DoEvents(); Shot(form, "s0-measured");
            foreach (int tab in new[] { 2, 4, 5, 3 }) { tabs[tab].PerformClick(); shown[tab] = values(form, tab); if (tab == 3) { write(form, "pdf", Saved_("harmonics-tr.pdf")); continue; } files[tab] = Saved_("form" + tab + ".rpa"); write(form, "saveFile", files[tab]); write(form, "pdf", Saved_("report" + tab + "-tr.pdf")); }
            // The scope goes, the results stay and are still marked as what they are.
            Field<Button>(form, "disconnect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") == null, 5000, "disconnect"); foreach (int tab in shown.Keys) { tabs[tab].PerformClick(); Equal(shown[tab], values(form, tab), "values stay without a scope, tab " + tab); True(save.Enabled, "can be saved without a scope"); } tabs[2].PerformClick(); True(page.Last.Demo, "still a demo value"); Shot(form, "s1-disconnected"); write(form, "pdf", Saved_("late.pdf"));
            // Warnings of an output that is not shown
            EfficiencyResult[] results = Field<EfficiencyResult[]>(eff, "results"); results[0].Out.Voltage.Clipped = true; tabs[4].PerformClick(); Field<ComboBox>(eff, "target").SelectedIndex = 1; string note = Field<ThemeLabel>(eff, "note").Text; True(note.Contains("Çıkış 1: CH3 ekrandan taşıyor"), "hidden output warns: " + note); Shot(form, "s2-hidden-warning"); form.Close();
        }
        string settings = TempFile(); using (MainForm form = new MainForm(new UserPreferences(settings), a => { throw new IOException("unreachable"); }))
        {
            form.Show(); Button[] tabs = Field<Button[]>(form, "tabs"); string next = null; form.AskOpen = () => next; Action<string> read = file => { next = file; Field<Button>(form, "openFile").PerformClick(); Pump(() => !power(form).Saving && Field<Button>(form, "openFile").Enabled, 20000, "open"); Application.DoEvents(); };
            foreach (int tab in new[] { 4, 5, 2 }) { read(files[tab]); True(tabs.Select((t, k) => ((UiButton)t).Selected == (k == tab)).All(x => x), "page comes to the front: " + tab); Equal(shown[tab], values(form, tab), "same values, tab " + tab); Shot(form, "s3-opened" + tab); }
            True(power(form).Last.Demo && power(form).Last.Opened, "origin"); ThemeLabel state = Field<ThemeLabel>(power(form), "state"); True(state.Text.Contains("Dosyadan") && TextRenderer.MeasureText(state.Text, state.Font).Width <= state.Width + 6, "state fits: " + state.Text); tabs[3].PerformClick(); Equal(shown[3], values(form, 3), "harmonics of the file"); read(files[2]); True(((UiButton)tabs[3]).Selected, "stays on the harmonics");
            // A bad file changes nothing.
            string bad = Saved_("no.rpa"); File.WriteAllText(bad, "no measurement"); read(bad); True(Field<ThemeLabel>(form, "status").Text.Contains("Açılamadı"), "reason: " + Field<ThemeLabel>(form, "status").Text); Equal(shown[3], values(form, 3), "old values stay"); next = null; Field<Button>(form, "openFile").PerformClick(); True(!power(form).Saving, "giving up");
            // A new record does not join the outputs of a file.
            Field<AddressBox>(form, "host").Text = "Demo Skop"; Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") != null && !Field<bool>(form, "busy"), 3000, "connect"); QuadPage eff = Field<QuadPage>(form, "efficiency"); tabs[4].PerformClick(); Equal(shown[4], values(form, 4), "still there after connecting"); Field<ComboBox>(eff, "target").SelectedIndex = 1; Field<Button>(eff, "single").PerformClick(); Pump(() => !power(form).Working, 8000, "new output"); Equal("1", String.Join(",", Field<EfficiencyResult[]>(eff, "results").Select((x, k) => x == null ? "" : k.ToString()).Where(x => x != "")), "only the new output");
            Field<ComboBox>(form, "LanguagePicker").SelectedIndex = 1; Field<ThemeSwitch>(form, "ThemeToggle").Checked = false; foreach (int tab in new[] { 2, 4, 5 }) { read(files[tab]); Shot(form, "s4-light-en" + tab); foreach (Control c in All(form)) if (!(c is TextBoxBase) && c.Text.IndexOfAny("çğışöüÇĞİŞÖÜ".ToCharArray()) >= 0) throw new Exception("untranslated: " + c.Text); write(form, "pdf", Saved_("report" + tab + "-en.pdf")); }
            Field<ComboBox>(Field<HarmonicPage>(form, "harmonics"), "orders").SelectedIndex = 3; tabs[3].PerformClick(); write(form, "pdf", Saved_("report-100.pdf")); form.Close();
        }
        I18n.SetLanguage(false);
    }
}
