using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace RigolPower
{
    /// <summary>Shows the scope's screen as large as fits and reports the mouse in scope coordinates.</summary>
    public sealed class VideoView : Control
    {
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, PerMeterX, PerMeterY, Used, Important; public int Colors; }
        [DllImport("gdi32.dll")] private static extern int StretchDIBits(IntPtr dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, int[] pixels, ref BitmapInfo info, int usage, int operation);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
        private LiveVideo video;
        private string message = "";
        private bool pressed;
        private Point pointer;
        public bool IsPressed { get { return pressed; } }
        public bool MouseControl { get; set; }
        public event Action<MouseAction, double, double> ScopeMouse;

        public VideoView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false);
        }
        public LiveVideo Video { get { return video; } set { video = value; Release(); Invalidate(); } }
        public string Message { get { return message; } set { if (message == value) return; message = value; Invalidate(); } }
        /// <summary>Pixels of the scope's own screen.</summary>
        public Size Screen { get { return video == null ? TouchLink.UsualScreen : video.Screen; } }
        public Rectangle Picture
        {
            get
            {
                Size screen = Screen; double scale = Math.Min(Width / (double)screen.Width, Height / (double)screen.Height); int w = (int)(screen.Width * scale + 1e-6), h = (int)(screen.Height * scale + 1e-6);
                return new Rectangle(0, 0, w, h);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            bool drawn = false; Rectangle at = Picture;
            if (video != null && message.Length == 0 && at.Width > 0)
                video.UseFrame(frame =>
                {
                    BitmapInfo info = new BitmapInfo { Size = 40, Width = frame.Width, Height = -frame.Height, Planes = 1, Bits = 32 }; IntPtr dc = e.Graphics.GetHdc();
                    try { SetStretchBltMode(dc, 4); SetBrushOrgEx(dc, 0, 0, IntPtr.Zero); StretchDIBits(dc, at.X, at.Y, at.Width, at.Height, 0, 0, frame.Width, frame.Height, frame.Pixels, ref info, 0, 0x00CC0020); } // 4 = HALFTONE, averages when shrinking
                    finally { e.Graphics.ReleaseHdc(dc); }
                    drawn = true;
                });
            if (drawn) { e.Graphics.ExcludeClip(at); using (Brush back = new SolidBrush(UiTheme.Window)) e.Graphics.FillRectangle(back, ClientRectangle); return; }
            UiTheme.FillRounded(e.Graphics, this, UiTheme.Panel, UiTheme.Grid, 10);
            TextRenderer.DrawText(e.Graphics, message.Length > 0 ? message : I18n.T("Görüntü bekleniyor…"), Font, Rectangle.Inflate(ClientRectangle, -30, -10), UiTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        private void Report(MouseAction action, Point p)
        {
            Rectangle at = Picture; if (at.Width == 0) return;
            Action<MouseAction, double, double> handler = ScopeMouse; if (handler != null) handler(action, (p.X - at.X) * (double)Screen.Width / at.Width, (p.Y - at.Y) * (double)Screen.Height / at.Height);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left || !MouseControl || video == null || message.Length > 0 || !Picture.Contains(e.Location)) return;
            pressed = true; pointer = e.Location; Report(MouseAction.Down, e.Location);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); Cursor = MouseControl && video != null && message.Length == 0 && Picture.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            if (pressed && e.Location != pointer) { pointer = e.Location; Report(MouseAction.Move, e.Location); }
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && pressed) { pressed = false; Report(MouseAction.Up, e.Location); } }
        // Alt+Tab or a dialog can take the mouse away in the middle of a drag.
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) Release(); }
        private void Release() { if (!pressed) return; pressed = false; Report(MouseAction.Up, PointToClient(MousePosition)); }
    }
    public enum MouseAction { Down, Move, Up }

    /// <summary>Live screen: fixed controls on the left, the picture takes the rest of the window.</summary>
    public sealed class LivePage : Panel
    {
        public string Model { get; set; }
        private readonly VideoView view = new VideoView { Font = new Font("Segoe UI", 11) };
        private readonly ThemeLabel state = new ThemeLabel { Font = new Font("Segoe UI", 9) }, recordInfo = new ThemeLabel { Tone = Tone.Danger, Font = new Font("Segoe UI", 10, FontStyle.Bold) };
        private readonly ActionButton shot = Button(ActionGlyph.Camera, ButtonRole.Accent), record = Button(ActionGlyph.Record, ButtonRole.Danger), refresh = Button(ActionGlyph.Refresh, ButtonRole.Normal), folder = Button(ActionGlyph.Folder, ButtonRole.Normal);
        private readonly CheckBox mouse = new SwitchBox { Checked = true, Font = new Font("Segoe UI", 9.5f) };
        private readonly Timer second = new Timer { Interval = 1000 };
        private readonly UserPreferences preferences;
        private LiveVideo video, last;
        private TouchLink touch;
        private string address, recordingFile;
        private bool active, demo, recordBusy, shotBusy, framePending;
        private int countedPictures;
        private readonly Stopwatch recordClock = new Stopwatch(), rateClock = new Stopwatch();

        public int VideoPort = LiveVideo.DefaultPort, TouchPort = TouchLink.DefaultPort;
        /// <summary>Reads the scope's screen as a PNG file. Called on a worker thread.</summary>
        public Func<byte[]> ReadScreen;
        /// <summary>Asks where to save: suggested name, description, extension. Null means cancelled.</summary>
        public Func<string, string, string, string> AskPath;
        /// <summary>Short text, its tone and a detail for the log.</summary>
        public event Action<string, Tone, string> Notice;
        public bool IsPressed { get { return view.IsPressed; } }
        /// <summary>Width of the scope's screen divided by its height.</summary>
        public double Shape { get { Size screen = view.Screen; return screen.Width / (double)screen.Height; } }
        public bool IsRecording { get { return recordingFile != null; } }

        private static ActionButton Button(ActionGlyph glyph, ButtonRole role) { return new ActionButton { Glyph = glyph, Role = role, TextLeft = true, Padding = new Padding(38, 0, 0, 0), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        public LivePage(UserPreferences settings)
        {
            preferences = settings; AskPath = AskUser; Size = new Size(1076, 474);
            Card card = new Card { Bounds = new Rectangle(0, 0, 200, 474), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom, Lines = new[] { 260 } };
            Add(card, I18n.Bind(new ThemeLabel { Font = new Font("Segoe UI Semibold", 11) }, "Canlı Ekran"), 12, 8, 176, 26); Add(card, state, 12, 34, 176, 22);
            Add(card, I18n.Bind(shot, "Ekran Görüntüsü"), 12, 68, 176, 38); Add(card, record, 12, 114, 176, 38); Add(card, I18n.Bind(refresh, "Görüntüyü Yenile"), 12, 160, 176, 38); Add(card, I18n.Bind(folder, "Klasörü Aç"), 12, 206, 176, 38);
            Add(card, I18n.Bind(mouse, "Fareyle Kontrol"), 14, 272, 172, 28); Add(card, recordInfo, 12, 308, 176, 26);
            view.Bounds = new Rectangle(212, 0, 864, 474); view.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom; view.MouseControl = true;
            Controls.Add(card); Controls.Add(view);
            mouse.CheckedChanged += (s, e) => view.MouseControl = mouse.Checked;
            view.ScopeMouse += OnScopeMouse;
            shot.Click += async (s, e) => await TakeShot(); record.Click += async (s, e) => { if (IsRecording) await StopRecording(); else await StartRecording(); };
            folder.Click += (s, e) => { try { Process.Start(preferences.SaveFolder); } catch (Exception error) { Fail("Klasör açılamadı:", error); } };
            refresh.Click += (s, e) => { StopVideo(); UpdateVideo(); };
            second.Tick += (s, e) => ShowRate(); RefreshTexts();
        }
        private static void Add(Control parent, Control child, int x, int y, int w, int h) { child.Bounds = new Rectangle(x, y, w, h); parent.Controls.Add(child); }
        private void Say(string text, Tone tone, string detail) { Action<string, Tone, string> handler = Notice; if (handler != null) handler(text, tone, detail); }
        private void Fail(string key, Exception error) { Say(I18n.T(key) + " " + Failure.Short(error), Tone.Danger, Failure.Detail(error)); }

        /// <summary>Null when no scope is connected.</summary>
        public void SetScope(string scopeAddress, bool isDemo) { if (address == scopeAddress && demo == isDemo) return; StopVideo(); address = scopeAddress; demo = isDemo; UpdateVideo(); }
        /// <summary>The picture is only fetched while it is on show or being recorded.</summary>
        public bool Active { get { return active; } set { active = value; UpdateVideo(); } }

        private void UpdateVideo()
        {
            bool wanted = address != null && !demo && (active || IsRecording || recordBusy);
            if (wanted && video == null)
            {
                LiveVideo current = last = video = new LiveVideo(address, VideoPort, last); touch = new TouchLink(address, TouchPort); TouchLink currentTouch = touch;
                current.FrameArrived += () => { if (!framePending) { framePending = true; Post(() => { framePending = false; view.Invalidate(); }); } };
                current.Ended += reason => Post(() => { if (video != current) return; StopVideo(); view.Message = I18n.T("Canlı görüntü alınamadı:") + " " + Failure.Short(reason); Say(view.Message, Tone.Danger, Failure.Detail(reason)); RefreshTexts(); });
                current.RecordingFailed += reason => Post(() => { if (video == current) { EndRecording(); Fail("Kayıt durdu:", reason); UpdateVideo(); } });
                currentTouch.Failed += reason => Post(() => { if (touch == currentTouch) Fail("Fare komutu gönderilemedi:", reason); });
                view.Message = ""; view.Video = current; countedPictures = 0; rateClock.Restart(); second.Start(); current.Start();
            }
            else if (!wanted && video != null) StopVideo();
            RefreshTexts();
        }
        private void StopVideo()
        {
            if (video == null) return;
            view.Video = null; string file = recordingFile; LiveVideo old = video; video = null; touch.Dispose(); touch = null; old.Dispose(); second.Stop(); if (file != null) { EndRecording(); Saved(file); }
            RefreshTexts();
        }
        /// <summary>Waits until a running recording is safely on disk.</summary>
        public void Shutdown() { StopVideo(); if (last != null) last.Wait(5000); second.Dispose(); }
        private void Post(Action action) { if (IsDisposed || !IsHandleCreated) return; try { BeginInvoke(action); } catch (InvalidOperationException) { } } // window is closing

        private void OnScopeMouse(MouseAction action, double x, double y)
        {
            if (touch == null) return; touch.Screen = view.Screen;
            if (action == MouseAction.Down) touch.Down(x, y); else if (action == MouseAction.Move) touch.Move(x, y); else touch.Up(x, y);
        }

        private string AskUser(string name, string description, string extension)
        {
            string start = Directory.Exists(preferences.SaveFolder) ? preferences.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            using (SaveFileDialog dialog = new SaveFileDialog { FileName = name, Filter = description + "|*." + extension, DefaultExt = extension, AddExtension = true, InitialDirectory = start })
                return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
        }
        private string Ask(string description, string extension)
        {
            string file = AskPath(ScopeClient.FilePrefix(Model) + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture), I18n.T(description), extension); if (file == null) return null;
            preferences.SaveFolder = Path.GetDirectoryName(file); try { preferences.Save(); } catch (IOException) { } catch (UnauthorizedAccessException) { } // only the remembered folder would be lost
            return file;
        }
        private void Saved(string file) { Say("✓  " + I18n.T("Kaydedildi"), Tone.Success, file); }
        private async Task TakeShot()
        {
            if (shotBusy || ReadScreen == null) return;
            shotBusy = true; RefreshTexts(); Exception failure = null; string file = null;
            try
            {
                byte[] picture = await Task.Run(ReadScreen); // taken at once, the question comes afterwards
                if (!IsDisposed && (file = Ask("PNG Resmi", "png")) != null) await Task.Run(() => File.WriteAllBytes(file, picture));
            }
            catch (Exception error) { failure = error; }
            shotBusy = false; if (IsDisposed) return;
            if (failure != null) Fail("Ekran görüntüsü alınamadı:", failure); else if (file != null) Saved(file); RefreshTexts();
        }
        private async Task StartRecording()
        {
            if (recordBusy || video == null) return;
            LiveVideo current = video; recordBusy = true; RefreshTexts(); Exception failure = null; string file = null;
            try { file = Ask("MP4 Videosu", "mp4"); if (file != null) await current.StartRecording(file); } catch (Exception error) { failure = error; }
            recordBusy = false; if (IsDisposed) return;
            if (failure != null) Fail("Kayıt başlatılamadı:", failure); else if (file == null) { }
            else if (current == video) { recordingFile = file; recordClock.Restart(); Say(I18n.T("Kayıt başladı."), Tone.Ink, file); } else Saved(file);
            ShowRate(); UpdateVideo();
        }
        private async Task StopRecording()
        {
            if (recordBusy || video == null) return;
            string file = recordingFile; Exception failure = null; recordBusy = true; RefreshTexts();
            try { await video.StopRecording(); } catch (Exception error) { failure = error; }
            recordBusy = false; if (IsDisposed) return;
            if (recordingFile != null) { EndRecording(); if (failure == null) Saved(file); else Fail("Kayıt durdu:", failure); }
            UpdateVideo();
        }
        private void EndRecording() { recordingFile = null; recordClock.Reset(); recordInfo.Text = ""; }

        private void ShowRate()
        {
            if (video == null) return;
            int now = video.Pictures; double rate = (now - countedPictures) / Math.Max(0.001, rateClock.Elapsed.TotalSeconds);
            if (rateClock.ElapsedMilliseconds > 700) { state.Tone = now == 0 ? Tone.Muted : Tone.Success; state.Text = now == 0 ? I18n.T("Görüntü bekleniyor…") : "●  " + I18n.T("Canlı") + "  ·  " + rate.ToString("0") + " " + I18n.T("kare/sn"); countedPictures = now; rateClock.Restart(); }
            if (IsRecording) recordInfo.Text = "●  " + I18n.T("Kayıt") + "  " + recordClock.Elapsed.ToString(@"hh\:mm\:ss");
        }
        public void RefreshTexts()
        {
            bool connected = address != null && !demo, live = video != null;
            record.Glyph = IsRecording ? ActionGlyph.Stop : ActionGlyph.Record; record.Text = I18n.T(IsRecording ? "Kaydı Durdur" : "Kaydı Başlat"); folder.Enabled = preferences.SaveFolder.Length > 0; record.Enabled = live && !recordBusy; shot.Enabled = connected && !shotBusy; refresh.Enabled = connected && !IsRecording && !recordBusy;
            if (!connected) view.Message = I18n.T(demo ? "Demo skopun canlı ekranı yoktur. Gerçek bir skopa bağlanın." : "Canlı ekran için skopa bağlanın.");
            else if (live) view.Message = "";
            if (!live) { state.Tone = Tone.Muted; state.Text = I18n.T(demo ? "Demo" : connected ? "Durduruldu" : "Bağlanmadı"); }
            else if (video.Pictures == 0) { state.Tone = Tone.Ink; state.Text = I18n.T("Görüntü bekleniyor…"); }
            view.Invalidate();
        }
    }
}
