using System;
using System.IO;
using System.Runtime.InteropServices;

namespace RigolPower
{
    /// <summary>The few Windows Media Foundation calls needed to show and store the scope's H.264 stream. Part of Windows, no extra file.</summary>
    internal static class Mf
    {
        public static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
            Interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), Stride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), SequenceHeader = new Guid("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3"),
            BitRate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), LowLatency = new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"), CleanPoint = new Guid("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a"),
            Video = new Guid("73646976-0000-0010-8000-00aa00389b71"), H264 = new Guid("34363248-0000-0010-8000-00aa00389b71"), Nv12 = new Guid("3231564e-0000-0010-8000-00aa00389b71");
        public const int NeedMoreInput = unchecked((int)0xC00D6D72), StreamChange = unchecked((int)0xC00D6D61), NotAccepting = unchecked((int)0xC00D36B5);
        private static bool started;
        private static readonly object gate = new object();

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IMFSample sample);
        [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(int length, out IMFMediaBuffer buffer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IMFSinkWriter writer);

        public static void Start()
        {
            lock (gate)
            {
                if (started) return;
                try { Check(MFStartup(0x20070, 0)); } catch (DllNotFoundException) { throw new NotSupportedException(I18n.T("Bu Windows sürümünde video bileşeni (Media Foundation) yok.")); }
                started = true;
            }
        }
        public static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result, new IntPtr(-1)); }
        public static void Free(object item) { if (item != null) Marshal.ReleaseComObject(item); }
        public static IMFMediaType NewType(Guid subtype)
        {
            IMFMediaType type; Check(MFCreateMediaType(out type)); IMFAttributes set = (IMFAttributes)type; set.SetGUID(MajorType, Video); set.SetGUID(Subtype, subtype); return type;
        }
        public static IMFSample NewSample(int size, out IMFMediaBuffer buffer)
        {
            IMFSample sample; Check(MFCreateMemoryBuffer(size, out buffer)); Check(MFCreateSample(out sample)); sample.AddBuffer(buffer); return sample;
        }
        public static IMFSample NewSample(byte[] data, long time)
        {
            IMFMediaBuffer buffer; IMFSample sample = NewSample(data.Length, out buffer); IntPtr memory; int max, used;
            buffer.Lock(out memory, out max, out used); Marshal.Copy(data, 0, memory, data.Length); buffer.Unlock(); buffer.SetCurrentLength(data.Length); Free(buffer); sample.SetSampleTime(time); return sample;
        }
        public static long Pair(int high, int low) { return (long)high << 32 | (uint)low; }
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAttributes
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int value);
        [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out long value);
        void GetDouble();
        void GetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, out Guid value);
        void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
        void SetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, long value);
        void SetDouble();
        void SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
        void SetString();
        void SetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPArray)] byte[] data, int size);
        // The rest is never called.
    }

    // Only handed around; its values are reached by casting to IMFAttributes.
    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType { }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        void Lock(out IntPtr memory, out int maxLength, out int length);
        void Unlock();
        void GetCurrentLength(out int length);
        void SetCurrentLength(int length);
        void GetMaxLength(out int length);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        // The 30 methods inherited from IMFAttributes.
        void A00(); void A01(); void A02(); void A03(); void A04(); void A05(); void A06(); void A07(); void A08(); void A09(); void A10(); void A11(); void A12(); void A13(); void A14();
        void A15(); void A16(); void A17(); void A18(); void A19(); void A20(); void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29();
        void GetSampleFlags(out int flags); void SetSampleFlags(int flags);
        void GetSampleTime(out long time); void SetSampleTime(long time);
        void GetSampleDuration(out long duration); void SetSampleDuration(long duration);
        void GetBufferCount(out int count); void GetBufferByIndex(int index, out IMFMediaBuffer buffer);
        void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        void AddBuffer(IMFMediaBuffer buffer);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct MftOutputInfo { public int Flags, Size, Alignment; }
    [StructLayout(LayoutKind.Sequential)] internal struct MftOutput { public int Stream; public IntPtr Sample; public int Status; public IntPtr Events; }

    [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFTransform
    {
        void GetStreamLimits(); void GetStreamCount(); void GetStreamIDs(); void GetInputStreamInfo();
        void GetOutputStreamInfo(int stream, out MftOutputInfo info);
        void GetAttributes(out IMFAttributes attributes);
        void GetInputStreamAttributes(); void GetOutputStreamAttributes(); void DeleteInputStream(); void AddInputStreams(); void GetInputAvailableType();
        [PreserveSig] int GetOutputAvailableType(int stream, int index, out IMFMediaType type);
        void SetInputType(int stream, IMFMediaType type, int flags);
        void SetOutputType(int stream, IMFMediaType type, int flags);
        void GetInputCurrentType(); void GetOutputCurrentType(); void GetInputStatus(); void GetOutputStatus(); void SetOutputBounds(); void ProcessEvent();
        void ProcessMessage(int message, IntPtr parameter);
        [PreserveSig] int ProcessInput(int stream, IMFSample sample, int flags);
        [PreserveSig] int ProcessOutput(int flags, int count, ref MftOutput output, out int status);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSinkWriter
    {
        void AddStream(IMFMediaType target, out int index);
        void SetInputMediaType(int stream, IMFMediaType input, IntPtr parameters);
        void BeginWriting();
        void WriteSample(int stream, IMFSample sample);
        void SendStreamTick(int stream, long time);
        void PlaceMarker(int stream, IntPtr context);
        void NotifyEndOfSegment(int stream);
        void Flush(int stream);
        void DoFinalize();
    }

    /// <summary>One decoded picture, 32 bit per pixel, top row first.</summary>
    public sealed class VideoFrame { public int Width, Height; public int[] Pixels = new int[0]; }

    /// <summary>H.264 to pixels. Use from one thread.</summary>
    public sealed class H264Decoder : IDisposable
    {
        private readonly IMFTransform decoder;
        private int width, height, stride, outputSize;
        private byte[] picture = new byte[0];
        private bool ready;

        public H264Decoder(int expectedWidth, int expectedHeight)
        {
            Mf.Start(); decoder = (IMFTransform)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("62ce7e72-4c71-4d20-b15d-452831a87d9d"), true));
            IMFAttributes options; decoder.GetAttributes(out options); options.SetUINT32(Mf.LowLatency, 1); Mf.Free(options); // otherwise it holds back several pictures
            IMFMediaType input = Mf.NewType(Mf.H264); ((IMFAttributes)input).SetUINT64(Mf.FrameSize, Mf.Pair(expectedWidth, expectedHeight)); decoder.SetInputType(0, input, 0); Mf.Free(input);
            ChooseOutput(); decoder.ProcessMessage(0x10000000, IntPtr.Zero); // begin streaming
        }
        private void ChooseOutput()
        {
            IMFMediaType type;
            for (int i = 0; decoder.GetOutputAvailableType(0, i, out type) >= 0; i++)
            {
                IMFAttributes values = (IMFAttributes)type; Guid kind; values.GetGUID(Mf.Subtype, out kind);
                if (kind != Mf.Nv12) { Mf.Free(type); continue; }
                long size; Mf.Check(values.GetUINT64(Mf.FrameSize, out size)); width = (int)(size >> 32); height = (int)size;
                if (values.GetUINT32(Mf.Stride, out stride) < 0 || stride <= 0) stride = width;
                decoder.SetOutputType(0, type, 0); Mf.Free(type); MftOutputInfo info; decoder.GetOutputStreamInfo(0, out info); outputSize = Math.Max(info.Size, stride * height * 3 / 2); return;
            }
            throw new NotSupportedException("H.264: NV12");
        }

        /// <summary>Feeds one message of the stream. True when a new picture can be copied.</summary>
        public bool Decode(byte[] data, long time)
        {
            IMFSample sample = Mf.NewSample(data, time); bool fresh = false;
            try
            {
                int result = decoder.ProcessInput(0, sample, 0);
                if (result == Mf.NotAccepting) { fresh = Drain(); result = decoder.ProcessInput(0, sample, 0); }
                Mf.Check(result);
            }
            finally { Mf.Free(sample); }
            return Drain() || fresh;
        }
        private bool Drain()
        {
            bool fresh = false;
            while (true)
            {
                IMFMediaBuffer buffer; IMFSample sample = Mf.NewSample(outputSize, out buffer); IntPtr pointer = Marshal.GetComInterfaceForObject(sample, typeof(IMFSample));
                try
                {
                    MftOutput output = new MftOutput { Sample = pointer }; int status; int result = decoder.ProcessOutput(0, 1, ref output, out status);
                    if (output.Events != IntPtr.Zero) Marshal.Release(output.Events);
                    if (result == Mf.NeedMoreInput) return fresh;
                    if (result == Mf.StreamChange) { ChooseOutput(); continue; }
                    Mf.Check(result);
                    IntPtr memory; int max, used; int size = stride * height * 3 / 2; buffer.Lock(out memory, out max, out used);
                    try { if (used >= size) { if (picture.Length != size) picture = new byte[size]; Marshal.Copy(memory, picture, 0, size); fresh = ready = true; } } finally { buffer.Unlock(); }
                }
                finally { Marshal.Release(pointer); Mf.Free(sample); Mf.Free(buffer); }
            }
        }

        /// <summary>Converts the last picture (BT.601, limited range as sent by the scope).</summary>
        /// <remarks>The codec works in blocks of 16 lines, so a screen of 600 lines arrives with 608; the rest is empty (green) and left out.</remarks>
        public void CopyTo(VideoFrame frame, System.Drawing.Size screen)
        {
            if (!ready) return; int width = this.width - screen.Width < 16 && screen.Width <= this.width ? screen.Width : this.width, height = this.height - screen.Height < 16 && screen.Height <= this.height ? screen.Height : this.height;
            if (frame.Width != width || frame.Height != height) { frame.Pixels = new int[width * height]; frame.Width = width; frame.Height = height; }
            int[] pixels = frame.Pixels; byte[] p = picture; int at = 0;
            for (int y = 0; y < height; y++)
            {
                int luma = y * stride, chroma = stride * this.height + (y >> 1) * stride;
                for (int x = 0; x < width; x += 2, chroma += 2)
                {
                    int u = p[chroma] - 128, v = p[chroma + 1] - 128, r = 409 * v + 128, g = -100 * u - 208 * v + 128, b = 516 * u + 128;
                    for (int i = 0; i < 2 && x + i < width; i++)
                    {
                        int l = 298 * (p[luma++] - 16), red = (l + r) >> 8, green = (l + g) >> 8, blue = (l + b) >> 8;
                        if (((red | green | blue) & ~255) != 0) { red = red < 0 ? 0 : red > 255 ? 255 : red; green = green < 0 ? 0 : green > 255 ? 255 : green; blue = blue < 0 ? 0 : blue > 255 ? 255 : blue; }
                        pixels[at++] = red << 16 | green << 8 | blue;
                    }
                }
            }
        }
        public void Dispose() { Mf.Free(decoder); }
    }

    /// <summary>Stores the scope's own H.264 pictures in an MP4 file without encoding them again.</summary>
    public sealed class Mp4Writer : IDisposable
    {
        private readonly IMFSinkWriter writer;
        private IMFSample waiting; // written once the next picture tells how long it was shown
        private long firstTime = -1, waitingTime;
        private bool closed;
        public string Path { get; private set; }
        public int Pictures { get; private set; }
        public long Bytes { get; private set; }
        public TimeSpan Duration { get { return firstTime < 0 ? TimeSpan.Zero : TimeSpan.FromTicks(waitingTime - firstTime); } }

        public Mp4Writer(string path, int width, int height, byte[] parameterSets)
        {
            Mf.Start(); Path = path; Mf.Check(Mf.MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer));
            IMFMediaType type = Mf.NewType(Mf.H264); IMFAttributes values = (IMFAttributes)type;
            values.SetUINT64(Mf.FrameSize, Mf.Pair(width, height)); values.SetUINT64(Mf.FrameRate, Mf.Pair(30, 1)); values.SetUINT64(Mf.PixelAspect, Mf.Pair(1, 1)); values.SetUINT32(Mf.Interlace, 2);
            values.SetUINT32(Mf.BitRate, 4000000); values.SetBlob(Mf.SequenceHeader, parameterSets, parameterSets.Length);
            int stream; writer.AddStream(type, out stream); writer.SetInputMediaType(stream, type, IntPtr.Zero); Mf.Free(type); writer.BeginWriting();
        }
        /// <summary>Time in 100 ns steps. The first picture must be a key picture.</summary>
        public void Write(byte[] data, long time, bool key)
        {
            if (firstTime < 0) firstTime = time; else if (time <= waitingTime) time = waitingTime + 1;
            Release(time - waitingTime); waiting = Mf.NewSample(data, time - firstTime); if (key) ((IMFAttributes)waiting).SetUINT32(Mf.CleanPoint, 1);
            waitingTime = time; Pictures++; Bytes += data.Length;
        }
        private void Release(long duration) { if (waiting == null) return; waiting.SetSampleDuration(duration); writer.WriteSample(0, waiting); Mf.Free(waiting); waiting = null; }
        public void Dispose()
        {
            if (closed) return; closed = true;
            try { Release(333333); if (Pictures > 0) writer.DoFinalize(); } finally { Mf.Free(writer); }
            if (Pictures == 0) File.Delete(Path); // nothing arrived, so do not leave a broken file
        }
    }
}
