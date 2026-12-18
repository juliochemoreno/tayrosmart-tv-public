using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Path = System.IO.Path;
using Timer = Tizen.NUI.Timer;

public sealed partial class TayroSmartTV
{
    // ---------- Telemetry Logging

    // Events from a cold boot happen before the network is up (~19 s); keep them and resend with the next event that
    // gets through, so start-up timings are not lost. Bounded so a dead receiver cannot grow memory.
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> pendingLogs = new System.Collections.Concurrent.ConcurrentQueue<string>();
    static readonly List<string> recentLogs = new List<string>();
    static string telemetryStatus = "En espera";
    static string devLogUrl;            // null = dev telemetry disabled
    static bool devLogChecked;

    // Dev telemetry is opt-in: enabled only if <data dir>/devlog exists; non-empty content overrides LogUrl. Checked once.
    static string DevLogUrl()
    {
        if (devLogChecked) return devLogUrl;
        try
        {
            var flag = Path.Combine(Application.Current.DirectoryInfo.Data, "devlog");
            devLogUrl = LauncherLogic.ResolveDevLogUrl(File.Exists(flag) ? File.ReadAllText(flag) : null, LogUrl);
            telemetryStatus = devLogUrl == null ? "Desactivada / Disabled" : telemetryStatus;
            devLogChecked = true;
        }
        catch { }
        return devLogUrl;
    }

    void Log(string message, object data = null)
    {
        lock (recentLogs)
        {
            recentLogs.Insert(0, DateTime.Now.ToString("HH:mm:ss") + " · " + message);
            if (recentLogs.Count > 10) recentLogs.RemoveAt(recentLogs.Count - 1);
        }
        var url = DevLogUrl();
        if (url == null) return;
        var body = JsonSerializer.Serialize(new { t = DateTime.UtcNow.ToString("o"), message = "native " + message, data });
        Task.Run(async () =>
        {
            try
            {
                await http.PostAsync(url, new StringContent(body, Encoding.UTF8, "text/plain"));
                telemetryStatus = (L.IsSpanish ? "Conectado (" : "Connected (") + DateTime.Now.ToString("HH:mm:ss") + ")";
                while (pendingLogs.TryDequeue(out var old))
                    await http.PostAsync(url, new StringContent(old, Encoding.UTF8, "text/plain"));
            }
            catch
            {
                telemetryStatus = (L.IsSpanish ? "Sin conexión (" : "Disconnected (") + pendingLogs.Count + " queue)";
                if (pendingLogs.Count < 200) pendingLogs.Enqueue(body);
            }
        });
    }

    // The launcher can run under its own package or inside a host package (e.g. com.samsung.tv.kmx-restore).
    static bool IsSelf(string id) => id != null && (id.StartsWith("TayroSmartTV") || id == Application.Current?.ApplicationInfo?.ApplicationId);
    // Raw start time of this process in clock ticks since boot (/proc/self/stat field 22; getconf CLK_TCK is 250 on the TV).
    static long ProcessStartUptime()
    {
        try
        {
            var s = File.ReadAllText("/proc/self/stat");
            return long.Parse(s.Substring(s.LastIndexOf(')') + 2).Split(' ')[19]);
        }
        catch { return -1; }
    }
    static double Uptime() { try { return double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture); } catch { return -1; } }

    // ---------- Frame probe: measures real frame gaps on the update thread

    sealed class FrameProbe : FrameUpdateCallbackInterface
    {
        public volatile int Frames, Worst, First, WorstAt;
        public int StartedAt;
        public override void OnUpdate(float elapsedSeconds)
        {
            int ms = (int)(elapsedSeconds * 1000);
            if (Frames == 0) First = ms; else if (ms > Worst) { Worst = ms; WorstAt = Environment.TickCount - StartedAt; }
            Frames++;
        }
        public void Reset() { Frames = 0; Worst = 0; First = 0; WorstAt = 0; StartedAt = Environment.TickCount; }
    }

    readonly FrameProbe probe = new FrameProbe();
    // Dev only: layers that can be toggled off via AppControl to isolate GPU bottlenecks.
    ImageView scrim; readonly List<View> gradients = new List<View>(); readonly List<View> headerViews = new List<View>();
    // NUI timers held only by local variables can be garbage-collected before firing; active timers are retained here.
    readonly HashSet<Timer> liveTimers = new HashSet<Timer>();
    Timer Keep(Timer t) { liveTimers.Add(t); return t; }
    void Drop(Timer t) { t.Stop(); liveTimers.Remove(t); }

    // Frames actually presented on screen (post-GPU), reported by the display driver callback.
    int presentedFrames, presentedWorst, lastPresented, presentedUntil, presentedId;
    Window.FrameCallbackType presentedCb;

    void WatchPresented(int ms)
    {
        presentedFrames = 0; presentedWorst = 0; lastPresented = Environment.TickCount; presentedUntil = lastPresented + ms;
        if (presentedCb == null)
            presentedCb = id =>
            {
                int now = Environment.TickCount;
                if (now - lastPresented >= 4)     // deduplicate multiple driver callbacks for the same vsync
                {
                    if (presentedFrames > 0 && now - lastPresented > presentedWorst) presentedWorst = now - lastPresented;
                    presentedFrames++; lastPresented = now;
                }
                if (now < presentedUntil) Window.Default.AddFramePresentedCallback(presentedCb, ++presentedId);
            };
        Window.Default.AddFramePresentedCallback(presentedCb, ++presentedId);
    }
    // Events recorded during the current focus transition (e.g. image ready, hero swap) with elapsed ms.
    readonly List<string> events = new List<string>();
    // The frame probe only feeds the dev log: with it off (the normal case) a key press must not pay for it.
    static bool ProbeOn => DevLogUrl() != null;
    void Mark(string what) { if (ProbeOn && events.Count < 24) events.Add(what + "@" + (Environment.TickCount - probe.StartedAt)); }
    Timer probeTimer;

    // Reports frame timing ~600 ms after a key press: frame count, initial wake-up latency, and worst frame gap.
    string probeWhat;

    void ProbeMove(string what)
    {
        // No timer, frame callback or strings per key press unless the dev log is on.
        if (!ProbeOn) return;
        // A key press during an active window flushes the previous measurement early so rapid navigation is captured.
        if (probeTimer != null && probeTimer.IsRunning() && probe.Frames > 0)
            Log("frames " + probeWhat, new { n = probe.Frames, first = probe.First, worst = probe.Worst, at = probe.WorstAt, shown = presentedFrames, shownWorst = presentedWorst, ev = string.Join(" ", events), ms = Environment.TickCount - probe.StartedAt });
        probeWhat = what;
        probe.Reset(); events.Clear();
        probeTimer?.Stop();
        probeTimer = new Timer(600);
        WatchPresented(600);
        probeTimer.Tick += (s, e) => { Log("frames " + what, new { n = probe.Frames, first = probe.First, worst = probe.Worst, at = probe.WorstAt, shown = presentedFrames, shownWorst = presentedWorst, ev = string.Join(" ", events), ms = 600 }); return false; };
        probeTimer.Start();
    }

}
