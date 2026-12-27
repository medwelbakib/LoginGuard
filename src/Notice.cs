// Small window with the latest photo and a button to open the folder.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

static class Notice
{
    public static readonly string UserDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoginGuard");

    // Runs after unlock or sign-in: reports photos taken since the last check.
    public static int FailedLogins()
    {
        string photos = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Photos");
        string state = Path.Combine(UserDir, "last-seen.txt");
        Directory.CreateDirectory(UserDir);
        string now = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
        string seen = File.Exists(state) ? File.ReadAllText(state).Trim() : now;
        Thread.Sleep(4000); // the last photo may still be saving
        string[] fresh = Directory.GetFiles(photos, "*.jpg")
            .Where(f => string.CompareOrdinal(Path.GetFileNameWithoutExtension(f), seen) > 0)
            .OrderBy(f => f, StringComparer.Ordinal).ToArray();
        File.WriteAllText(state, fresh.Length > 0 ? Path.GetFileNameWithoutExtension(fresh.Last()) : seen);
        if (fresh.Length > 0)
            Show(fresh.Length + (fresh.Length == 1 ? " failed login" : " failed logins") + " since last time", fresh.Last(), photos);
        return 0;
    }

    public static void Show(string text, string photo, string folder)
    {
        var t = new Thread(() => ShowForm(text, photo, folder));
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
    }

    static void ShowForm(string text, string photo, string folder)
    {
        using (var form = new Form())
        {
            form.Text = "LoginGuard";
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = false;
            form.TopMost = true;
            form.ClientSize = new Size(400, photo == null ? 100 : 320);
            form.Font = new Font("Segoe UI", 10);
            form.StartPosition = FormStartPosition.Manual;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            form.Location = new Point(area.Right - form.Width - 16, area.Bottom - form.Height - 16);
            form.Controls.Add(new Label { Text = text, Bounds = new Rectangle(12, 10, 376, 42) });
            if (photo != null)
            {
                var box = new PictureBox { Bounds = new Rectangle(12, 56, 376, 212), SizeMode = PictureBoxSizeMode.Zoom };
                try { box.Image = Image.FromStream(new MemoryStream(File.ReadAllBytes(photo))); } catch { }
                form.Controls.Add(box);
            }
            int y = form.ClientSize.Height - 42;
            var open = new Button { Text = "Open photos", Bounds = new Rectangle(172, y, 110, 32) };
            open.Click += delegate { Process.Start("explorer.exe", "\"" + folder + "\""); form.Close(); };
            var close = new Button { Text = "Close", Bounds = new Rectangle(290, y, 98, 32) };
            close.Click += delegate { form.Close(); };
            form.Controls.Add(open);
            form.Controls.Add(close);
            Application.Run(form);
        }
    }
}
