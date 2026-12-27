// Away mode: PC stays unlocked and awake. Takes photos only when someone uses
// the keyboard, mouse or touchpad. The camera is off the rest of the time.
// Only the time of the last input is read, never which keys were pressed.
// Start it again, use the tray icon, or lock the PC to stop.
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Away
{
    const int TouchGapMs = 1500;    // between photos while someone keeps using the PC
    const int AlertGapMs = 30000;   // Telegram: at most one photo per 30 s
    const int CameraOffMs = 15000;  // camera goes off this long after the last touch
    const int WarmUpMs = 500;
    const int KeepPhotos = 500;

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint size, time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    static readonly string Dir = Path.Combine(Notice.UserDir, "Away");
    static readonly ConcurrentQueue<string[]> alerts = new ConcurrentQueue<string[]>();
    static volatile bool finished;
    static int touches;
    static string lastTouch, problem;

    public static int Run(int graceSeconds)
    {
        using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\LoginGuardAwayStop"))
        {
            bool first;
            using (var single = new Mutex(true, "Local\\LoginGuardAway", out first))
            {
                if (!first) { stop.Set(); return 0; } // second start = stop
                stop.Reset();
                Directory.CreateDirectory(Dir);
                var tray = new Thread(() => Tray(stop, graceSeconds));
                tray.SetApartmentState(ApartmentState.STA);
                tray.IsBackground = true;
                tray.Start();
                var sender = new Thread(SendAlerts);
                sender.IsBackground = true;
                sender.Start();

                if (!stop.WaitOne(graceSeconds * 1000)) Watch(stop);

                Alert(null, "Away mode stopped on " + Environment.MachineName + ". Touches: " + touches);
                finished = true;
                sender.Join(25000);
            }
        }
        string text = touches == 0 ? "Away mode ended. Nobody touched the PC." : "Away mode ended. PC was touched, " + touches + " photos.";
        if (problem != null) text += " Camera problem: " + problem;
        Notice.Show(text, lastTouch, Dir);
        return 0;
    }

    static uint InputTime()
    {
        var info = new LastInput();
        info.size = (uint)Marshal.SizeOf(info);
        GetLastInputInfo(ref info);
        return info.time;
    }

    static void Watch(EventWaitHandle stop)
    {
        SetThreadExecutionState(0x80000003); // keep PC and screen on until this thread ends
        LiveCamera camera = null;
        try { LiveCamera.Open().Dispose(); } // check now, not when it matters
        catch (Exception ex) { problem = ex.GetBaseException().Message.Trim(); }
        Alert(null, "Away mode started on " + Environment.MachineName + (problem == null ? "" : ". CAMERA PROBLEM: " + problem));
        uint seen = InputTime();
        bool touched = false;
        long nextPhoto = 0, nextAlert = 0, lastInput = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            do
            {
                uint input = InputTime();
                long now = clock.ElapsedMilliseconds;
                if (input != seen) { seen = input; touched = true; lastInput = now; }
                if (camera != null && now - lastInput > CameraOffMs) { camera.Dispose(); camera = null; }
                if (!touched || now < nextPhoto) continue;
                touched = false;
                nextPhoto = now + TouchGapMs;
                try
                {
                    string file = Path.Combine(Dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_TOUCH.jpg");
                    Bitmap bmp;
                    if (camera == null) { camera = LiveCamera.Open(); bmp = camera.WarmUp(5000, WarmUpMs); }
                    else bmp = camera.Next(3000);
                    using (bmp) bmp.Save(file, ImageFormat.Jpeg);
                    touches++;
                    lastTouch = file;
                    problem = null;
                    if (now >= nextAlert)
                    {
                        nextAlert = now + AlertGapMs;
                        Alert(file, "Someone is using " + Environment.MachineName + "\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    }
                    Prune();
                }
                catch (Exception ex) // camera lost: try again
                {
                    problem = ex.GetBaseException().Message.Trim();
                    if (camera != null) { camera.Dispose(); camera = null; }
                    touched = true;
                }
            } while (!stop.WaitOne(150));
        }
        finally
        {
            if (camera != null) camera.Dispose();
            SetThreadExecutionState(0x80000000);
        }
    }

    static void Prune()
    {
        foreach (string f in Directory.GetFiles(Dir, "*.jpg").OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepPhotos))
            try { File.Delete(f); } catch { }
    }

    static void Alert(string photo, string text)
    {
        if (Telegram.Enabled) alerts.Enqueue(new[] { photo, text });
    }

    static void SendAlerts()
    {
        string[] next;
        while (true)
        {
            if (!alerts.TryPeek(out next)) { if (finished) return; Thread.Sleep(200); continue; }
            if (Telegram.Send(next[0], next[1]) == Telegram.Result.Retry)
            {
                if (finished) return; // offline at the end; photos are still on disk
                Thread.Sleep(10000);
                continue;
            }
            alerts.TryDequeue(out next);
        }
    }

    static void Tray(EventWaitHandle stop, int graceSeconds)
    {
        using (var icon = new NotifyIcon())
        {
            icon.Icon = SystemIcons.Shield;
            icon.Text = "LoginGuard: away mode is on";
            var menu = new ContextMenu();
            menu.MenuItems.Add("Stop away mode", delegate { stop.Set(); });
            icon.ContextMenu = menu;
            icon.Visible = true;
            icon.ShowBalloonTip(3000, "Away mode", "Starts in " + graceSeconds + " seconds. Open Away mode again to stop.", ToolTipIcon.Info);
            SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == SessionSwitchReason.SessionLock) stop.Set(); };
            var timer = new System.Windows.Forms.Timer();
            timer.Interval = 300;
            timer.Tick += delegate { if (stop.WaitOne(0)) Application.ExitThread(); };
            timer.Start();
            Application.Run();
            icon.Visible = false;
        }
    }
}
