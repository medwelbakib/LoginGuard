// Sends photos and messages to the owner's Telegram bot.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;

static class Telegram
{
    // telegram.txt: line 1 bot token, line 2 chat id, optional line 3 API address.
    static readonly string Config = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "telegram.txt");
    static readonly string Outbox = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Outbox");

    public enum Result { Sent, Retry, Rejected }

    public static bool Enabled { get { return File.Exists(Config); } }

    public static Result Send(string photo, string text)
    {
        try
        {
            string[] cfg = File.ReadAllLines(Config);
            string api = cfg.Length > 2 && cfg[2].Trim() != "" ? cfg[2].Trim() : "https://api.telegram.org";
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var http = new HttpClient())
            using (var form = new MultipartFormDataContent())
            {
                http.Timeout = TimeSpan.FromSeconds(20);
                form.Add(new StringContent(cfg[1].Trim()), "\"chat_id\"");
                form.Add(new StringContent(text), photo == null ? "\"text\"" : "\"caption\"");
                if (photo != null) form.Add(new ByteArrayContent(File.ReadAllBytes(photo)), "\"photo\"", "\"photo.jpg\"");
                string url = api + "/bot" + cfg[0].Trim() + (photo == null ? "/sendMessage" : "/sendPhoto");
                using (HttpResponseMessage reply = http.PostAsync(url, form).Result)
                {
                    if (reply.IsSuccessStatusCode) return Result.Sent;
                    return reply.StatusCode == HttpStatusCode.BadRequest ? Result.Rejected : Result.Retry;
                }
            }
        }
        catch { return Result.Retry; } // offline: caller tries again later
    }

    // Queues a failed-login photo and starts the sender task, so the next photo is not delayed.
    public static void Queue(string photo)
    {
        if (!Enabled) return;
        Directory.CreateDirectory(Outbox);
        File.Copy(photo, Path.Combine(Outbox, Path.GetFileName(photo)), true);
        var start = new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/run /tn LoginGuardSend");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        System.Diagnostics.Process.Start(start);
    }

    // Tries for 10 minutes. After that, a new network connection or a restart starts it again.
    public static int SendOutbox()
    {
        for (int round = 0; round < 30; round++)
        {
            if (!Enabled || !Directory.Exists(Outbox)) return 0;
            string[] files = Directory.GetFiles(Outbox, "*.jpg").OrderByDescending(f => f).ToArray();
            foreach (string old in files.Skip(50)) File.Delete(old);
            bool failed = false;
            foreach (string file in files.Take(50).Reverse())
            {
                Result r = Send(file, "Failed login on " + Environment.MachineName + "\n" + Path.GetFileNameWithoutExtension(file));
                if (r == Result.Retry) { failed = true; break; }
                File.Delete(file);
            }
            if (!failed) return 0;
            Thread.Sleep(20000);
        }
        return 1;
    }
}
