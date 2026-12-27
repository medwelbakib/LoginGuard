// LoginGuard, one program with four jobs:
//   (nothing)  one webcam photo; Task Scheduler runs this on a failed sign-in (event 4625)
//   send       send waiting photos to Telegram
//   notice     after unlock: show failed logins since last time
//   away [s]   away mode, starting after s seconds; run again to stop
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

static class Program
{
    const int KeepPhotos = 500;
    const int WarmUpMs = 1200;      // lets auto-exposure settle
    const int FirstFrameMs = 5000;

    static int Main(string[] args)
    {
        string job = args.Length > 0 ? args[0] : "";
        if (job == "send") return Telegram.SendOutbox();
        if (job == "notice") return Notice.FailedLogins();
        if (job == "away") return Away.Run(args.Length > 1 ? int.Parse(args[1]) : 10);

        string root = AppDomain.CurrentDomain.BaseDirectory;
        string dir = Path.Combine(root, "Photos");
        string log = Path.Combine(dir, "log.txt");
        try
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + ".jpg");
            Exception last = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    string mode = "shared";
                    Bitmap bmp;
                    try { using (LiveCamera cam = LiveCamera.Open()) bmp = cam.WarmUp(FirstFrameMs, WarmUpMs); }
                    catch (Exception ex)
                    {
                        Log(log, "shared mode: " + ex.GetBaseException().Message.Trim());
                        mode = "exclusive";
                        bmp = Camera.Capture(FirstFrameMs, WarmUpMs);
                    }
                    using (bmp) bmp.Save(file, ImageFormat.Jpeg);
                    Log(log, "OK (" + mode + ") " + Path.GetFileName(file));
                    try { Telegram.Queue(file); } catch (Exception ex) { Log(log, "Telegram: " + ex.Message); }
                    Prune(dir);
                    return 0;
                }
                catch (Exception ex) { last = ex; Thread.Sleep(700); }
            }
            Log(log, "ERROR " + last.Message);
        }
        catch (Exception ex)
        {
            try { Log(log, "ERROR " + ex.Message); } catch { }
        }
        return 1;
    }

    static void Log(string path, string text)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 200000) File.Delete(path);
        File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
    }

    static void Prune(string dir)
    {
        foreach (string f in Directory.GetFiles(dir, "*.jpg").OrderByDescending(x => x).Skip(KeepPhotos))
            try { File.Delete(f); } catch { }
    }
}

// Works even while another app (browser, Teams...) is using the camera.
sealed class LiveCamera : IDisposable
{
    MediaCapture capture;
    MediaFrameReader reader;

    static T Wait<T>(IAsyncOperation<T> op, int ms)
    {
        Finish((IAsyncInfo)op, ms);
        return op.GetResults();
    }

    static void Finish(IAsyncInfo op, int ms)
    {
        for (int waited = 0; op.Status == AsyncStatus.Started; waited += 20)
        {
            if (waited >= ms) { op.Cancel(); throw new TimeoutException("Camera timeout"); }
            Thread.Sleep(20);
        }
        if (op.Status == AsyncStatus.Error) throw op.ErrorCode;
    }

    public static LiveCamera Open()
    {
        Exception last = null;
        foreach (MediaFrameSourceGroup group in Wait(MediaFrameSourceGroup.FindAllAsync(), 5000))
        {
            if (!group.SourceInfos.Any(i => i.SourceKind == MediaFrameSourceKind.Color)) continue;
            var cam = new LiveCamera();
            try { cam.Start(group); return cam; }
            catch (Exception ex) { last = ex; cam.Dispose(); }
        }
        throw last ?? new Exception("No color camera found");
    }

    void Start(MediaFrameSourceGroup group)
    {
        capture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings();
        settings.SourceGroup = group;
        settings.SharingMode = MediaCaptureSharingMode.SharedReadOnly;
        settings.StreamingCaptureMode = StreamingCaptureMode.Video;
        settings.MemoryPreference = MediaCaptureMemoryPreference.Cpu;
        Finish(capture.InitializeAsync(settings), 8000);
        reader = StartReader(capture, capture.FrameSources.Values.First(s => s.Info.SourceKind == MediaFrameSourceKind.Color));
    }

    // Newest picture; waits until one arrives.
    public Bitmap Next(int timeoutMs)
    {
        for (int waited = 0; waited <= timeoutMs; waited += 50)
        {
            Bitmap picture = Read(reader);
            if (picture != null) return picture;
            Thread.Sleep(50);
        }
        throw new Exception("Camera gave no picture");
    }

    // Lets exposure settle, then returns a picture.
    public Bitmap WarmUp(int firstFrameMs, int warmUpMs)
    {
        Next(firstFrameMs).Dispose();
        Thread.Sleep(warmUpMs);
        return Next(firstFrameMs);
    }

    public void Dispose()
    {
        if (reader != null)
        {
            try { Finish(reader.StopAsync(), 3000); } catch { }
            reader.Dispose();
            reader = null;
        }
        if (capture != null) { capture.Dispose(); capture = null; }
    }

    // In shared mode the camera's format cannot be changed, so take what it offers.
    static MediaFrameReader StartReader(MediaCapture capture, MediaFrameSource source)
    {
        string native = source.CurrentFormat == null ? "unknown" : source.CurrentFormat.Subtype;
        string errors = "";
        foreach (string subtype in new[] { "", "NV12", "YUY2", "ARGB32" })
        {
            MediaFrameReader reader = null;
            try
            {
                reader = subtype == "" ? Wait(capture.CreateFrameReaderAsync(source), 5000)
                                       : Wait(capture.CreateFrameReaderAsync(source, subtype), 5000);
                MediaFrameReaderStartStatus status = Wait(reader.StartAsync(), 5000);
                if (status == MediaFrameReaderStartStatus.Success) return reader;
                errors += " " + subtype + "=" + status;
            }
            catch (Exception ex) { errors += " " + subtype + "=" + ex.Message.Trim(); }
            if (reader != null) reader.Dispose();
        }
        throw new Exception("Camera start failed, native format " + native + ":" + errors);
    }

    // MJPG cameras deliver each frame as a complete JPEG file.
    static Bitmap ReadJpeg(BufferMediaFrame frame)
    {
        if (frame == null || frame.Buffer == null || frame.Buffer.Length < 4) return null;
        IntPtr start;
        ((IBufferByteAccess)frame.Buffer).Buffer(out start);
        var bytes = new byte[frame.Buffer.Length];
        Marshal.Copy(start, bytes, 0, bytes.Length);
        if (bytes[0] != 0xFF || bytes[1] != 0xD8) return null;
        try
        {
            using (var stream = new MemoryStream(bytes))
            using (var jpeg = new Bitmap(stream))
                return new Bitmap(jpeg);
        }
        catch (ArgumentException) { return null; } // damaged frame, use the next one
    }

    static Bitmap Read(MediaFrameReader reader)
    {
        using (MediaFrameReference frame = reader.TryAcquireLatestFrame())
        {
            if (frame == null) return null;
            if (frame.VideoMediaFrame == null) return ReadJpeg(frame.BufferMediaFrame);
            using (SoftwareBitmap raw = frame.VideoMediaFrame.SoftwareBitmap)
            {
                if (raw == null) return null;
                using (SoftwareBitmap bgra = SoftwareBitmap.Convert(raw, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore))
                {
                    int w = bgra.PixelWidth, h = bgra.PixelHeight;
                    var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                    using (BitmapBuffer locked = bgra.LockBuffer(BitmapBufferAccessMode.Read))
                    using (IMemoryBufferReference reference = locked.CreateReference())
                    {
                        IntPtr start;
                        uint capacity;
                        ((IMemoryBufferByteAccess)reference).GetBuffer(out start, out capacity);
                        BitmapPlaneDescription plane = locked.GetPlaneDescription(0);
                        BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
                        var row = new byte[w * 4];
                        for (int y = 0; y < h; y++)
                        {
                            Marshal.Copy(IntPtr.Add(start, plane.StartIndex + y * plane.Stride), row, 0, row.Length);
                            Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                        }
                        bmp.UnlockBits(data);
                    }
                    return bmp;
                }
            }
        }
    }
}

[ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMemoryBufferByteAccess
{
    void GetBuffer(out IntPtr buffer, out uint capacity);
}

[ComImport, Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IBufferByteAccess
{
    void Buffer(out IntPtr buffer);
}

// Fallback: classic DirectShow. Needs the camera to be free.
static class Camera
{
    static object Create(string clsid)
    {
        return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid)));
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    // Uses the first camera that delivers a picture.
    public static Bitmap Capture(int firstFrameMs, int warmUpMs)
    {
        var devEnum = (ICreateDevEnum)Create("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        Guid category = new Guid("860BB310-5D01-11d0-BD3B-00A0C911CE86");
        IEnumMoniker monikers;
        Check(devEnum.CreateClassEnumerator(ref category, out monikers, 0));
        Exception last = null;
        var one = new IMoniker[1];
        while (monikers != null && monikers.Next(1, one, IntPtr.Zero) == 0)
        {
            try { return CaptureFrom(one[0], firstFrameMs, warmUpMs); }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new Exception("No camera found");
    }

    static Bitmap CaptureFrom(IMoniker moniker, int firstFrameMs, int warmUpMs)
    {
        object graph = null, builder = null, source = null, grabber = null, sink = null;
        try
        {
            Guid filterId = typeof(IBaseFilter).GUID;
            moniker.BindToObject(null, null, ref filterId, out source);
            graph = Create("E436EBB3-524F-11CE-9F53-0020AF0BA770");
            builder = Create("BF87B6E1-8C27-11d0-B3F0-00AA003761C5");
            grabber = Create("C1F400A0-3F08-11d3-9F0B-006008039E37");
            sink = Create("C1F400A4-3F08-11d3-9F0B-006008039E37");

            var g = (IGraphBuilder)graph;
            var sg = (ISampleGrabber)grabber;
            var mt = new AMMediaType();
            mt.major = new Guid("73646976-0000-0010-8000-00AA00389B71");  // video
            mt.sub = new Guid("e436eb7d-524f-11ce-9f53-0020af0ba770");    // RGB24
            mt.format = new Guid("05589f80-c356-11ce-bf01-00aa0055595a"); // VideoInfo
            Check(sg.SetMediaType(ref mt));
            Check(sg.SetBufferSamples(true));

            var cgb = (ICaptureGraphBuilder2)builder;
            Check(cgb.SetFiltergraph(g));
            Check(g.AddFilter((IBaseFilter)source, "source"));
            Check(g.AddFilter((IBaseFilter)grabber, "grabber"));
            Check(g.AddFilter((IBaseFilter)sink, "sink"));
            Guid pin = new Guid("fb6c4281-0353-11d1-905f-0000c0cc16ba");
            Guid video = mt.major;
            Check(cgb.RenderStream(ref pin, ref video, source, (IBaseFilter)grabber, (IBaseFilter)sink));

            AMMediaType connected;
            Check(sg.GetConnectedMediaType(out connected));
            int width = Marshal.ReadInt32(connected.pbFormat, 52);
            int height = Marshal.ReadInt32(connected.pbFormat, 56);
            Marshal.FreeCoTaskMem(connected.pbFormat);

            var control = (IMediaControl)graph;
            Check(control.Run());
            try
            {
                int size = 0, waited = 0;
                while (sg.GetCurrentBuffer(ref size, IntPtr.Zero) < 0 || size <= 0)
                {
                    if (waited >= firstFrameMs) throw new Exception("Camera gave no picture");
                    Thread.Sleep(50);
                    waited += 50;
                }
                Thread.Sleep(warmUpMs);

                int stride = (width * 3 + 3) & ~3, rows = Math.Abs(height);
                if (size < stride * rows) throw new Exception("Unexpected picture size");
                IntPtr buffer = Marshal.AllocCoTaskMem(size);
                try
                {
                    Check(sg.GetCurrentBuffer(ref size, buffer));
                    using (var raw = new Bitmap(width, rows, stride, PixelFormat.Format24bppRgb, buffer))
                    {
                        var copy = new Bitmap(raw);
                        if (height > 0) copy.RotateFlip(RotateFlipType.RotateNoneFlipY);
                        return copy;
                    }
                }
                finally { Marshal.FreeCoTaskMem(buffer); }
            }
            finally { control.Stop(); }
        }
        finally
        {
            foreach (object o in new[] { builder, graph, grabber, sink, source })
                if (o != null) Marshal.ReleaseComObject(o);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
struct AMMediaType
{
    public Guid major, sub;
    public int fixedSize, temporal, sampleSize;
    public Guid format;
    public IntPtr unk;
    public int cbFormat;
    public IntPtr pbFormat;
}

[ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICreateDevEnum
{
    [PreserveSig] int CreateClassEnumerator(ref Guid category, out IEnumMoniker monikers, int flags);
}

[ComImport, Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IBaseFilter { }

[ComImport, Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGraphBuilder
{
    [PreserveSig] int AddFilter(IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
}

// Only the leading methods are declared; order must match the native interface.
[ComImport, Guid("93E5A4E0-2D50-11d2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICaptureGraphBuilder2
{
    [PreserveSig] int SetFiltergraph(IGraphBuilder graph);
    [PreserveSig] int GetFiltergraph(out IGraphBuilder graph);
    void SetOutputFileNameUnused();
    void FindInterfaceUnused();
    [PreserveSig] int RenderStream(ref Guid category, ref Guid type,
        [MarshalAs(UnmanagedType.IUnknown)] object source, IBaseFilter compressor, IBaseFilter renderer);
}

[ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
interface IMediaControl
{
    [PreserveSig] int Run();
    [PreserveSig] int Pause();
    [PreserveSig] int Stop();
}

[ComImport, Guid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISampleGrabber
{
    [PreserveSig] int SetOneShot([MarshalAs(UnmanagedType.Bool)] bool oneShot);
    [PreserveSig] int SetMediaType(ref AMMediaType type);
    [PreserveSig] int GetConnectedMediaType(out AMMediaType type);
    [PreserveSig] int SetBufferSamples([MarshalAs(UnmanagedType.Bool)] bool buffer);
    [PreserveSig] int GetCurrentBuffer(ref int size, IntPtr buffer);
}
