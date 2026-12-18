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
    // ---------- Power-on detection: with instant-on the process survives standby, so turning the TV on would just
    // show whatever page was open. Three signals, any of them is enough: the display state (memory/pm/state) returning to on, the
    // instant-on counter changing, or this timer having been frozen for more than 8 s while we were in front.
    int lastPowerState = 1, lastInstantOn = -1, lastPowerTick, lastSysPower = -1;
    bool viewerOwnsPower;
    bool powerOnPending;

    static int VInt(string key) => vconf_get_int(key, out int v) == 0 ? v : -1;
    static string VStr(string key)
    {
        IntPtr p = vconf_get_str(key);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringAnsi(p); } finally { free(p); }
    }

    // The input as the TV reports it, logged when it changes (Vetro issue #422): the number Samsung's Home reads
    // (memory/system/source_type: 0 TV, 13-16 HDMI 1-4), which The Frame 2023 leaves at -1 on HDMI 2-4; the text the TV's
    // own service writes (memory/tvs/sourcetype, "SOURCE_TYPE_HDMI2"); and the app on screen.
    string lastSourceKeys;
    void LogSourceKeys()
    {
        int number = VInt("memory/system/source_type");
        string text = VStr("memory/tvs/sourcetype"), front = VStr("memory/appfw/current_fullscreen_appid");
        string keys = number + "|" + text + "|" + front;
        if (keys == lastSourceKeys) return;
        lastSourceKeys = keys;
        Log("source-keys", new { number, text, front, paused });
    }

    void WatchPower()
    {
        lastPowerState = VInt("memory/pm/state");
        lastInstantOn = VInt("memory/sysman/instant_on_count");
        lastPowerTick = Environment.TickCount;
        var t = Keep(new Timer(1000));
        t.Tick += (o, e) =>
        {
            int now = Environment.TickCount, gap = now - lastPowerTick;
            lastPowerTick = now;
            int ps = VInt("memory/pm/state"), io = VInt("memory/sysman/instant_on_count");
            string why = null;
            int sysPs = VInt("memory/sysman/power_state");
            // memory/sysman/power_state also goes to 3 while the TV viewer we launched is in front; only a change we did
            // not cause counts there.
            if (sysPs == 3 && lastSysPower == 1) viewerOwnsPower = inViewer || lastLaunched == "org.tizen.tv-viewer";
            if (ps == 1 && (ps != lastPowerState) && lastPowerState > 1) why = "display-state";
            else if (sysPs == 1 && lastSysPower == 3 && !viewerOwnsPower) why = "power-state";
            else if (io != lastInstantOn && lastInstantOn != -1) why = "instant-on";
            else if (gap > 8000 && !paused) why = "frozen " + gap + " ms";
            if (ps != lastPowerState || io != lastInstantOn || gap > 8000 || sysPs != lastSysPower)
                Log("power-tick", new { ps, sys = sysPs, io, gap, paused, inViewer, lastLaunched, why });
            lastPowerState = ps; lastInstantOn = io; lastSysPower = sysPs;
            LogSourceKeys();
            if (why != null) PowerOn(why);
            return true;
        };
        t.Start();
    }

    // Turning the TV on always lands on Home behind the start-up screen. If another app is in front, it happens the
    // next time we come to the front.
    void PowerOn(string why)
    {
        if (paused) { powerOnPending = true; return; }
        powerOnPending = false;
        Log("power-on", new { why });
        if (moving) EndMove();
        if (inputIndex >= 0) CloseInputs();
        if (runIndex >= 0) CloseRunning();
        if (sideIndex >= 0) CloseSide(false);
        if (setIndex >= 0 || (settingsPage != null && settingsPage.Visibility)) { setIndex = -1; settingsPage.Hide(); setDim.Hide(); }
        if (weatherOpen) CloseWeather();
        if (diagOpen) CloseDiagnosticsDialog();
        if (gridIndex >= 0) FocusGrid(-1);
        if (tvIndex >= 0) FocusTv(-1);
        if (tvPreviewFocus) FocusPreview(false);
        if (headerIndex >= 0) FocusHeader(-1);
        if (pillFocus) FocusIcon(-1);
        ShowHome();
        ResetHomeScroll();
        FocusShelf(true);
        if (splash == null) ShowSplash();
    }

    View splash;
    Animation splashSweep, splashOutro;
    const int SplashMinMs = 2600;

    // Start-up screen: the logo shows while the app warms up (video plane attached and muted, channel list read,
    // first rows loading), so none of that happens later in front of the user. At least 2.6 s, longer only if needed.
    async void ShowSplash()
    {
        var sw = Stopwatch.StartNew();
        splash = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = Bg };
        var logo = Label(BrandMarkup(), 0, 470, ScreenW, 110, 84, Text, DisplayFont, "extraBold");
        logo.EnableMarkup = true;
        logo.HorizontalAlignment = HorizontalAlignment.Center;
        logo.PivotPoint = new Position(.5f, .5f, .5f); logo.PositionUsesPivotPoint = true; logo.Position = new Position(ScreenW / 2, 525, 0);
        bool seamless = bootCover != null;      // cold boot: the brand cover already shows the logo at this exact spot
        if (!seamless) { logo.Opacity = 0; logo.Scale = new Vector3(0.94f, 0.94f, 1); }
        var track = new View { Position2D = new Position2D((ScreenW - 240) / 2, 620), Size2D = new Size2D(240, 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = new Color(1, 1, 1, 0.15f), ClippingMode = ClippingModeType.ClipChildren };
        var bar = new View { Position2D = new Position2D(-90, 0), Size2D = new Size2D(90, 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = Accent };
        track.Add(bar);
        splash.Add(logo); splash.Add(track);
        stage.Add(splash); splash.RaiseToTop();
        if (!seamless)
        {
            var intro = new Animation(900) { DefaultAlphaFunction = EaseOut() };
            intro.AnimateTo(logo, "Opacity", 1f); intro.AnimateTo(logo, "Scale", new Vector3(1, 1, 1));
            intro.Play();
        }
        splashSweep = new Animation(1100) { Looping = true };
        splashSweep.AnimateTo(bar, "PositionX", 240f);
        splashSweep.Play();

        // Cold boot: attaching the video plane here flashed the whole screen ~2 s after the app showed; the TV page
        // attaches it on its first visit instead.
        var warm = coldBoot ? Task.CompletedTask : PrepareVideo("splash");
#if TVS_LOCAL
        PrefetchChannels(1);
#endif
        await Task.WhenAny(warm, Task.Delay(4000));
        int left = SplashMinMs - (int)sw.ElapsedMilliseconds;
        if (left > 0) await Task.Delay(left);

        // Keys work again as soon as the fade-out starts. The animations are held in fields: a local Animation can be
        // garbage-collected before Finished fires, which left an invisible splash blocking the remote.
        var view = splash;
        splash = null;
        splashOutro = new Animation(500) { DefaultAlphaFunction = EaseOut() };
        splashOutro.AnimateTo(view, "Opacity", 0f);
        splashOutro.Finished += (o, e) => { splashSweep?.Stop(); splashSweep = null; stage.Remove(view); view.Dispose(); };
        splashOutro.Play();
        BootLog("splash", new { ms = sw.ElapsedMilliseconds, warmed = warm.IsCompleted });
    }

#if TVS_LOCAL
    // Dev only (Route 4 research): once per install, 10 s after startup off the UI thread, checks whether
    // TVService accepts a native IPC connection from our process. Read-only: connect, query status, close.
    void RunRoute4ProbeOnce()
    {
        string flag = Path.Combine(Application.Current.DirectoryInfo.Data, "route4-list-done");
        if (File.Exists(flag)) return;
        var t = Keep(new Timer(10000));
        t.Tick += (o, e) =>
        {
            Drop(t);
            Task.Run(() =>
            {
                var job = Task.Run(() => TayroPrivate.TvsLocal.CurrentChannel());
                bool done = job.Wait(8000);
                Log("route4", new { done, steps = done ? string.Join(" | ", job.Result.Select(r => r.step + ": " + r.result)) : "timed out (blocked in native call)" });
                try { File.WriteAllText(flag, DateTime.UtcNow.ToString("o")); } catch { }
            });
            return false;
        };
        t.Start();
    }
#endif

    static PropertyMap Weight(string w) { return new PropertyMap().Add("weight", new PropertyValue(w)); }

    TextLabel Label(string text, int x, int y, int w, int h, float size, Color color, string family = UiFont, string weight = "normal")
    {
        return new TextLabel { Text = text, Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), PixelSize = size, TextColor = color, VerticalAlignment = VerticalAlignment.Center, FontFamily = family, FontStyle = Weight(weight) };
    }

    static PropertyMap Gradient(string from, string to, float radius)
    {
        var g = new GradientVisual { StartPosition = new Vector2(-0.5f, -0.5f), EndPosition = new Vector2(0.5f, 0.5f), StopColor = new PropertyArray().Add(new PropertyValue(Hex(from))).Add(new PropertyValue(Hex(to))), StopOffset = new PropertyArray().Add(new PropertyValue(0f)).Add(new PropertyValue(1f)) };
        var map = g.OutputVisualMap;
        map.Add(Visual.Property.CornerRadius, new PropertyValue(new Vector4(radius, radius, radius, radius)));
        return map;
    }

}
