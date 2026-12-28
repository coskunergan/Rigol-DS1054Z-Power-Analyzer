using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RigolPower
{
    /// <summary>
    /// Receives the scope's screen as H.264, decodes it and optionally stores it. All video work stays on one own thread.
    /// Events are raised on that thread.
    /// </summary>
    public sealed class LiveVideo : IDisposable
    {
        public const int DefaultPort = 9001;
        private const int DropLimit = 5, DropWindow = 30000; // another viewer and this one would otherwise push each other out forever
        private sealed class Message { public byte[] Data; public long Time; public bool Key; }

        private readonly string host;
        private readonly int port;
        private readonly Thread thread, previous;
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly object frameGate = new object(), commandGate = new object();
        private VideoFrame shown = new VideoFrame(), next = new VideoFrame();
        private volatile WebSocketLink link;
        private volatile bool stopped;
        private int pictures;
        // Only used by the video thread.
        private readonly List<Message> group = new List<Message>(); // pictures since the last key picture, so that a recording can start at once
        private byte[] parameterSets;
        private Mp4Writer recorder;
        // Requests to the video thread, guarded by commandGate.
        private string recordPath;
        private TaskCompletionSource<bool> starting;
        private TaskCompletionSource<Mp4Writer> ending;
        private bool finished;

        /// <summary>Size of the scope's screen in its own pixels. It differs from model to model (HDO1000 1280x800, DHO800 1024x600), so every scope tells it itself.</summary>
        public System.Drawing.Size Screen { get { lock (frameGate) return screen; } }
        private System.Drawing.Size screen = TouchLink.UsualScreen;
        private static readonly System.Text.RegularExpressions.Regex Announced = new System.Text.RegularExpressions.Regex("\"(width|height)\"\\s*:\\s*(\\d{2,5})");
        private void ReadSize(string text)
        {
            int width = 0, height = 0; foreach (System.Text.RegularExpressions.Match m in Announced.Matches(text)) { int value = Int32.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); if (m.Groups[1].Value == "width") width = value; else height = value; }
            if (width >= 64 && height >= 64 && width <= 8192 && height <= 8192) lock (frameGate) screen = new System.Drawing.Size(width, height);
        }
        public event Action FrameArrived;
        public event Action<Exception> Ended, RecordingFailed;
        public int Pictures { get { return Thread.VolatileRead(ref pictures); } }

        /// <param name="earlier">Its thread is awaited first, because the scope serves one viewer.</param>
        public LiveVideo(string address, int videoPort, LiveVideo earlier)
        {
            host = address; port = videoPort; previous = earlier == null ? null : earlier.thread;
            thread = new Thread(Run) { IsBackground = true, Name = "Live video" }; thread.SetApartmentState(ApartmentState.MTA);
        }
        public void Start() { thread.Start(); }

        /// <summary>Gives access to the newest picture while the video thread keeps its hands off it.</summary>
        public void UseFrame(Action<VideoFrame> use) { lock (frameGate) if (shown.Width > 0) use(shown); }

        private void Run()
        {
            H264Decoder decoder = null; Queue<long> drops = new Queue<long>(); int failures = 0; Exception reason = null;
            if (previous != null) previous.Join(6000);
            try
            {
                while (!stopped)
                {
                    int before = pictures;
                    try
                    {
                        using (WebSocketLink current = new WebSocketLink(host, port, 3000, 4000))
                        {
                            link = current; if (stopped) break;
                            current.SendText("{\"type\":\"SET_ENCODER\",\"size\":null,\"rate\":null}"); // same request as the scope's own web page
                            group.Clear();
                            while (!stopped)
                            {
                                bool isText; byte[] data = current.Receive(out isText); if (data == null) throw new IOException(I18n.T("Skop bağlantıyı kapattı."));
                                if (isText) ReadSize(System.Text.Encoding.UTF8.GetString(data)); else if (data.Length > 4) { if (decoder == null) decoder = new H264Decoder(Screen.Width, Screen.Height); Handle(decoder, data); } RunCommands();
                            }
                        }
                    }
                    catch (NotSupportedException error) { reason = error; break; }
                    catch (Exception error)
                    {
                        if (stopped) break;
                        if (decoder != null) { decoder.Dispose(); decoder = null; }
                        failures = pictures > before ? 1 : failures + 1; drops.Enqueue(clock.ElapsedMilliseconds); while (clock.ElapsedMilliseconds - drops.Peek() > DropWindow) drops.Dequeue();
                        if (failures >= 3) { reason = error; break; }
                        if (drops.Count >= DropLimit) { reason = new IOException(I18n.T("Ekranı başka bir cihaz izliyor olabilir."), error); break; }
                    }
                    link = null; RunCommands(); stopping.WaitOne(250);
                }
            }
            finally
            {
                stopped = true; link = null; lock (commandGate) finished = true;
                RunCommands(); if (recorder != null) CloseRecorder(); // a running recording is always finished properly
                if (decoder != null) decoder.Dispose();
            }
            Action<Exception> ended = Ended; if (reason != null && ended != null) ended(reason);
        }

        private void Handle(H264Decoder decoder, byte[] data)
        {
            int start = data[2] == 1 ? 3 : 4, kind = data[start] & 31; long time = clock.Elapsed.Ticks;
            if (kind == 7) { parameterSets = data; return; }
            bool key = kind == 5; if (parameterSets == null || group.Count == 0 && !key) return; // cannot be decoded without its key picture
            if (key) group.Clear(); Message message = new Message { Data = data, Time = time, Key = key }; group.Add(message);
            if (recorder != null) Record(message);
            if (!decoder.Decode(key ? parameterSets.Concat(data).ToArray() : data, time)) return;
            decoder.CopyTo(next, Screen); lock (frameGate) { VideoFrame old = shown; shown = next; next = old; }
            Interlocked.Increment(ref pictures); Action handler = FrameArrived; if (handler != null) handler();
        }

        /// <summary>Completes when the file is open. The file begins with the last key picture, up to about 3 s back.</summary>
        public Task StartRecording(string path)
        {
            lock (commandGate)
            {
                TaskCompletionSource<bool> request = new TaskCompletionSource<bool>();
                if (finished) request.SetException(new IOException(I18n.T("Canlı görüntü yok."))); else { recordPath = path; starting = request; }
                return request.Task;
            }
        }
        /// <summary>Completes when the file is closed. The result is null when nothing was being recorded.</summary>
        public Task<Mp4Writer> StopRecording()
        {
            lock (commandGate)
            {
                TaskCompletionSource<Mp4Writer> request = new TaskCompletionSource<Mp4Writer>();
                if (finished) request.SetResult(null); else ending = request;
                return request.Task;
            }
        }
        private void RunCommands()
        {
            TaskCompletionSource<bool> begin = null; TaskCompletionSource<Mp4Writer> end; string path;
            lock (commandGate) { path = recordPath; if (starting != null && (group.Count > 0 || finished || ending != null)) { begin = starting; starting = null; } end = ending; ending = null; }
            if (begin != null)
            {
                if (group.Count == 0 || stopped) ThreadPool.QueueUserWorkItem(x => begin.TrySetException(new IOException(I18n.T("Canlı görüntü yok."))));
                else
                {
                    Exception failure = null;
                    try { recorder = new Mp4Writer(path, Screen.Width, Screen.Height, parameterSets); foreach (Message message in group) recorder.Write(message.Data, message.Time, message.Key); }
                    catch (Exception error) { failure = error; CloseRecorder(); }
                    // Answers leave this thread, so that a waiting caller never runs its code here.
                    ThreadPool.QueueUserWorkItem(x => { if (failure == null) begin.TrySetResult(true); else begin.TrySetException(failure); });
                }
            }
            if (end != null)
            {
                Mp4Writer done = recorder; Exception failure = CloseRecorder();
                ThreadPool.QueueUserWorkItem(x => { if (failure == null) end.TrySetResult(done); else end.TrySetException(failure); });
            }
        }
        private void Record(Message message)
        {
            try { recorder.Write(message.Data, message.Time, message.Key); }
            catch (Exception error) { CloseRecorder(); Action<Exception> handler = RecordingFailed; if (handler != null) handler(error); } // for example a full disk; the picture goes on
        }
        private Exception CloseRecorder()
        {
            Mp4Writer old = recorder; recorder = null; if (old == null) return null;
            try { old.Dispose(); return null; } catch (Exception error) { return error; }
        }

        /// <summary>Asks the thread to stop and returns at once.</summary>
        public void Dispose() { stopped = true; stopping.Set(); WebSocketLink current = link; if (current != null) current.Dispose(); }
        public bool Wait(int milliseconds) { return thread.ThreadState == System.Threading.ThreadState.Unstarted || thread.Join(milliseconds); }
    }

    /// <summary>Sends mouse actions to the scope's touch screen, in the pixels of that screen and in order.</summary>
    public sealed class TouchLink : IDisposable
    {
        public const int DefaultPort = 9002;
        public static readonly System.Drawing.Size UsualScreen = new System.Drawing.Size(1280, 800); // until the scope has told its own
        public System.Drawing.Size Screen = UsualScreen;
        // Measured on the scope: 125 moves/s pile up inside it and the picture falls 1-2 s behind; up to about 40/s it keeps up.
        private const int MoveInterval = 33;
        private readonly Stopwatch sinceMove = Stopwatch.StartNew();
        private struct Touch { public string Kind; public double X, Y; }
        private readonly string host;
        private readonly int port;
        private readonly LinkedList<Touch> queue = new LinkedList<Touch>();
        private bool closing, pressed;
        public event Action<Exception> Failed;

        public TouchLink(string address, int touchPort)
        {
            host = address; port = touchPort; new Thread(Run) { IsBackground = true, Name = "Touch" }.Start();
        }
        public void Down(double x, double y) { Add("onmousedown", x, y); }
        public void Move(double x, double y) { Add("onmousemove", x, y); }
        public void Up(double x, double y) { Add("onmouseup", x, y); }
        private void Add(string kind, double x, double y)
        {
            Touch touch = new Touch { Kind = kind, X = Math.Max(0, Math.Min(Screen.Width - 1, x)), Y = Math.Max(0, Math.Min(Screen.Height - 1, y)) };
            lock (queue)
            {
                if (closing) return;
                if (kind == "onmousemove" && queue.Count > 0 && queue.Last.Value.Kind == kind) queue.RemoveLast(); // only the newest position matters
                queue.AddLast(touch); Monitor.Pulse(queue);
            }
        }
        private void Run()
        {
            WebSocketLink link = null; Touch last = new Touch();
            try
            {
                while (true)
                {
                    Touch touch;
                    lock (queue)
                    {
                        while (queue.Count == 0 && !closing) Monitor.Wait(queue);
                        if (queue.Count == 0) break;
                        // A lone move waits its turn and is replaced by newer positions meanwhile. A press or release behind it is not held up.
                        for (long left; queue.Count == 1 && queue.First.Value.Kind == "onmousemove" && !closing && (left = MoveInterval - sinceMove.ElapsedMilliseconds) > 0;) Monitor.Wait(queue, (int)left);
                        touch = queue.First.Value; queue.RemoveFirst();
                    }
                    if (touch.Kind != "onmousedown" && !pressed) continue; // its press never reached the scope
                    try
                    {
                        if (link == null || !link.IsAlive) { if (link != null) link.Dispose(); link = null; link = new WebSocketLink(host, port, 2000, 2000); }
                        Send(link, touch); if (touch.Kind == "onmousemove") sinceMove.Restart(); pressed = touch.Kind != "onmouseup"; last = touch;
                    }
                    catch (Exception error)
                    {
                        if (link != null) link.Dispose(); link = null; pressed = false; Action<Exception> handler = Failed; if (handler != null) handler(error);
                    }
                }
                if (pressed && link != null) { last.Kind = "onmouseup"; Send(link, last); } // never leave a finger on the screen
            }
            catch (IOException) { }
            finally { if (link != null) link.Dispose(); }
        }
        private static void Send(WebSocketLink link, Touch touch)
        {
            link.SendText(String.Format(CultureInfo.InvariantCulture, "{{\"type\":\"{0}\",\"downDelta\":null,\"clientX\":{1:0.##},\"clientY\":{2:0.##}}}", touch.Kind, touch.X, touch.Y));
        }
        public void Dispose() { lock (queue) { closing = true; Monitor.Pulse(queue); } }
    }
}
